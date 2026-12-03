namespace NTFSAuthCheckService.Services;

/// <summary>
/// 无法为目标用户建立 Authz 客户端上下文（如域不可达、LSA 登录失败）。
/// 专门区分于“无权限”：调用方应把结果当作“未知”，而不是 200 + allowed=false。
/// </summary>
public sealed class UserContextUnavailableException : Exception {
    public UserContextUnavailableException(string user, Exception inner)
        : base($"无法为 {user} 建立访问检查上下文：{inner.Message}", inner) {
        User = user;
    }

    public string User { get; }
}