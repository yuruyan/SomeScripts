namespace NTFSAuthCheckService.Models;

/// <summary>访问检查请求：绝对路径 + 用户名（域\账号、账号@域 或 SID）。</summary>
public sealed record AccessCheckRequest(string Path, string User);