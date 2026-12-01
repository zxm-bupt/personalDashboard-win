using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;

namespace PersonalWorkbench.Core.Sync;

/// <summary>
/// 同步请求的 HTTPS 传输。证书校验只信任用户粘贴的那张自建 CA，系统自带的根证书一概不用：
/// 只有这张 CA 签发、并且证书里的 IP 和服务器地址一致的证书才能通过。
/// 和 macOS 版 src-tauri/src/sync_client.rs 的规则相同。
/// </summary>
public sealed class HttpSyncTransport : ISyncTransport, IDisposable
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);
    private static readonly Oid ServerAuth = new("1.3.6.1.5.5.7.3.1");

    private readonly HttpClient _http;
    private readonly Uri _base;
    private readonly string _token;
    private readonly X509Certificate2Collection _trusted;
    private string? _lastCertificateProblem;

    public HttpSyncTransport(string serverUrl, string caPem, string token)
    {
        _base = new Uri(SyncConfigRules.NormalizeServerUrl(serverUrl) + "/");
        _trusted = SyncConfigRules.ParseCaCertificates(caPem);
        _token = token;

        var handler = new SocketsHttpHandler
        {
            ConnectTimeout = ConnectTimeout,
            UseProxy = false,
            SslOptions = new SslClientAuthenticationOptions
            {
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                RemoteCertificateValidationCallback = ValidateCertificate,
            },
        };
        _http = new HttpClient(handler) { Timeout = RequestTimeout };
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("personal-workbench-windows", "1"));
    }

    private bool ValidateCertificate(object sender, X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors)
    {
        if (certificate is null)
        {
            _lastCertificateProblem = "服务器没有提供证书";
            return false;
        }
        // 证书里的名字（IP）对不上，不管是谁签发的都拒绝
        if (errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch))
        {
            _lastCertificateProblem = "证书里的 IP 和服务器地址不一致";
            return false;
        }

        // 系统根证书一概不信任：用只含粘贴的 CA 的自定义信任库重新验证整条链
        var leaf = certificate as X509Certificate2 ?? X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());
        using var custom = new X509Chain();
        custom.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        custom.ChainPolicy.CustomTrustStore.AddRange(_trusted);
        custom.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        custom.ChainPolicy.ApplicationPolicy.Add(ServerAuth);
        if (chain is not null)
        {
            foreach (var element in chain.ChainElements.Skip(1)) custom.ChainPolicy.ExtraStore.Add(element.Certificate);
        }

        if (custom.Build(leaf)) return true;
        _lastCertificateProblem = "服务器证书不是由你粘贴的 CA 签发的";
        return false;
    }

    public Task<JsonNode> PingAsync(CancellationToken cancellationToken = default) =>
        SendAsync(new HttpRequestMessage(HttpMethod.Get, new Uri(_base, "v1/ping")), cancellationToken);

    public Task<JsonNode> ExchangeAsync(JsonObject request, CancellationToken cancellationToken = default) =>
        SendAsync(new HttpRequestMessage(HttpMethod.Post, new Uri(_base, "v1/sync"))
        {
            Content = new StringContent(request.ToJsonString(), Encoding.UTF8, "application/json"),
        }, cancellationToken);

    private async Task<JsonNode> SendAsync(HttpRequestMessage message, CancellationToken cancellationToken)
    {
        using (message)
        {
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
            _lastCertificateProblem = null;

            HttpResponseMessage response;
            try
            {
                response = await _http.SendAsync(message, cancellationToken).ConfigureAwait(false);
            }
            catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new SyncException("连接服务器超时");
            }
            catch (HttpRequestException error)
            {
                if (_lastCertificateProblem is not null || error.InnerException is AuthenticationException)
                {
                    throw new SyncException($"服务器证书校验失败：{_lastCertificateProblem ?? error.InnerException?.Message}");
                }
                var detail = error.InnerException is SocketException socket ? socket.Message : error.Message;
                throw new SyncException($"连接不上服务器：{detail}");
            }

            using (response)
            {
                var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                JsonNode? json = null;
                try { json = JsonNode.Parse(body); } catch (System.Text.Json.JsonException) { }
                var serverMessage = json?["message"]?.GetValueKind() == System.Text.Json.JsonValueKind.String
                    ? json["message"]!.GetValue<string>()
                    : "";

                return response.StatusCode switch
                {
                    HttpStatusCode.OK => json ?? throw new SyncException("服务器返回的内容不是 JSON"),
                    HttpStatusCode.Unauthorized => throw new SyncException("令牌不正确"),
                    HttpStatusCode.TooManyRequests => throw new SyncException("请求过于频繁或令牌错误次数过多，请稍后再试"),
                    HttpStatusCode.Conflict => throw new SyncException(serverMessage),
                    _ => throw new SyncException($"服务器返回错误 {(int)response.StatusCode}：{serverMessage}"),
                };
            }
        }
    }

    public void Dispose() => _http.Dispose();
}

/// <summary>同步设置的校验规则：地址必须是 https、CA 证书要能解析、指纹格式和 openssl 一致。</summary>
public static class SyncConfigRules
{
    /// <summary>服务端要求令牌至少 32 个字符，这里先挡住粘贴不完整的情况。</summary>
    public const int MinTokenLength = 32;

    public static string NormalizeServerUrl(string input)
    {
        var trimmed = input.Trim().TrimEnd('/');
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
            throw new SyncException("服务器地址格式不正确，例如 https://1.2.3.4:8443");
        if (uri.Scheme != Uri.UriSchemeHttps)
            throw new SyncException("服务器地址必须以 https:// 开头：令牌和数据不能明文传输");
        if (uri.AbsolutePath != "/" || uri.Query.Length > 0 || uri.Fragment.Length > 0)
            throw new SyncException("服务器地址只需要协议、IP 和端口，例如 https://1.2.3.4:8443");
        return trimmed;
    }

    public static X509Certificate2Collection ParseCaCertificates(string pem)
    {
        var collection = new X509Certificate2Collection();
        var text = pem.AsSpan();
        while (PemEncoding.TryFind(text, out var fields))
        {
            if (text[fields.Label].SequenceEqual("CERTIFICATE"))
            {
                try
                {
                    collection.Add(X509CertificateLoader.LoadCertificate(Convert.FromBase64String(text[fields.Base64Data].ToString())));
                }
                catch (Exception error) when (error is CryptographicException or FormatException)
                {
                    throw new SyncException("CA 证书格式不正确，请完整复制 ca.crt 的内容");
                }
            }
            text = text[fields.Location.End..];
        }
        if (collection.Count == 0)
            throw new SyncException("没有找到 CA 证书，请粘贴以 -----BEGIN CERTIFICATE----- 开头的内容");
        return collection;
    }

    /// <summary>SHA-256 指纹，大写冒号分隔，和 openssl x509 -fingerprint -sha256 的输出一致。</summary>
    public static string? Fingerprint(string pem)
    {
        try
        {
            var first = ParseCaCertificates(pem)[0];
            return string.Join(':', SHA256.HashData(first.RawData).Select(b => b.ToString("X2", System.Globalization.CultureInfo.InvariantCulture)));
        }
        catch (SyncException)
        {
            return null;
        }
    }
}
