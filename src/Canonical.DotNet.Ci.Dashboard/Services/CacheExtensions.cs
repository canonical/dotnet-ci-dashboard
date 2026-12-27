using Microsoft.Extensions.Caching.Memory;

namespace Canonical.DotNet.Ci.Dashboard.Services;

public static class CacheExtensions
{
    public static readonly TimeSpan FailTtl = TimeSpan.FromSeconds(60);

    /// <summary>Set by the warmup: entries expiring before this are fetched again instead of served.</summary>
    public static readonly AsyncLocal<DateTimeOffset?> RefreshBefore = new();

    static readonly Lock Gate = new();

    static long lastFetchedTicks;

    /// <summary>When the newest successful fetch of any entry finished; null until one has.</summary>
    // shortcut: one process-wide timestamp, not per page; track per key if pages need their own "as of".
    public static DateTimeOffset? LastFetchedAt => Interlocked.Read(ref lastFetchedTicks) is var t and > 0 ? new(t, TimeSpan.Zero) : null;

    static async Task<T> Timed<T>(Func<Task<T>> fetch)
    {
        var value = await fetch();
        Interlocked.Exchange(ref lastFetchedTicks, DateTimeOffset.UtcNow.UtcTicks);
        return value;
    }

    record Entry<T>(Lazy<Task<T>> Value, DateTimeOffset Expires, bool Faulted = false);

    /// <summary>
    /// Concurrent callers of one key share a single <paramref name="fetch"/>; a failure stays cached
    /// for <paramref name="failTtl"/> (null: 60s) so retries do not hammer the source.
    /// </summary>
    public static async Task<T> GetOrFetchAsync<T>(this IMemoryCache cache, string key, TimeSpan ttl, Func<Task<T>> fetch,
        Func<Exception, TimeSpan?>? failTtl = null)
    {
        Entry<T>? entry;
        lock (Gate)
            // Refresh only finished successes: in-flight and failed entries keep their own expiry.
            if (!cache.TryGetValue(key, out entry)
                || entry!.Expires < RefreshBefore.Value && entry.Value.IsValueCreated && entry.Value.Value.IsCompletedSuccessfully)
                entry = cache.Set(key, new Entry<T>(new(() => Timed(fetch)), DateTimeOffset.UtcNow + ttl), ttl);
        try { return await entry.Value.Value; }
        catch (Exception e) when (!entry.Faulted) // a cached failure keeps its first expiry
        {
            var wait = failTtl?.Invoke(e) ?? FailTtl;
            lock (Gate)
                if (cache.TryGetValue(key, out Entry<T>? current) && current == entry)
                    cache.Set(key, entry with { Expires = DateTimeOffset.UtcNow + wait, Faulted = true }, wait);
            throw;
        }
    }
}
