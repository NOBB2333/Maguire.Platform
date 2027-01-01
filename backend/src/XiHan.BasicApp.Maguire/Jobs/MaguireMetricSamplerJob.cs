// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SqlSugar;
using XiHan.BasicApp.Maguire.Domain.Entities;
using XiHan.BasicApp.Maguire.Infrastructure;
using XiHan.BasicApp.Maguire.Operations.MgPackages;
using XiHan.BasicApp.Runtime.Persistence;
using XiHan.Framework.Persistence.Abstractions.Identifiers;
using XiHan.Framework.Persistence.SqlSugar;
using XiHan.Framework.Primitives;
using XiHan.Framework.Scheduling.Abstractions.Jobs;

namespace XiHan.BasicApp.Maguire.Jobs;

/// <summary>
/// Maguire 运行时分钟级指标采样作业
/// </summary>
/// <remarks>
/// 按分钟周期采样全部启用的运行时，从运行摘要、失败汇总、资源快照与等待直方图提取真实指标写入 <see cref="MgMetricBucket"/>
/// </remarks>
/// <param name="scopes">作用域工厂</param>
/// <param name="clock">时间源</param>
/// <param name="logger">日志记录器</param>
public sealed partial class MaguireMetricSamplerJob(IServiceScopeFactory scopes, TimeProvider clock, ILogger<MaguireMetricSamplerJob> logger) : IJob
{
    /// <summary>
    /// 作业注册名称
    /// </summary>
    public const string Name = "maguire.metrics.sampler";

    /// <inheritdoc />
    public async ValueTask<Result> RunAsync(JobRun run, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(context);
        var ct = context.CancellationToken;

        var runtimes = await StoreScope.ReadAsync(scopes, static async (services, token) =>
        {
            var gateway = services.GetRequiredService<MaguireRuntimeGateway>();
            return await gateway.ListEnabledRuntimesAsync(null, token).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);

        if (runtimes.Count == 0)
        {
            return Result.Success();
        }

        var now = clock.GetUtcNow();
        var bucketUtc = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0, TimeSpan.Zero);
        var sampledCount = 0;

        foreach (var runtime in runtimes)
        {
            try
            {
                var metrics = await SampleRuntimeMetricsAsync(runtime, ct).ConfigureAwait(false);
                if (metrics.Count == 0)
                {
                    continue;
                }

                await PersistBucketsAsync(runtime.OwnerTenantId, runtime.RuntimeCode, "all", bucketUtc, metrics, ct).ConfigureAwait(false);
                sampledCount++;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogSampleFailed(logger, exception, runtime.RuntimeCode);
            }
        }

        LogSampleCompleted(logger, runtimes.Count, sampledCount, bucketUtc);

        await ListMgPackages.SyncEnabledRuntimesAsync(scopes, ct).ConfigureAwait(false);
        await PurgeExpiredRpmBucketsAsync(now, ct).ConfigureAwait(false);
        return Result.Success();
    }

