using System.Collections.Concurrent;
using Maguire.Platform.Application.Ports;

namespace Maguire.Platform.Application.Services;

/// <summary>
/// Thread-safe auth-scoped short cache (default 5s TTL) keyed by
/// <c>(runtimeId, principalScopeKey, effectiveTenantFilter, endpointAndQueryHash)</c>.
/// Invalidated immediately on any mutation within the matching <c>(runtimeId, tenantId)</c>.
/// </summary>
public sealed class InMemoryPlatformShortCache(TimeProvider? timeProvider = null, int defaultTtlSeconds = 5)
    : IPlatformShortCache
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private readonly ConcurrentDictionary<CacheKey, CacheEntry> _entries = new();
    private readonly ConcurrentDictionary<CacheKey, SemaphoreSlim> _locks = new();
    private int _ttlSeconds = Math.Clamp(defaultTtlSeconds, 1, 10);

    public int CurrentTtlSeconds
    {
        get => Volatile.Read(ref _ttlSeconds);
        set => Volatile.Write(ref _ttlSeconds, Math.Clamp(value, 1, 10));
    }

    public async Task<T> GetOrCreateAsync<T>(
        string runtimeId,
        string principalScopeKey,
        string? effectiveTenantFilter,
        string endpointAndQueryHash,
        Func<CancellationToken, Task<T>> factory,
        TimeSpan? ttl = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(factory);
        string normalizedRuntime = Normalize(runtimeId);
        string normalizedPrincipal = Normalize(principalScopeKey);
        string normalizedTenant = string.IsNullOrWhiteSpace(effectiveTenantFilter) ? "*" : effectiveTenantFilter.Trim();
        string normalizedEndpoint = Normalize(endpointAndQueryHash);

        CacheKey key = new(normalizedRuntime, normalizedPrincipal, normalizedTenant, normalizedEndpoint);
        DateTimeOffset now = _timeProvider.GetUtcNow();
        if (_entries.TryGetValue(key, out CacheEntry existing) && existing.ExpiresAtUtc > now && existing.Value is T hit)
        {
            return hit;
        }

        SemaphoreSlim gate = _locks.GetOrAdd(key, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            now = _timeProvider.GetUtcNow();
            if (_entries.TryGetValue(key, out existing) && existing.ExpiresAtUtc > now && existing.Value is T hitAfterLock)
            {
                return hitAfterLock;
            }

            T created = await factory(ct).ConfigureAwait(false);
            TimeSpan effectiveTtl = ttl ?? TimeSpan.FromSeconds(CurrentTtlSeconds);
            if (effectiveTtl > TimeSpan.Zero)
            {
                _entries[key] = new CacheEntry(created!, _timeProvider.GetUtcNow().Add(effectiveTtl));
            }

            PruneExpiredIfLarge(now);
            return created;
        }
        finally
        {
            gate.Release();
        }
    }

    public void Invalidate(string runtimeId, string? tenantId = null)
    {
        string normalizedRuntime = Normalize(runtimeId);
        string? normalizedTenant = string.IsNullOrWhiteSpace(tenantId) ? null : tenantId.Trim();

        foreach (CacheKey key in _entries.Keys)
        {
            if (!string.Equals(key.RuntimeId, normalizedRuntime, StringComparison.Ordinal))
            {
                continue;
            }

            if (normalizedTenant is null ||
                string.Equals(key.TenantFilter, "*", StringComparison.Ordinal) ||
                string.Equals(key.TenantFilter, normalizedTenant, StringComparison.Ordinal))
            {
                _entries.TryRemove(key, out _);
            }
        }
    }

    private void PruneExpiredIfLarge(DateTimeOffset now)
    {
        if (_entries.Count < 512)
        {
            return;
        }

        foreach (KeyValuePair<CacheKey, CacheEntry> kvp in _entries)
        {
            if (kvp.Value.ExpiresAtUtc <= now)
            {
                _entries.TryRemove(kvp.Key, out _);
            }
        }
    }

    private static string Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "default" : value.Trim();

    private readonly record struct CacheKey(
        string RuntimeId,
        string PrincipalScopeKey,
        string TenantFilter,
        string EndpointAndQueryHash);

    private readonly record struct CacheEntry(object Value, DateTimeOffset ExpiresAtUtc);
}
