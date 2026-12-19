using System.Collections.Concurrent;
using System.Threading.RateLimiting;
using Maguire.Platform.Application.Ports;

namespace Maguire.Platform.Api;

/// <summary>
/// Single-instance customer API rate limiter backed strictly by .NET built-in
/// <see cref="FixedWindowRateLimiter"/> (zero external gateway/Redis dependency).
/// </summary>
public sealed class DotNetFixedWindowCustomerRateLimiter : ICustomerRateLimiter, IDisposable
{
    private readonly ConcurrentDictionary<string, FixedWindowRateLimiter> _limiters = new(StringComparer.Ordinal);

    public bool TryAcquire(string appId, string endpointId, int permitsPerMinute)
    {
        if (permitsPerMinute <= 0)
        {
            return true;
        }

        string key = $"{appId}::{endpointId}::{permitsPerMinute}";
        FixedWindowRateLimiter limiter = _limiters.GetOrAdd(
            key,
            _ => new FixedWindowRateLimiter(new FixedWindowRateLimiterOptions
            {
                PermitLimit = permitsPerMinute,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true,
            }));

        using RateLimitLease lease = limiter.AttemptAcquire(1);
        return lease.IsAcquired;
    }

    public void Dispose()
    {
        foreach (FixedWindowRateLimiter limiter in _limiters.Values)
        {
            limiter.Dispose();
        }

        _limiters.Clear();
    }
}
