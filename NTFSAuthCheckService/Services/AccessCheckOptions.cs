namespace NTFSAuthCheckService.Services;

/// <summary>访问检查服务的配置项（appsettings.json 的 AccessCheck 段）。</summary>
public sealed class AccessCheckOptions {
    public const string SectionName = "AccessCheck";

    /// <summary>客户端上下文（按 SID）的缓存存活时间，单位分钟。组成员变化后由 TTL 兜底刷新。</summary>
    public int ClientContextTtlMinutes { get; set; } = 15;
}