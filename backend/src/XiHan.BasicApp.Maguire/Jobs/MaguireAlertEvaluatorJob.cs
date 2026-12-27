// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XiHan.BasicApp.Maguire.Domain.Entities;
using XiHan.BasicApp.Maguire.Infrastructure;
using XiHan.BasicApp.Runtime.Persistence;
using XiHan.Framework.Persistence.Abstractions.Identifiers;
using XiHan.Framework.Persistence.SqlSugar;
using XiHan.Framework.Primitives;
using XiHan.Framework.Scheduling.Abstractions.Jobs;

namespace XiHan.BasicApp.Maguire.Jobs;

/// <summary>
/// Maguire 告警规则自动评估作业
/// </summary>
/// <remarks>
/// 按周期评估已启用的 <see cref="MgAlertRule"/>（<c>failure_rate</c>、<c>queue_wait</c>、<c>worker_offline</c>、<c>quota_exhaustion</c>、<c>runtime_unreachable</c>），按 <c>(RuleId, RuntimeCode)</c> 去重并自动恢复已解除的 <c>open</c> 事件
/// </remarks>
/// <param name="scopes">作用域工厂</param>
/// <param name="clock">时间源</param>
/// <param name="logger">日志记录器</param>
public sealed partial class MaguireAlertEvaluatorJob(
    IServiceScopeFactory scopes,
    TimeProvider clock,
    ILogger<MaguireAlertEvaluatorJob> logger) : IJob
{
    /// <summary>
    /// 作业注册名称
    /// </summary>
    public const string Name = "maguire.alerts.evaluator";

    /// <inheritdoc />
    public async ValueTask<Result> RunAsync(JobRun run, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(context);
        return await EvaluateAllAsync(scopes, clock, logger, context.CancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 执行一轮全量告警规则评估与恢复
    /// </summary>
    /// <param name="scopes">作用域工厂</param>
    /// <param name="clock">时间源</param>
    /// <param name="logger">日志记录器</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>评估结果</returns>
    public static async Task<Result> EvaluateAllAsync(
        IServiceScopeFactory scopes,
        TimeProvider clock,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scopes);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(logger);

        var now = clock.GetUtcNow();
        var (rules, runtimes) = await StoreScope.ReadAsync(scopes, static async (services, token) =>
        {
            var uow = services.GetRequiredService<SqlSugarUnitOfWork>();
            var enabledRules = await uow.ConnectionFor(typeof(MgAlertRule))
                .Queryable<MgAlertRule>()
                .Where(r => !r.IsDeleted && r.IsEnabled)
                .ToListAsync(token)
                .ConfigureAwait(false);
            var allRuntimes = await uow.ConnectionFor(typeof(MgRuntimeConnection))
                .Queryable<MgRuntimeConnection>()
                .Where(r => !r.IsDeleted)
                .ToListAsync(token)
                .ConfigureAwait(false);
            return (enabledRules, allRuntimes);
        }, cancellationToken).ConfigureAwait(false);

        if (rules.Count == 0)
        {
            return Result.Success();
        }

        var opened = 0;
        var updated = 0;
        var resolved = 0;

        foreach (var rule in rules)
        {
            // 按规则属主租户与运行时编码匹配目标集合
            var matchedRuntimes = runtimes
                .Where(r => string.Equals(r.OwnerTenantId, rule.OwnerTenantId, StringComparison.Ordinal)
                    && (string.Equals(rule.RuntimeCode, "*", StringComparison.Ordinal)
                        || string.Equals(r.RuntimeCode, rule.RuntimeCode, StringComparison.Ordinal)))
                .ToList();

            var targets = new List<(string RuntimeCode, MgRuntimeConnection? Runtime)>();
            if (matchedRuntimes.Count > 0)
            {
                targets.AddRange(matchedRuntimes.Select(static r => (r.RuntimeCode, (MgRuntimeConnection?)r)));
            }
            else if (string.Equals(rule.RuleKind, "quota_exhaustion", StringComparison.OrdinalIgnoreCase)
                || string.Equals(rule.RuleKind, "failure_rate", StringComparison.OrdinalIgnoreCase))
            {
                // 配额耗尽与调用失败率规则在未登记运行时时仍可按规则范围评估
                targets.Add((rule.RuntimeCode, null));
            }

            foreach (var (runtimeCode, runtime) in targets)
            {
                try
                {
                    var evaluation = await EvaluateRuleForTargetAsync(scopes, rule, runtimeCode, runtime, now, cancellationToken).ConfigureAwait(false);
                    if (evaluation is null)
                    {
                        continue;
                    }

                    var transition = await ApplyIncidentStateAsync(scopes, rule, runtimeCode, evaluation, now, cancellationToken).ConfigureAwait(false);
                    opened += transition.Opened;
                    updated += transition.Updated;
                    resolved += transition.Resolved;
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    LogRuleEvaluationFailed(logger, exception, rule.Id, rule.RuleKind, runtimeCode);
                }
            }
        }

        LogEvaluationCompleted(logger, rules.Count, opened, updated, resolved);
        return Result.Success();
    }

    /// <summary>
    /// 评估单条规则在目标运行时上的当前状态
    /// </summary>
    /// <param name="scopes">作用域工厂</param>
    /// <param name="rule">待评估规则</param>
    /// <param name="runtimeCode">目标运行时编码</param>
    /// <param name="runtime">目标运行时实体（可为空）</param>
    /// <param name="now">当前 UTC 时间</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>评估结论；无法判定时返回空（不误触发或误恢复）</returns>
    private static async Task<RuleEvaluation?> EvaluateRuleForTargetAsync(
        IServiceScopeFactory scopes,
        MgAlertRule rule,
        string runtimeCode,
        MgRuntimeConnection? runtime,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var windowMinutes = Math.Max(1, rule.WindowMinutes);
        var windowStart = now.AddMinutes(-windowMinutes);
        var kind = rule.RuleKind.Trim().ToLowerInvariant();

        switch (kind)
        {
            case "runtime_unreachable":
                if (runtime is null || !runtime.IsEnabled)
                {
                    return null;
                }

                var unreachable = string.Equals(runtime.LastHealthState, "unreachable", StringComparison.OrdinalIgnoreCase);
                return new RuleEvaluation(
                    unreachable,
                    $"runtime:{runtime.RuntimeCode}",
                    new JsonObject
                    {
                        ["ruleKind"] = kind,
                        ["runtimeCode"] = runtime.RuntimeCode,
                        ["healthState"] = runtime.LastHealthState,
                        ["lastTestedAtUtc"] = runtime.LastTestedAtUtc?.ToString("O"),
                    }.ToJsonString());

            case "failure_rate":
                return await EvaluateFailureRateAsync(scopes, rule, runtimeCode, windowStart, cancellationToken).ConfigureAwait(false);

            case "queue_wait":
                return await EvaluateQueueWaitAsync(scopes, rule, runtimeCode, windowStart, cancellationToken).ConfigureAwait(false);

            case "worker_offline":
                return await EvaluateWorkerOfflineAsync(scopes, rule, runtimeCode, runtime, windowStart, cancellationToken).ConfigureAwait(false);

            case "quota_exhaustion":
                return await EvaluateQuotaExhaustionAsync(scopes, rule, runtimeCode, now, cancellationToken).ConfigureAwait(false);

            default:
                return null;
        }
    }

    /// <summary>
    /// 评估调用失败率规则（排除沙盒干跑）
    /// </summary>
    /// <param name="scopes">作用域工厂</param>
    /// <param name="rule">告警规则</param>
    /// <param name="runtimeCode">目标运行时编码</param>
    /// <param name="windowStart">窗口起始时间</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>评估结论</returns>
    private static async Task<RuleEvaluation> EvaluateFailureRateAsync(
        IServiceScopeFactory scopes,
        MgAlertRule rule,
        string runtimeCode,
        DateTimeOffset windowStart,
        CancellationToken cancellationToken)
    {
        return await StoreScope.ReadAsync(scopes, async (services, token) =>
        {
            var uow = services.GetRequiredService<SqlSugarUnitOfWork>();
            List<Guid>? bindingIds = null;
            if (!string.Equals(runtimeCode, "*", StringComparison.Ordinal))
            {
                bindingIds = await uow.ConnectionFor(typeof(MgServiceBinding))
                    .Queryable<MgServiceBinding>()
                    .Where(b => !b.IsDeleted && b.OwnerTenantId == rule.OwnerTenantId && b.RuntimeCode == runtimeCode)
                    .Select(b => b.Id)
                    .ToListAsync(token)
                    .ConfigureAwait(false);
            }

            var callQuery = uow.ConnectionFor(typeof(MgApiCallLog))
                .Queryable<MgApiCallLog>()
                .Where(c => c.OwnerTenantId == rule.OwnerTenantId && c.OccurredAtUtc >= windowStart);
            if (bindingIds is not null)
            {
                if (bindingIds.Count == 0)
                {
                    return new RuleEvaluation(false, $"failure_rate:{runtimeCode}", new JsonObject { ["ruleKind"] = "failure_rate", ["runtimeCode"] = runtimeCode, ["totalCalls"] = 0, ["failureRate"] = 0.0 }.ToJsonString());
                }

                callQuery = callQuery.Where(c => c.ServiceBindingId != null && bindingIds.Contains(c.ServiceBindingId.Value));
            }

            var statuses = await callQuery.Select(c => c.BusinessStatus).ToListAsync(token).ConfigureAwait(false);
            var summary = MaguireCallMetrics.Summarize(statuses);
            var failureRate = summary.Total == 0 ? 0.0 : Math.Round((summary.Total - summary.Succeeded) * 100.0 / summary.Total, 2);
            var firing = summary.Total > 0 && failureRate >= rule.Threshold;
            var payload = new JsonObject
            {
                ["ruleKind"] = "failure_rate",
                ["runtimeCode"] = runtimeCode,
                ["windowMinutes"] = rule.WindowMinutes,
                ["totalCalls"] = summary.Total,
                ["succeededCalls"] = summary.Succeeded,
                ["failedCalls"] = summary.Failed + summary.Rejected,
                ["failureRate"] = failureRate,
                ["threshold"] = rule.Threshold,
            }.ToJsonString();
            return new RuleEvaluation(firing, $"failure_rate:{runtimeCode}", payload);
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 评估队列等待时长规则
    /// </summary>
    /// <param name="scopes">作用域工厂</param>
    /// <param name="rule">告警规则</param>
    /// <param name="runtimeCode">目标运行时编码</param>
    /// <param name="windowStart">窗口起始时间</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>评估结论</returns>
    private static async Task<RuleEvaluation?> EvaluateQueueWaitAsync(
        IServiceScopeFactory scopes,
        MgAlertRule rule,
        string runtimeCode,
        DateTimeOffset windowStart,
        CancellationToken cancellationToken)
    {
        return await StoreScope.ReadAsync(scopes, async (services, token) =>
        {
            var uow = services.GetRequiredService<SqlSugarUnitOfWork>();
            var buckets = await uow.ConnectionFor(typeof(MgMetricBucket))
                .Queryable<MgMetricBucket>()
                .Where(b => b.OwnerTenantId == rule.OwnerTenantId
                    && b.RuntimeCode == runtimeCode
                    && b.MetricName == "queue_wait_ms"
                    && b.BucketUtc >= windowStart)
                .ToListAsync(token)
                .ConfigureAwait(false);
            if (buckets.Count == 0)
            {
                return null;
            }

            var maxWait = buckets.Max(static b => Math.Max(b.LatestValue, b.MaxValue));
            var firing = maxWait >= rule.Threshold;
            var payload = new JsonObject
            {
                ["ruleKind"] = "queue_wait",
                ["runtimeCode"] = runtimeCode,
                ["windowMinutes"] = rule.WindowMinutes,
                ["maxWaitMs"] = maxWait,
                ["threshold"] = rule.Threshold,
            }.ToJsonString();
            return new RuleEvaluation(firing, $"queue_wait:{runtimeCode}", payload);
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 评估离线工作节点规则（优先读取指标桶，缺省探活运行时）
    /// </summary>
    /// <param name="scopes">作用域工厂</param>
    /// <param name="rule">告警规则</param>
    /// <param name="runtimeCode">目标运行时编码</param>
    /// <param name="runtime">运行时连接</param>
    /// <param name="windowStart">窗口起始时间</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>评估结论；无数据且不可达时返回空</returns>
    private static async Task<RuleEvaluation?> EvaluateWorkerOfflineAsync(
        IServiceScopeFactory scopes,
        MgAlertRule rule,
        string runtimeCode,
        MgRuntimeConnection? runtime,
        DateTimeOffset windowStart,
        CancellationToken cancellationToken)
    {
        var bucketResult = await StoreScope.ReadAsync(scopes, async (services, token) =>
        {
            var uow = services.GetRequiredService<SqlSugarUnitOfWork>();
            var latestBucket = await uow.ConnectionFor(typeof(MgMetricBucket))
                .Queryable<MgMetricBucket>()
                .Where(b => b.OwnerTenantId == rule.OwnerTenantId
                    && b.RuntimeCode == runtimeCode
                    && b.MetricName == "workers_offline"
                    && b.BucketUtc >= windowStart)
                .OrderByDescending(b => b.BucketUtc)
                .FirstAsync(token)
                .ConfigureAwait(false);
            if (latestBucket is null)
            {
                return null;
            }

            var firing = latestBucket.LatestValue >= rule.Threshold;
            return new RuleEvaluation(
                firing,
                $"worker_offline:{runtimeCode}",
                new JsonObject
                {
                    ["ruleKind"] = "worker_offline",
                    ["runtimeCode"] = runtimeCode,
                    ["offlineWorkers"] = latestBucket.LatestValue,
                    ["threshold"] = rule.Threshold,
                    ["source"] = "metric_bucket",
                }.ToJsonString());
        }, cancellationToken).ConfigureAwait(false);

        if (bucketResult is not null)
        {
            return bucketResult;
        }

        if (runtime is null || !runtime.IsEnabled)
        {
            return null;
        }

        await using var scope = scopes.CreateAsyncScope();
        var gateway = scope.ServiceProvider.GetRequiredService<MaguireRuntimeGateway>();
        var response = await gateway.GetAsync(runtime, "/v1/workers", cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccess || response.Payload is not { } payload)
        {
            return null;
        }

        var offlineCount = CountOfflineWorkers(payload);
        return new RuleEvaluation(
            offlineCount >= rule.Threshold,
            $"worker_offline:{runtimeCode}",
            new JsonObject
            {
                ["ruleKind"] = "worker_offline",
                ["runtimeCode"] = runtimeCode,
                ["offlineWorkers"] = offlineCount,
                ["threshold"] = rule.Threshold,
                ["source"] = "runtime_probe",
            }.ToJsonString());
    }

    /// <summary>
    /// 评估配额耗尽率规则
    /// </summary>
    /// <param name="scopes">作用域工厂</param>
    /// <param name="rule">告警规则</param>
    /// <param name="runtimeCode">目标运行时编码</param>
    /// <param name="now">当前 UTC 时间</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>评估结论</returns>
    private static async Task<RuleEvaluation> EvaluateQuotaExhaustionAsync(
        IServiceScopeFactory scopes,
        MgAlertRule rule,
        string runtimeCode,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        return await StoreScope.ReadAsync(scopes, async (services, token) =>
        {
            var uow = services.GetRequiredService<SqlSugarUnitOfWork>();
            List<Guid>? bindingIds = null;
            if (!string.Equals(runtimeCode, "*", StringComparison.Ordinal))
            {
                bindingIds = await uow.ConnectionFor(typeof(MgServiceBinding))
                    .Queryable<MgServiceBinding>()
                    .Where(b => !b.IsDeleted && b.OwnerTenantId == rule.OwnerTenantId && b.RuntimeCode == runtimeCode)
                    .Select(b => b.Id)
                    .ToListAsync(token)
                    .ConfigureAwait(false);
            }

            var grantQuery = uow.ConnectionFor(typeof(MgApiGrant))
                .Queryable<MgApiGrant>()
                .Where(g => !g.IsDeleted && g.IsEnabled && g.OwnerTenantId == rule.OwnerTenantId);
            if (bindingIds is not null)
            {
                if (bindingIds.Count == 0)
                {
                    return new RuleEvaluation(false, $"quota_exhaustion:{runtimeCode}", new JsonObject { ["ruleKind"] = "quota_exhaustion", ["runtimeCode"] = runtimeCode, ["maxUtilizationPercent"] = 0.0 }.ToJsonString());
                }

                grantQuery = grantQuery.Where(g => bindingIds.Contains(g.ServiceBindingId));
            }

            var grants = await grantQuery.ToListAsync(token).ConfigureAwait(false);
            if (grants.Count == 0)
            {
                return new RuleEvaluation(false, $"quota_exhaustion:{runtimeCode}", new JsonObject { ["ruleKind"] = "quota_exhaustion", ["runtimeCode"] = runtimeCode, ["maxUtilizationPercent"] = 0.0 }.ToJsonString());
            }

            var grantIds = grants.Select(static g => g.Id).ToList();
            var usages = await uow.ConnectionFor(typeof(MgQuotaUsage))
                .Queryable<MgQuotaUsage>()
                .Where(u => grantIds.Contains(u.GrantId))
                .ToListAsync(token)
                .ConfigureAwait(false);

            var maxPct = 0.0;
            Guid? worstGrantId = null;
            foreach (var grant in grants)
            {
                var tz = ResolveTimeZone(grant.QuotaTimeZone);
                var local = TimeZoneInfo.ConvertTime(now, tz);
                var dayKey = local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                var monthKey = local.ToString("yyyy-MM", CultureInfo.InvariantCulture);
                var dayUsed = usages.FirstOrDefault(u => u.GrantId == grant.Id && u.PeriodKind == "daily" && u.PeriodKey == dayKey)?.UsedCount ?? 0;
                var monthUsed = usages.FirstOrDefault(u => u.GrantId == grant.Id && u.PeriodKind == "monthly" && u.PeriodKey == monthKey)?.UsedCount ?? 0;
                var dayPct = grant.DailyQuota > 0 ? dayUsed * 100.0 / grant.DailyQuota : 0.0;
                var monthPct = grant.MonthlyQuota > 0 ? monthUsed * 100.0 / grant.MonthlyQuota : 0.0;
                var grantPct = Math.Round(Math.Max(dayPct, monthPct), 2);
                if (grantPct >= maxPct)
                {
                    maxPct = grantPct;
                    worstGrantId = grant.Id;
                }
            }

            var firing = maxPct >= rule.Threshold;
            var payload = new JsonObject
            {
                ["ruleKind"] = "quota_exhaustion",
                ["runtimeCode"] = runtimeCode,
                ["maxUtilizationPercent"] = maxPct,
                ["threshold"] = rule.Threshold,
                ["grantId"] = worstGrantId?.ToString(),
            }.ToJsonString();
            return new RuleEvaluation(firing, $"quota_exhaustion:{runtimeCode}", payload);
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 按评估结果创建、去重更新或自动恢复告警事件
    /// </summary>
    /// <param name="scopes">作用域工厂</param>
    /// <param name="rule">告警规则</param>
    /// <param name="runtimeCode">目标运行时编码</param>
    /// <param name="evaluation">当前评估结论</param>
    /// <param name="now">当前 UTC 时间</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>状态变更统计</returns>
    private static async Task<(int Opened, int Updated, int Resolved)> ApplyIncidentStateAsync(
        IServiceScopeFactory scopes,
        MgAlertRule rule,
        string runtimeCode,
        RuleEvaluation evaluation,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var opened = 0;
        var updated = 0;
        var resolvedCount = 0;
        var result = await StoreScope.WriteAsync(scopes, async (services, token) =>
        {
            var uow = services.GetRequiredService<SqlSugarUnitOfWork>();
            var ids = services.GetRequiredService<IIdGenerator<Guid>>();
            var client = uow.ConnectionFor(typeof(MgAlertIncident));

            var active = await client.Queryable<MgAlertIncident>()
                .Where(i => !i.IsDeleted
                    && i.RuleId == rule.Id
                    && i.RuntimeCode == runtimeCode
                    && (i.Status == "open" || i.Status == "acked"))
                .OrderByDescending(i => i.LastOccurredAtUtc)
                .ToListAsync(token)
                .ConfigureAwait(false);

            if (evaluation.Firing)
            {
                if (active.Count > 0)
                {
                    // 同一 (RuleId, RuntimeCode) 已有 open/acked 事件时仅累加次数与更新时间，不重复建单
                    var existing = active[0];
                    existing.OccurrenceCount++;
                    existing.LastOccurredAtUtc = now;
                    existing.PayloadJson = evaluation.PayloadJson;
                    existing.ModifiedAt = now;
                    existing.ConcurrencyStamp = Guid.NewGuid().ToString("N");
                    await client.Updateable(existing).ExecuteCommandAsync(token).ConfigureAwait(false);
                    updated = 1;
                    return Result.Success();
                }

                var incident = new MgAlertIncident
                {
                    Id = ids.NewId(),
                    ConcurrencyStamp = Guid.NewGuid().ToString("N"),
                    OwnerTenantId = rule.OwnerTenantId,
                    RuntimeCode = runtimeCode,
                    RuleId = rule.Id,
                    TargetKey = evaluation.TargetKey,
                    Status = "open",
                    Severity = rule.Severity,
                    OccurrenceCount = 1,
                    PayloadJson = evaluation.PayloadJson,
                    FirstOccurredAtUtc = now,
                    LastOccurredAtUtc = now,
                    CreatedAt = now,
                };
                await client.Insertable(incident).ExecuteCommandAsync(token).ConfigureAwait(false);
                opened = 1;
                return Result.Success();
            }

            // 条件解除时自动恢复仍处于 open 状态的事件
            foreach (var item in active.Where(static i => string.Equals(i.Status, "open", StringComparison.Ordinal)))
            {
                item.Status = "resolved";
                item.ResolvedAtUtc = now;
                item.ModifiedAt = now;
                item.ConcurrencyStamp = Guid.NewGuid().ToString("N");
                await client.Updateable(item).ExecuteCommandAsync(token).ConfigureAwait(false);
                resolvedCount++;
            }

            return Result.Success();
        }, cancellationToken).ConfigureAwait(false);

        return result.IsSuccess ? (opened, updated, resolvedCount) : (0, 0, 0);
    }

    /// <summary>
    /// 统计工作节点列表中处于离线或异常状态的节点数
    /// </summary>
    /// <param name="payload">运行时返回的节点列表 JSON</param>
    /// <returns>离线节点数量</returns>
    private static int CountOfflineWorkers(JsonElement payload)
    {
        JsonElement? array = payload.ValueKind == JsonValueKind.Array ? payload : null;
        if (array is null && payload.ValueKind == JsonValueKind.Object)
        {
            foreach (var propName in new[] { "items", "workers" })
            {
                foreach (var prop in payload.EnumerateObject())
                {
                    if (string.Equals(prop.Name, propName, StringComparison.OrdinalIgnoreCase) && prop.Value.ValueKind == JsonValueKind.Array)
                    {
                        array = prop.Value;
                        break;
                    }
                }

                if (array is not null)
                {
                    break;
                }
            }
        }

        if (array is not { } items)
        {
            return 0;
        }

        var offline = 0;
        foreach (var item in items.EnumerateArray())
        {
            var state = MaguireJsonHelpers.ReadString(item, "status", "state", "healthState");
            if (string.Equals(state, "offline", StringComparison.OrdinalIgnoreCase)
                || string.Equals(state, "unhealthy", StringComparison.OrdinalIgnoreCase)
                || string.Equals(state, "stale", StringComparison.OrdinalIgnoreCase)
                || string.Equals(state, "dead", StringComparison.OrdinalIgnoreCase))
            {
                offline++;
            }
        }

        return offline;
    }

    /// <summary>
    /// 解析配额结算时区（未配置或无效时回落 UTC）
    /// </summary>
    /// <param name="timeZoneId">时区标识</param>
    /// <returns>时区对象</returns>
    private static TimeZoneInfo ResolveTimeZone(string? timeZoneId)
    {
        if (string.IsNullOrWhiteSpace(timeZoneId))
        {
            return TimeZoneInfo.Utc;
        }

        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(timeZoneId.Trim());
        }
        catch (TimeZoneNotFoundException)
        {
            return TimeZoneInfo.Utc;
        }
        catch (InvalidTimeZoneException)
        {
            return TimeZoneInfo.Utc;
        }
    }

    /// <summary>
    /// 单次规则评估结论
    /// </summary>
    /// <param name="Firing">是否满足触发条件</param>
    /// <param name="TargetKey">对象归并键</param>
    /// <param name="PayloadJson">上下文快照 JSON</param>
    private sealed record RuleEvaluation(bool Firing, string TargetKey, string PayloadJson);

    /// <summary>
    /// 记录评估周期完成日志
    /// </summary>
    /// <param name="logger">日志记录器</param>
    /// <param name="rulesCount">评估规则总数</param>
    /// <param name="opened">新建事件数</param>
    /// <param name="updated">去重更新数</param>
    /// <param name="resolved">自动恢复数</param>
    [LoggerMessage(Level = LogLevel.Debug, Message = "Maguire alert evaluator processed {RulesCount} rules: opened={Opened}, updated={Updated}, resolved={Resolved}.")]
    private static partial void LogEvaluationCompleted(ILogger logger, int rulesCount, int opened, int updated, int resolved);

    /// <summary>
    /// 记录单规则评估异常日志
    /// </summary>
    /// <param name="logger">日志记录器</param>
    /// <param name="exception">异常实例</param>
    /// <param name="ruleId">规则主键</param>
    /// <param name="ruleKind">规则类型</param>
    /// <param name="runtimeCode">运行时编码</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Maguire alert rule '{RuleId}' ({RuleKind}) failed for runtime '{RuntimeCode}'.")]
    private static partial void LogRuleEvaluationFailed(ILogger logger, Exception exception, Guid ruleId, string ruleKind, string runtimeCode);
}