    /// <summary>
    /// 清理过期的分钟级 RPM 限流桶记录
    /// </summary>
    /// <param name="now">当前 UTC 时间</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>异步任务</returns>
    private async Task PurgeExpiredRpmBucketsAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var cutoff = now.ToUniversalTime().AddMinutes(-5).ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture);
        try
        {
            await StoreScope.WriteAsync(scopes, async (services, token) =>
            {
                var uow = services.GetRequiredService<SqlSugarUnitOfWork>();
                var client = uow.ConnectionFor(typeof(MgQuotaUsage));
                const string sql = "DELETE FROM mg_quota_usage WHERE period_kind = 'rpm' AND period_key < @cutoff";
                await client.Ado.ExecuteCommandAsync(sql, new SugarParameter("@cutoff", cutoff)).ConfigureAwait(false);
                _ = token;
                return Result.Success();
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogSampleFailed(logger, exception, "rpm-cleanup");
        }
    }

    /// <summary>
    /// 对单个运行时执行摘要与资源快照采集
    /// </summary>
    /// <param name="runtime">目标运行时连接</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>采集到的指标键值对</returns>
    private async Task<List<(string MetricName, double Value)>> SampleRuntimeMetricsAsync(MgRuntimeConnection runtime, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var gateway = scope.ServiceProvider.GetRequiredService<MaguireRuntimeGateway>();
        var results = new List<(string MetricName, double Value)>();

        var summaryTask = gateway.GetAsync(runtime, "/v1/runs/summary", cancellationToken);
        var failuresTask = gateway.GetAsync(runtime, "/v1/failures?mode=current&includeSummary=true&limit=1", cancellationToken);
        var resourcesTask = gateway.GetAsync(runtime, "/v1/resources/snapshot", cancellationToken);
        var waitAgeTask = gateway.GetAsync(runtime, "/v1/cluster/wait-age-histogram", cancellationToken);
        await Task.WhenAll(summaryTask, failuresTask, resourcesTask, waitAgeTask).ConfigureAwait(false);

        var summary = summaryTask.Result;
        if (summary.IsSuccess && summary.Payload is { } summaryJson)
        {
            if (MaguireJsonHelpers.ReadDouble(summaryJson, "activeRunCount", "activeRuns", "runningRuns") is { } activeRuns)
            {
                results.Add(("active_runs", activeRuns));
            }
        }

        var failures = failuresTask.Result;
        if (failures.IsSuccess && failures.Payload is { } failuresJson
            && MaguireJsonHelpers.ReadNestedInt64(failuresJson, "summary", "totalCount") is { } totalFailures)
        {
            results.Add(("failures", totalFailures));
        }

        var resources = resourcesTask.Result;
        if (resources.IsSuccess && resources.Payload is { } resourceJson)
        {
            var browsers = MaguireJsonHelpers.ReadNestedInt64(resourceJson, "browserSessions", "activeSessionCount")
                ?? MaguireJsonHelpers.ReadInt64(resourceJson, "browserActiveSessions", "activeBrowserSessions");
            if (browsers is { } browserCount)
            {
                results.Add(("browser_active_sessions", browserCount));
            }
        }

        var waitAge = waitAgeTask.Result;
        if (waitAge.IsSuccess && waitAge.Payload is { } waitAgeJson
            && MaguireJsonHelpers.ReadDouble(waitAgeJson, "oldestWaitingMs") is { } oldestWaitMs)
        {
            results.Add(("queue_wait_ms", oldestWaitMs));
        }

        return results;
    }

    /// <summary>
    /// 将采集指标写入或更新分钟级聚合桶
    /// </summary>
    /// <param name="ownerTenantId">属主租户标识</param>
    /// <param name="runtimeCode">运行时编码</param>
    /// <param name="tenantId">目标租户标识</param>
    /// <param name="bucketUtc">对齐后的分钟时间桶</param>
    /// <param name="metrics">指标列表</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>异步任务</returns>
    private async Task PersistBucketsAsync(
        string ownerTenantId,
        string runtimeCode,
        string tenantId,
        DateTimeOffset bucketUtc,
        List<(string MetricName, double Value)> metrics,
        CancellationToken cancellationToken)
    {
        var outcome = await StoreScope.WriteAsync(scopes, async (services, token) =>
        {
            var uow = services.GetRequiredService<SqlSugarUnitOfWork>();
            var ids = services.GetRequiredService<IIdGenerator<Guid>>();
            var client = uow.ConnectionFor(typeof(MgMetricBucket));

            foreach (var (metricName, value) in metrics)
            {
                var existing = await client.Queryable<MgMetricBucket>()
                    .Where(b => b.OwnerTenantId == ownerTenantId
                        && b.RuntimeCode == runtimeCode
                        && b.TargetTenantId == tenantId
                        && b.MetricName == metricName
                        && b.DimensionKey == "all"
                        && b.BucketUtc == bucketUtc)
                    .FirstAsync(token)
                    .ConfigureAwait(false);

                if (existing is not null)
                {
                    existing.SampleCount++;
                    existing.DeltaValue = value - existing.LatestValue;
                    existing.LatestValue = value;
                    existing.MinValue = Math.Min(existing.MinValue, value);
                    existing.MaxValue = Math.Max(existing.MaxValue, value);
                    existing.ConcurrencyStamp = Guid.NewGuid().ToString("N");
                    await client.Updateable(existing).ExecuteCommandAsync(token).ConfigureAwait(false);
                    continue;
                }

                // 查询上一桶最新值以计算增量
                var previous = await client.Queryable<MgMetricBucket>()
                    .Where(b => b.OwnerTenantId == ownerTenantId
                        && b.RuntimeCode == runtimeCode
                        && b.TargetTenantId == tenantId
                        && b.MetricName == metricName
                        && b.DimensionKey == "all"
                        && b.BucketUtc < bucketUtc)
                    .OrderByDescending(b => b.BucketUtc)
                    .FirstAsync(token)
                    .ConfigureAwait(false);

                var bucket = new MgMetricBucket
                {
                    Id = ids.NewId(),
                    ConcurrencyStamp = Guid.NewGuid().ToString("N"),
                    OwnerTenantId = ownerTenantId,
                    RuntimeCode = runtimeCode,
                    TargetTenantId = tenantId,
                    MetricName = metricName,
                    DimensionKey = "all",
                    BucketUtc = bucketUtc,
                    SampleCount = 1,
                    LatestValue = value,
                    MinValue = value,
                    MaxValue = value,
                    DeltaValue = previous is null ? 0 : value - previous.LatestValue,
                };
                await client.Insertable(bucket).ExecuteCommandAsync(token).ConfigureAwait(false);
            }

            return Result.Success();
        }, cancellationToken).ConfigureAwait(false);

        outcome.ThrowIfFailure();
    }

    /// <summary>
    /// 记录采样周期完成日志
    /// </summary>
    /// <param name="logger">日志记录器</param>
    /// <param name="totalRuntimes">启用的运行时总数</param>
    /// <param name="sampledRuntimes">成功写入桶的运行时数</param>
    /// <param name="bucketUtc">采样时间桶</param>
    [LoggerMessage(Level = LogLevel.Debug, Message = "Maguire metric sampler processed {SampledRuntimes}/{TotalRuntimes} runtimes for bucket {BucketUtc:O}.")]
    private static partial void LogSampleCompleted(ILogger logger, int totalRuntimes, int sampledRuntimes, DateTimeOffset bucketUtc);

    /// <summary>
    /// 记录单运行时采样失败日志
    /// </summary>
    /// <param name="logger">日志记录器</param>
    /// <param name="exception">异常实例</param>
    /// <param name="runtimeCode">运行时编码</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Maguire metric sampler failed for runtime '{RuntimeCode}'.")]
    private static partial void LogSampleFailed(ILogger logger, Exception exception, string runtimeCode);
}
