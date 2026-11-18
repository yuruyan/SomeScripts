using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace NTFSAuthCheckService.Authz;

/// <summary>访问检查结果。</summary>
/// <param name="RequestedAccess">请求的访问位。</param>
/// <param name="GrantedAccess">实际授予的访问位。</param>
/// <param name="Win32Error">该次检查的错误码，0 表示无错误，5 表示 ERROR_ACCESS_DENIED。</param>
public readonly record struct AccessCheckResult(
    FileAccessRights RequestedAccess,
    FileAccessRights GrantedAccess,
    int Win32Error) {
    /// <summary>请求的所有位是否都被授予。</summary>
    public bool Allowed => (GrantedAccess & RequestedAccess) == RequestedAccess;

    /// <summary>被拒绝的位。</summary>
    public FileAccessRights Denied => RequestedAccess & ~GrantedAccess;
}

/// <summary>
/// 进程内复用的 Authz 资源管理器。初始化约 3 ms，全进程生命周期复用一次即可。
/// </summary>
public sealed class AuthzSession : IDisposable {
    private IntPtr _handle;

    public AuthzSession() {
        // 必须带 AUTHZ_RM_FLAG_NO_AUDIT：普通用户没有 SeSecurityPrivilege，flags=0 会失败（1314）。
        if (!Native.AuthzInitializeResourceManager(
                Native.AuthzRmFlagNoAudit, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                "NTFSAuthCheckService", out _handle)) {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "AuthzInitializeResourceManager 失败");
        }
    }

    internal IntPtr Handle => _handle == IntPtr.Zero
        ? throw new ObjectDisposedException(nameof(AuthzSession))
        : _handle;

    /// <summary>
    /// 为指定用户建立客户端上下文：内部按该 SID 做一次 LSA 网络登录以展开传递组成员
    /// （含域组嵌套、SIDHistory 与本地别名），冷约 10 ms、热约 3 ms。每个用户缓存一个即可。
    /// 不需要该用户的密码，也不需要调用方提权。
    /// </summary>
    public AuthzClientContext CreateClient(SecurityIdentifier userSid) => new(this, userSid);

    public void Dispose() {
        if (_handle == IntPtr.Zero) {
            return;
        }

        Native.AuthzFreeResourceManager(_handle);
        _handle = IntPtr.Zero;
    }
}

/// <summary>
/// 某个用户的安全上下文（等价于该用户网络登录令牌的组集合）。只读，可跨线程共享；
/// 组成员变化后应重建（TTL 10~30 分钟足够）。
/// </summary>
public sealed class AuthzClientContext : IDisposable {
    private IntPtr _handle;

    internal AuthzClientContext(AuthzSession session, SecurityIdentifier userSid) {
        ArgumentNullException.ThrowIfNull(userSid);
        ArgumentNullException.ThrowIfNull(session);
        UserSid = userSid;

        byte[] sidBytes = new byte[userSid.BinaryLength];
        userSid.GetBinaryForm(sidBytes, 0);

        IntPtr buffer = Marshal.AllocHGlobal(sidBytes.Length);
        try {
            Marshal.Copy(sidBytes, 0, buffer, sidBytes.Length);

            // flags = 0：由 LSA 依据 SID 生成上下文。域不可达或账号不存在时这里抛异常，
            // 调用方应降级为“未知”而不是“无权限”。
            if (!Native.AuthzInitializeContextFromSid(
                    0, buffer, session.Handle, IntPtr.Zero, default, IntPtr.Zero, out IntPtr handle)) {
                throw new Win32Exception(
                    Marshal.GetLastPInvokeError(), $"AuthzInitializeContextFromSid({userSid.Value}) 失败");
            }

            _handle = handle;
        } finally {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public SecurityIdentifier UserSid { get; }

    internal IntPtr Handle => _handle == IntPtr.Zero
        ? throw new ObjectDisposedException(nameof(AuthzClientContext))
        : _handle;

    public void Dispose() {
        if (_handle == IntPtr.Zero) {
            return;
        }

        Native.AuthzFreeContext(_handle);
        _handle = IntPtr.Zero;
    }
}

/// <summary>账号名 → SID。LSA LookupAccountName，约 0.8 ms。</summary>
public static class SidResolver {
    /// <summary>接受 "S-1-5-..."、"域\账号"、"账号@域"。</summary>
    public static SecurityIdentifier Resolve(string account) {
        ArgumentException.ThrowIfNullOrWhiteSpace(account);
        return account.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase)
            ? new SecurityIdentifier(account)
            : (SecurityIdentifier)new NTAccount(account).Translate(typeof(SecurityIdentifier));
    }
}