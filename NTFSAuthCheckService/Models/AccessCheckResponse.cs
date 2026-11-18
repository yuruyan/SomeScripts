namespace NTFSAuthCheckService.Models;

/// <summary>访问检查结果。</summary>
/// <param name="Path">规范化后的请求路径。</param>
/// <param name="User">请求中的用户名原文。</param>
/// <param name="Sid">解析出的用户 SID。</param>
/// <param name="IsDirectory">目标是目录（检查的是列目录权限）还是文件（读内容权限）。</param>
/// <param name="Allowed">请求的访问位是否全部被授予。</param>
/// <param name="GrantedAccess">实际授予的访问位。</param>
/// <param name="Win32Error">该次检查的错误码，0 表示无错误，5 表示 ERROR_ACCESS_DENIED。</param>
/// <param name="Warning">结果局限说明，例如 UNC 路径未检查共享权限。</param>
public sealed record AccessCheckResponse(
    string Path,
    string User,
    string Sid,
    bool IsDirectory,
    bool Allowed,
    uint GrantedAccess,
    int Win32Error,
    string? Warning);