using Microsoft.Extensions.Options;
using NTFSAuthCheckService.Authz;
using System.Collections.Concurrent;
using System.Security.Principal;

namespace NTFSAuthCheckService.Services;

/// <summary>
/// SID → <see cref="AuthzClientContext"/> 的进程内缓存，带 TTL 与引用计数。
/// 引用计数保证正在执行的 <c>AuthzAccessCheck</c> 不会因为 TTL 到期或缓存销毁拿到已释放的原生句柄。
/// 不缓存安全描述符：ACL 可能随时被改，缓存会返回陈旧结论。
/// </summary>
public sealed class ClientContextCache : IDisposable {
    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly AuthzSession _session;
    private readonly TimeSpan _ttl;
    private readonly object _publishGate = new();
    private volatile bool _disposed;

    public ClientContextCache(AuthzSession session, IOptions<AccessCheckOptions> options) {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(options);
        _session = session;
        _ttl = TimeSpan.FromMinutes(options.Value.ClientContextTtlMinutes);
    }

    /// <summary>
    /// 取得某账号的上下文租约。账号先解析成 SID，所以 <c>cst\1094</c>、<c>1094@cst</c> 与 SID
    /// 三种写法共享同一个上下文。租约必须 Dispose，否则引用计数泄漏、上下文永不释放。
    /// </summary>
    internal Lease Acquire(string account) {
        SecurityIdentifier sid = SidResolver.Resolve(account);
        string key = sid.Value;

        while (true) {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_entries.TryGetValue(key, out Entry? existing)) {
                if (existing.ExpiresAt > DateTimeOffset.UtcNow) {
                    if (existing.TryAcquire()) {
                        // 命中的条目可能已被并发替换，只有仍是当前实例才可用。
                        if (_entries.TryGetValue(key, out Entry? current) && ReferenceEquals(current, existing)) {
                            return new Lease(existing, sid);
                        }

                        existing.Release();
                    }

                    continue;
                }

                // 已过期：只移除该实例；有租约时等最后一个 Release 再释放。
                if (_entries.TryRemove(new KeyValuePair<string, Entry>(key, existing))) {
                    existing.Retire();
                }

                continue;
            }

            // 未命中：锁外建立上下文（LSA 网络登录，可能阻塞数十毫秒）。
            AuthzClientContext created = _session.CreateClient(sid);
            var entry = new Entry(created, DateTimeOffset.UtcNow + _ttl);

            bool published;
            lock (_publishGate) {
                if (_disposed) {
                    created.Dispose();
                    throw new ObjectDisposedException(nameof(ClientContextCache));
                }

                published = _entries.TryAdd(key, entry);
            }

            if (!published) {
                // 并发竞争者先插入：销毁自己刚创建的上下文后重试。
                created.Dispose();
                continue;
            }

            if (entry.TryAcquire()) {
                return new Lease(entry, sid);
            }

            // 不可达：新条目在本次引用之前不会进入已释放状态。
            continue;
        }
    }

    public void Dispose() {
        List<Entry> removed = new();

        lock (_publishGate) {
            if (_disposed) {
                return;
            }

            _disposed = true;
            foreach (string key in _entries.Keys) {
                if (_entries.TryRemove(key, out Entry? entry)) {
                    removed.Add(entry);
                }
            }
        }

        foreach (Entry entry in removed) {
            entry.Retire();
        }
    }

    /// <summary>某个上下文的租约，Dispose 时归还引用。</summary>
    internal sealed class Lease : IDisposable {
        private Entry? _entry;

        internal Lease(Entry entry, SecurityIdentifier userSid) {
            _entry = entry;
            Context = entry.Context;
            UserSid = userSid;
        }

        internal AuthzClientContext Context { get; }

        internal SecurityIdentifier UserSid { get; }

        public void Dispose() {
            Interlocked.Exchange(ref _entry, null)?.Release();
        }
    }

    /// <summary>缓存项：原生上下文 + 过期时间 + 引用计数。销毁在最后一个租约归还时发生。</summary>
    internal sealed class Entry {
        private readonly object _gate = new();
        private int _refCount;
        private bool _retired;
        private bool _disposed;

        internal Entry(AuthzClientContext context, DateTimeOffset expiresAt) {
            Context = context;
            ExpiresAt = expiresAt;
        }

        internal AuthzClientContext Context { get; }

        internal DateTimeOffset ExpiresAt { get; }

        internal bool TryAcquire() {
            lock (_gate) {
                if (_disposed) {
                    return false;
                }

                _refCount++;
                return true;
            }
        }

        internal void Release() {
            AuthzClientContext? dispose = null;

            lock (_gate) {
                if (--_refCount == 0 && _retired && !_disposed) {
                    _disposed = true;
                    dispose = Context;
                }
            }

            dispose?.Dispose();
        }

        internal void Retire() {
            AuthzClientContext? dispose = null;

            lock (_gate) {
                _retired = true;
                if (_refCount == 0 && !_disposed) {
                    _disposed = true;
                    dispose = Context;
                }
            }

            dispose?.Dispose();
        }
    }
}