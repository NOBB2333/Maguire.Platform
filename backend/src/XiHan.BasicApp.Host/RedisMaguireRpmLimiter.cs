// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using StackExchange.Redis;
using XiHan.BasicApp.Maguire.Infrastructure;
using XiHan.Framework.Caching.Redis;

namespace XiHan.BasicApp.Host;

/// <summary>
/// 基于 Redis Lua 的 UTC 固定分钟限流器
/// </summary>
/// <remarks>
/// 与 <c>mg_quota_usage</c> 的 <c>period_kind = "rpm"</c> 保持完全一致的固定 UTC 分钟桶语义（非 GCRA 连续补充），避免双轨行为差异
/// </remarks>
/// <param name="connection">Redis 多路复用连接</param>
/// <param name="options">Redis 缓存配置（复用键前缀）</param>
internal sealed class RedisMaguireRpmLimiter(
    IConnectionMultiplexer connection,
    RedisCachingOptions options) : IMaguireRpmLimiter
{
    private const int BucketTtlSeconds = 120;

    private const string FixedMinuteScript = """
        local current = tonumber(redis.call('GET', KEYS[1]) or '0')
        if current >= tonumber(ARGV[1]) then
            return 0
        end
        current = redis.call('INCR', KEYS[1])
        if current == 1 then
            redis.call('EXPIRE', KEYS[1], ARGV[2])
        end
        return 1
        """;

    private readonly string _keyPrefix = options.KeyPrefix ?? string.Empty;

    /// <inheritdoc />
    public async ValueTask<(bool Allowed, int RetryAfterSeconds)> TryAcquireAsync(
        Guid grantId,
        int rpmLimit,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var utcNow = nowUtc.ToUniversalTime();
        var retryAfterSeconds = Math.Max(1, 60 - utcNow.Second);
        if (rpmLimit <= 0)
        {
            return (true, retryAfterSeconds);
        }

        var minuteKey = utcNow.ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture);
        var redisKey = new RedisKey($"{_keyPrefix}basicapp:maguire:grant-rpm:{grantId:N}:{minuteKey}");
        var result = await connection.GetDatabase().ScriptEvaluateAsync(
            FixedMinuteScript,
            [redisKey],
            [rpmLimit, BucketTtlSeconds]).ConfigureAwait(false);
        return ((long)result == 1, retryAfterSeconds);
    }
}
