using System.Security.Cryptography;
using System.Text;
using PersonalWorkbench.Core.Sync;

namespace PersonalWorkbench.App.Services;

/// <summary>
/// 同步令牌用 Windows DPAPI 加密后存进数据库：只有当前 Windows 用户能解开，
/// 别人拷走 workbench.sqlite3 也拿不到令牌。（macOS 版存在钥匙串里。）
/// </summary>
public sealed class DpapiTokenProtector : ITokenProtector
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("personal-workbench-sync-token");

    public string Protect(string token) =>
        System.Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(token), Entropy, DataProtectionScope.CurrentUser));

    public string Unprotect(string protectedToken) =>
        Encoding.UTF8.GetString(ProtectedData.Unprotect(System.Convert.FromBase64String(protectedToken), Entropy, DataProtectionScope.CurrentUser));
}
