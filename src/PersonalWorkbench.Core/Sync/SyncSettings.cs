using PersonalWorkbench.Core.Storage;

namespace PersonalWorkbench.Core.Sync;

/// <summary>令牌落盘前的加解密。Windows 上用 DPAPI（只有当前 Windows 用户能解开）。</summary>
public interface ITokenProtector
{
    string Protect(string token);
    string Unprotect(string protectedToken);
}

/// <summary>给界面看的配置。令牌保存后不再返回，只告诉界面“有没有”。</summary>
public sealed record SyncConfigView(bool Configured, string? ServerUrl, bool HasToken, bool HasCa, string? CaFingerprint);

/// <summary>同步服务器配置：地址、CA 证书存在 settings 表，令牌加密后存储。</summary>
public sealed class SyncSettings(IWorkbenchRepository repository, ITokenProtector protector)
{
    private const string KeyServerUrl = "sync_server_url";
    private const string KeyCaPem = "sync_ca_pem";
    private const string KeyToken = "sync_token_protected";

    public string? ServerUrl => repository.GetSetting(KeyServerUrl);
    public string? CaPem => repository.GetSetting(KeyCaPem);

    public string? Token
    {
        get
        {
            var stored = repository.GetSetting(KeyToken);
            if (stored is null) return null;
            try
            {
                return protector.Unprotect(stored);
            }
            catch (Exception error) when (error is System.Security.Cryptography.CryptographicException or FormatException)
            {
                // 换了 Windows 用户或系统重装后解不开，当作没有令牌，让用户重新填
                return null;
            }
        }
    }

    public SyncConfigView View()
    {
        var url = ServerUrl;
        var ca = CaPem;
        var hasToken = Token is not null;
        return new SyncConfigView(
            url is not null && ca is not null && hasToken,
            url,
            hasToken,
            ca is not null,
            ca is null ? null : SyncConfigRules.Fingerprint(ca));
    }

    /// <summary>保存配置。token / caPem 为空表示沿用已保存的值（界面上留空即不修改）。</summary>
    public SyncConfigView Save(string serverUrl, string? token, string? caPem)
    {
        var url = SyncConfigRules.NormalizeServerUrl(serverUrl);
        token = string.IsNullOrWhiteSpace(token) ? null : token.Trim();
        caPem = string.IsNullOrWhiteSpace(caPem) ? null : caPem.Trim();

        if (token is not null && token.Length < SyncConfigRules.MinTokenLength)
            throw new SyncException($"令牌太短（至少 {SyncConfigRules.MinTokenLength} 个字符），请确认完整复制了");

        var ca = caPem ?? CaPem ?? throw new SyncException("请粘贴 CA 证书");
        if (token is null && Token is null) throw new SyncException("请填写令牌");
        SyncConfigRules.ParseCaCertificates(ca);

        repository.SetSetting(KeyServerUrl, url);
        repository.SetSetting(KeyCaPem, ca);
        if (token is not null) repository.SetSetting(KeyToken, protector.Protect(token));
        return View();
    }

    public void Clear()
    {
        repository.SetSetting(KeyServerUrl, null);
        repository.SetSetting(KeyCaPem, null);
        repository.SetSetting(KeyToken, null);
    }

    /// <summary>按当前配置创建传输；没配置完整返回 null。</summary>
    public HttpSyncTransport? CreateTransport()
    {
        var url = ServerUrl;
        var ca = CaPem;
        var token = Token;
        return url is null || ca is null || token is null ? null : new HttpSyncTransport(url, ca, token);
    }
}
