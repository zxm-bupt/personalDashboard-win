using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PersonalWorkbench.Core.Time;

namespace PersonalWorkbench.Core.Sync;

// 同步协议的 C# 实现。权威定义在 macOS 仓库的 server/src/protocol.ts，服务端和 macOS 客户端共用那一份；
// 这里必须和它逐条保持一致（记录格式、校验规则、冲突规则、规范化 JSON），否则两种客户端
// 遇到同一个冲突可能选出不同的胜者。改动协议时两边一起改。

public static class SyncKinds
{
    public const string Task = "task";
    public const string TimeEntry = "timeEntry";
    public const string Checkin = "checkin";

    public static bool IsKnown(string kind) => kind is Task or TimeEntry or Checkin;
}

/// <summary>一条参与同步的记录。Data 是完整记录本身。</summary>
public sealed record SyncRecord(string Kind, string Id, string UpdatedAt, string? DeletedAt, JsonObject Data);

public static class Protocol
{
    public const int Version = 1;
    public const int MaxPushPerRequest = 500;
    public const int MaxIdLength = 128;
    public const int MaxRecordBytes = 64 * 1024;

    /// <summary>
    /// 键按 UTF-16 码元排序的 JSON，输出和 protocol.ts 的 canonicalJson 逐字节相同
    /// （字符串转义、数字格式都按 JavaScript 的 JSON.stringify）。
    /// </summary>
    public static string CanonicalJson(JsonNode? node)
    {
        var builder = new StringBuilder();
        Write(builder, node);
        return builder.ToString();
    }

    private static void Write(StringBuilder builder, JsonNode? node)
    {
        switch (node)
        {
            case null:
                builder.Append("null");
                return;
            case JsonArray array:
                builder.Append('[');
                for (var i = 0; i < array.Count; i++)
                {
                    if (i > 0) builder.Append(',');
                    Write(builder, array[i]);
                }
                builder.Append(']');
                return;
            case JsonObject obj:
                builder.Append('{');
                var first = true;
                foreach (var key in obj.Select(p => p.Key).Order(StringComparer.Ordinal))
                {
                    if (!first) builder.Append(',');
                    first = false;
                    WriteString(builder, key);
                    builder.Append(':');
                    Write(builder, obj[key]);
                }
                builder.Append('}');
                return;
            case JsonValue value:
                switch (value.GetValueKind())
                {
                    // 用 GetRawText 而不是 GetValue<string>()：后者遇到孤立的代理项会抛异常，
                    // 而字符串里出现孤立代理项时要原样转义成 \ud800，和 JavaScript 一样
                    case JsonValueKind.String: WriteString(builder, ReadRawString(value)); return;
                    case JsonValueKind.Number: builder.Append(JsNumber(value.GetValue<double>())); return;
                    case JsonValueKind.True: builder.Append("true"); return;
                    case JsonValueKind.False: builder.Append("false"); return;
                    default: builder.Append("null"); return;
                }
        }
    }

