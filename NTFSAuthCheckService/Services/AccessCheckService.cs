using NTFSAuthCheckService.Authz;
using NTFSAuthCheckService.Models;
using System.ComponentModel;

namespace NTFSAuthCheckService.Services;

/// <summary>绝对路径 + 用户 → 读取权限判定。</summary>
public sealed class AccessCheckService {
    private const string UncWarning =
        "仅评估 NTFS DACL；UNC 共享权限（share ACL）未检查，结果不代表最终可访问性。";

    private readonly ClientContextCache _cache;
    private readonly ILogger<AccessCheckService> _logger;

    public AccessCheckService(ClientContextCache cache, ILogger<AccessCheckService> logger) {
        _cache = cache;
        _logger = logger;
    }

    /// <exception cref="ArgumentException">path 不是绝对路径，或 user 为空/非法。</exception>
    /// <exception cref="FileNotFoundException">文件不存在。</exception>
    /// <exception cref="DirectoryNotFoundException">目录或路径不存在。</exception>
    /// <exception cref="UnauthorizedAccessException">服务账户读不到目标的安全描述符。</exception>
    /// <exception cref="UserContextUnavailableException">无法为目标用户建立访问检查上下文。</exception>
    /// <exception cref="Win32Exception">AuthzAccessCheck 内部失败。</exception>
    public AccessCheckResponse Check(string path, string user) {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(user);

        path = path.Trim();
        if (!Path.IsPathFullyQualified(path)) {
            throw new ArgumentException("path 必须是绝对路径（本地盘符或 UNC）", nameof(path));
        }

        // 一次 GetAttributes 同时给出存在性、可访问性与类型，避免 Directory.Exists 再发一次 I/O。
        FileAttributes attributes = File.GetAttributes(path);
        bool isDirectory = (attributes & FileAttributes.Directory) != 0;

        ClientContextCache.Lease lease;
        try {
            lease = _cache.Acquire(user);
        } catch (Win32Exception ex) {
            // 域不可达 / 无法为该 SID 建立上下文：结论未知，绝不能降级成“无权限”。
            throw new UserContextUnavailableException(user, ex);
        }

        using (lease) {
            byte[] descriptor = FileAccessChecker.ReadSecurityDescriptor(path, isDirectory);
            AccessCheckResult result = FileAccessChecker.Check(lease.Context, descriptor, FileAccessRights.Read);

            _logger.LogDebug(
                "访问检查 user={User} sid={Sid} allowed={Allowed} win32={Win32Error}",
                user, lease.UserSid.Value, result.Allowed, result.Win32Error);

            return new AccessCheckResponse(
                path,
                user,
                lease.UserSid.Value,
                isDirectory,
                result.Allowed,
                (uint)result.GrantedAccess,
                result.Win32Error,
                path.StartsWith(@"\\", StringComparison.Ordinal) ? UncWarning : null);
        }
    }
}