    /// <summary>
    /// 取字符串值。System.Text.Json 的所有字符串读取 API 遇到孤立代理项（如 "\ud800"）都会抛异常，
    /// 所以对来自 JSON 文本的值，自己解开原始文本里的转义；JavaScript 的字符串允许孤立代理项。
    /// </summary>
    private static string ReadRawString(JsonValue value)
    {
        if (!value.TryGetValue<JsonElement>(out var element)) return value.GetValue<string>();

        var raw = element.GetRawText();
        var builder = new StringBuilder(raw.Length);
        for (var i = 1; i < raw.Length - 1; i++)
        {
            var c = raw[i];
            if (c != '\\')
            {
                builder.Append(c);
                continue;
            }
            var escape = raw[++i];
            builder.Append(escape switch
            {
                'b' => '\b',
                'f' => '\f',
                'n' => '\n',
                'r' => '\r',
                't' => '\t',
                'u' => (char)int.Parse(raw.AsSpan(i + 1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                _ => escape, // \" \\ \/
            });
            if (escape == 'u') i += 4;
        }
        return builder.ToString();
    }

    /// <summary>JavaScript JSON.stringify 的字符串转义：只转义引号、反斜杠、控制字符和孤立代理项。</summary>
    private static void WriteString(StringBuilder builder, string value)
    {
        builder.Append('"');
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            switch (c)
            {
                case '"': builder.Append("\\\""); break;
                case '\\': builder.Append("\\\\"); break;
                case '\b': builder.Append("\\b"); break;
                case '\f': builder.Append("\\f"); break;
                case '\n': builder.Append("\\n"); break;
                case '\r': builder.Append("\\r"); break;
                case '\t': builder.Append("\\t"); break;
                default:
                    if (c < 0x20)
                    {
                        builder.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
                    {
                        builder.Append(c).Append(value[++i]);
                    }
                    else if (char.IsSurrogate(c))
                    {
                        builder.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        builder.Append(c);
                    }
                    break;
            }
        }
        builder.Append('"');
    }

    /// <summary>JavaScript Number.prototype.toString（ECMA-262 Number::toString）的格式。</summary>
    internal static string JsNumber(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value)) return "null";
        if (value == 0) return "0";
        if (value < 0) return "-" + JsNumber(-value);

        // "R" 给出能往返的最短十进制数字；先拆成 value = 0.digits × 10^n，再按 JS 的规则排版
        var r = value.ToString("R", CultureInfo.InvariantCulture);
        var exponentIndex = r.IndexOfAny(['E', 'e']);
        var mantissa = exponentIndex >= 0 ? r[..exponentIndex] : r;
        var exponent = exponentIndex >= 0 ? int.Parse(r[(exponentIndex + 1)..], CultureInfo.InvariantCulture) : 0;

        var point = mantissa.IndexOf('.');
        var raw = point >= 0 ? mantissa.Remove(point, 1) : mantissa;
        var n = (point >= 0 ? point : mantissa.Length) + exponent;
        var trimmed = raw.TrimStart('0');
        n -= raw.Length - trimmed.Length;
        var digits = trimmed.TrimEnd('0');
        if (digits.Length == 0) return "0";
        var k = digits.Length;

        if (k <= n && n <= 21) return digits + new string('0', n - k);
        if (0 < n && n <= 21) return digits[..n] + "." + digits[n..];
        if (-6 < n && n <= 0) return "0." + new string('0', -n) + digits;

        var e = n - 1;
        var sign = e < 0 ? "-" : "+";
        var head = k == 1 ? digits : digits[..1] + "." + digits[1..];
        return $"{head}e{sign}{Math.Abs(e)}";
    }

    /// <summary>
    /// 冲突规则：UpdatedAt 更晚的胜出（删除也是一次修改）。时间相同时按内容的规范化 JSON 比较，
    /// 只为让每一端都选出同一个胜者。a 比 b 新返回正数。
    /// </summary>
    public static int Compare(SyncRecord a, SyncRecord b)
    {
        var timeA = Iso.ToUnixMs(a.UpdatedAt);
        var timeB = Iso.ToUnixMs(b.UpdatedAt);
        if (timeA != timeB) return timeA.CompareTo(timeB);

        var contentA = CanonicalJson(new JsonObject { ["deletedAt"] = a.DeletedAt, ["data"] = a.Data.DeepClone() });
        var contentB = CanonicalJson(new JsonObject { ["deletedAt"] = b.DeletedAt, ["data"] = b.Data.DeepClone() });
        return Math.Sign(string.CompareOrdinal(contentA, contentB));
    }

    public static bool IsNewer(SyncRecord incoming, SyncRecord existing) => Compare(incoming, existing) > 0;

    /// <summary>校验来自网络的记录，规则和 protocol.ts 的 parseSyncRecord 相同；不合法返回 null。</summary>
    public static SyncRecord? Parse(JsonNode? node)
    {
        if (node is not JsonObject obj) return null;
        if (!TryGetString(obj, "kind", out var kind) || !SyncKinds.IsKnown(kind)) return null;
        if (!TryGetString(obj, "id", out var id) || id.Length == 0 || id.Length > MaxIdLength) return null;
        if (!TryGetString(obj, "updatedAt", out var updatedAt) || !Iso.IsValid(updatedAt)) return null;

        string? deletedAt = null;
        if (obj["deletedAt"] is not null)
        {
            if (!TryGetString(obj, "deletedAt", out var deleted) || !Iso.IsValid(deleted)) return null;
            deletedAt = deleted;
        }

        if (obj["data"] is not JsonObject data) return null;
        if (!TryGetString(data, "id", out var dataId) || dataId != id) return null;
        if (CanonicalJson(data).Length > MaxRecordBytes) return null;

        return new SyncRecord(kind, id, updatedAt, deletedAt, (JsonObject)data.DeepClone());
    }

    private static bool TryGetString(JsonObject obj, string key, out string value)
    {
        value = "";
        if (obj[key] is not JsonValue v || v.GetValueKind() != JsonValueKind.String) return false;
        value = v.GetValue<string>();
        return true;
    }

    public static JsonObject ToJson(SyncRecord record) => new()
    {
        ["kind"] = record.Kind,
        ["id"] = record.Id,
        ["updatedAt"] = record.UpdatedAt,
        ["deletedAt"] = record.DeletedAt,
        ["data"] = record.Data.DeepClone(),
    };
}
