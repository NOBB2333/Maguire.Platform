// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XiHan.BasicApp.Contracts;
using XiHan.BasicApp.Contracts.MultiTenancy;
using XiHan.BasicApp.Contracts.Notification;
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
/// 按周期评估已启用的 <see cref="MgAlertRule"/>（<c>failure_rate</c>、<c>queue_wait</c>、<c>worker_offline</c>、<c>quota_exhaustion</c>、<c>runtime_unreachable</c>、<c>periodic_status_report</c>），按 <c>(RuleId, RuntimeCode)</c> 去重并自动恢复已解除的 <c>open</c> 事件，同时支持邮件与 Webhook 多渠道通知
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

    /// <summary>
    /// 告警邮件渠道前缀
    /// </summary>
    public const string EmailChannelPrefix = "email:";

    /// <summary>
    /// 告警 Webhook 渠道前缀
    /// </summary>
    public const string WebhookChannelPrefix = "webhook:";

    /// <summary>
    /// 定时运行状态汇报规则类型
    /// </summary>
    public const string PeriodicStatusReportRuleKind = "periodic_status_report";

    /// <summary>
    /// 通知模块预置的系统通知邮件模板编码
    /// </summary>
    private const string NotificationEmailTemplateCode = "notification-email";

    /// <summary>
    /// 告警邮件发送记录业务类型
    /// </summary>
    private const string AlertEmailBusinessType = "maguire.alert";

    /// <summary>
    /// 定时状态汇报邮件发送记录业务类型
    /// </summary>
    private const string StatusReportEmailBusinessType = "maguire.status_report";

    /// <summary>
    /// Webhook 推送超时时间
    /// </summary>
    private static readonly TimeSpan _webhookTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// 宿主未注册 <see cref="IHttpClientFactory"/> 时使用的兜底 HTTP 客户端
    /// </summary>
    private static readonly HttpClient _fallbackWebhookClient = new() { Timeout = _webhookTimeout };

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
                || string.Equals(rule.RuleKind, "failure_rate", StringComparison.OrdinalIgnoreCase)
                || string.Equals(rule.RuleKind, PeriodicStatusReportRuleKind, StringComparison.OrdinalIgnoreCase))
            {
                // 配额耗尽、调用失败率与定时状态汇报规则在未登记运行时时仍可按规则范围评估
                targets.Add((rule.RuntimeCode, null));
            }

            foreach (var (runtimeCode, runtime) in targets)
            {
                try
                {
                    if (string.Equals(rule.RuleKind.Trim(), PeriodicStatusReportRuleKind, StringComparison.OrdinalIgnoreCase))
                    {
                        var reportTransition = await ProcessPeriodicStatusReportAsync(scopes, rule, runtimeCode, runtime, now, logger, cancellationToken).ConfigureAwait(false);
                        opened += reportTransition.Opened;
                        updated += reportTransition.Updated;
                        continue;
                    }

                    var evaluation = await EvaluateRuleForTargetAsync(scopes, rule, runtimeCode, runtime, now, cancellationToken).ConfigureAwait(false);
                    if (evaluation is null)
                    {
                        continue;
                    }

                    var transition = await ApplyIncidentStateAsync(scopes, rule, runtimeCode, evaluation, now, cancellationToken).ConfigureAwait(false);
                    opened += transition.Opened;
                    updated += transition.Updated;
                    resolved += transition.Resolved;

                    // 仅在新建事件时触发通知；窗口去重合并的重复告警只递增次数，避免告警风暴
                    if (transition.Opened > 0 && transition.OpenedIncidentId is { } incidentId)
                    {
                        var variables = BuildAlertVariables(rule, runtimeCode, incidentId, evaluation.TargetKey, evaluation.PayloadJson, now);
                        var defaultSubject = $"[{rule.Severity.ToUpperInvariant()}] {rule.Name} ({runtimeCode})";
                        var defaultBody = $"告警规则：{rule.Name}\n运行时：{runtimeCode}\n级别：{rule.Severity}\n类型：{rule.RuleKind}\n窗口：{Math.Max(1, rule.WindowMinutes)} 分钟（防风暴归并已开启）\n事件 ID：{incidentId}\n详情：{evaluation.PayloadJson}";
                        var fallbackWebhookPayload = new JsonObject
                        {
                            ["event"] = "maguire.alert_opened",
                            ["runtimeCode"] = runtimeCode,
                            ["ruleName"] = rule.Name,
                            ["ruleKind"] = rule.RuleKind,
                            ["severity"] = rule.Severity,
                            ["incidentId"] = incidentId.ToString(),
                            ["targetKey"] = evaluation.TargetKey,
                            ["summaryText"] = variables["summaryText"],
                            ["details"] = ParseObjectOrEmpty(evaluation.PayloadJson),
                            ["generatedAtUtc"] = variables["generatedAtUtc"],
                        };

                        var dispatchOutcome = await DispatchRuleNotificationsAsync(
                            scopes,
                            rule,
                            incidentId,
                            defaultSubject,
                            defaultBody,
                            AlertEmailBusinessType,
                            fallbackWebhookPayload,
                            variables,
                            now,
                            logger,
                            cancellationToken).ConfigureAwait(false);

                        if (dispatchOutcome.HasAnyDispatch)
                        {
                            await RecordDispatchResultsAsync(
                                scopes,
                                incidentId,
                                dispatchOutcome.EmailStatus,
                                dispatchOutcome.EmailQueuedCount,
                                dispatchOutcome.WebhookStatus,
                                dispatchOutcome.DispatchedChannels,
                                now,
                                cancellationToken).ConfigureAwait(false);
                        }
                    }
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
    /// <returns>状态变更统计及新建事件主键</returns>
    private static async Task<(int Opened, int Updated, int Resolved, Guid? OpenedIncidentId)> ApplyIncidentStateAsync(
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
        Guid? openedIncidentId = null;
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
                    // 同一 (RuleId, RuntimeCode) 已有 open/acked 事件时仅累加次数与更新时间，不重复建单或重发邮件
                    var existing = active[0];
                    existing.OccurrenceCount++;
                    existing.LastOccurredAtUtc = now;
                    existing.PayloadJson = EnrichIncidentPayload(evaluation.PayloadJson, rule, antiStormMerged: true, existing.PayloadJson);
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
                    PayloadJson = EnrichIncidentPayload(evaluation.PayloadJson, rule, antiStormMerged: false, previousPayloadJson: null),
                    FirstOccurredAtUtc = now,
                    LastOccurredAtUtc = now,
                    CreatedAt = now,
                };
                await client.Insertable(incident).ExecuteCommandAsync(token).ConfigureAwait(false);
                opened = 1;
                openedIncidentId = incident.Id;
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

        return result.IsSuccess ? (opened, updated, resolvedCount, openedIncidentId) : (0, 0, 0, null);
    }

    /// <summary>
    /// 处理定时运行状态汇报规则，到期时采集运行摘要并按多渠道派发
    /// </summary>
    /// <param name="scopes">作用域工厂</param>
    /// <param name="rule">定时汇报规则</param>
    /// <param name="runtimeCode">目标运行时编码</param>
    /// <param name="runtime">目标运行时实体（可为空）</param>
    /// <param name="now">当前 UTC 时间</param>
    /// <param name="logger">日志记录器</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>状态记录新建与更新计数</returns>
    private static async Task<(int Opened, int Updated)> ProcessPeriodicStatusReportAsync(
        IServiceScopeFactory scopes,
        MgAlertRule rule,
        string runtimeCode,
        MgRuntimeConnection? runtime,
        DateTimeOffset now,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        var intervalMinutes = Math.Max(1, rule.WindowMinutes);
        var lastReport = await StoreScope.ReadAsync(scopes, async (services, token) =>
        {
            var uow = services.GetRequiredService<SqlSugarUnitOfWork>();
            return await uow.ConnectionFor(typeof(MgAlertIncident))
                .Queryable<MgAlertIncident>()
                .Where(i => !i.IsDeleted && i.RuleId == rule.Id && i.RuntimeCode == runtimeCode)
                .OrderByDescending(i => i.LastOccurredAtUtc)
                .FirstAsync(token)
                .ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);

        if (lastReport is not null && (now - lastReport.LastOccurredAtUtc).TotalMinutes < intervalMinutes)
        {
            return (0, 0);
        }

        var windowStart = now.AddMinutes(-intervalMinutes);
        var digest = await BuildStatusDigestAsync(scopes, rule, runtimeCode, runtime, intervalMinutes, windowStart, now, cancellationToken).ConfigureAwait(false);
        var summaryText = digest["summaryText"]!.GetValue<string>();
        var generatedAtUtc = digest["generatedAtUtc"]!.GetValue<string>();

        var payload = new JsonObject
        {
            ["ruleKind"] = PeriodicStatusReportRuleKind,
            ["runtimeCode"] = runtimeCode,
            ["healthState"] = digest["healthState"]?.DeepClone(),
            ["intervalMinutes"] = intervalMinutes,
            ["windowMinutes"] = intervalMinutes,
            ["windowCallsTotal"] = digest["windowCallsTotal"]?.DeepClone(),
            ["windowCallsFailed"] = digest["windowCallsFailed"]?.DeepClone(),
            ["failureRatePercent"] = digest["failureRatePercent"]?.DeepClone(),
            ["activeWorkers"] = digest["activeWorkers"]?.DeepClone(),
            ["queueWaitMs"] = digest["queueWaitMs"]?.DeepClone(),
            ["activeRuns"] = digest["activeRuns"]?.DeepClone(),
            ["succeededTasks"] = digest["succeededTasks"]?.DeepClone(),
            ["deadTasks"] = digest["deadTasks"]?.DeepClone(),
            ["generatedAtUtc"] = generatedAtUtc,
            ["summaryText"] = summaryText,
            ["antiStormMerged"] = false,
            ["digest"] = digest.DeepClone(),
        };
        if (!string.IsNullOrWhiteSpace(rule.NotificationChannel))
        {
            payload["notificationChannel"] = rule.NotificationChannel.Trim();
        }

        var payloadJson = payload.ToJsonString();
        Guid reportId = Guid.Empty;
        var isNew = lastReport is null;

        var persistResult = await StoreScope.WriteAsync(scopes, async (services, token) =>
        {
            var uow = services.GetRequiredService<SqlSugarUnitOfWork>();
            var client = uow.ConnectionFor(typeof(MgAlertIncident));

            if (lastReport is null)
            {
                var ids = services.GetRequiredService<IIdGenerator<Guid>>();
                var record = new MgAlertIncident
                {
                    Id = ids.NewId(),
                    ConcurrencyStamp = Guid.NewGuid().ToString("N"),
                    OwnerTenantId = rule.OwnerTenantId,
                    RuntimeCode = runtimeCode,
                    RuleId = rule.Id,
                    TargetKey = $"status_report:{runtimeCode}",
                    Status = "resolved",
                    Severity = rule.Severity,
                    OccurrenceCount = 1,
                    PayloadJson = payloadJson,
                    FirstOccurredAtUtc = now,
                    LastOccurredAtUtc = now,
                    ResolvedAtUtc = now,
                    CreatedAt = now,
                };
                await client.Insertable(record).ExecuteCommandAsync(token).ConfigureAwait(false);
                reportId = record.Id;
                return Result.Success();
            }

            lastReport.Status = "resolved";
            lastReport.Severity = rule.Severity;
            lastReport.OccurrenceCount++;
            lastReport.PayloadJson = payloadJson;
            lastReport.LastOccurredAtUtc = now;
            lastReport.ResolvedAtUtc = now;
            lastReport.ModifiedAt = now;
            lastReport.ConcurrencyStamp = Guid.NewGuid().ToString("N");
            await client.Updateable(lastReport).ExecuteCommandAsync(token).ConfigureAwait(false);
            reportId = lastReport.Id;
            return Result.Success();
        }, cancellationToken).ConfigureAwait(false);

        if (persistResult.IsFailure || reportId == Guid.Empty)
        {
            return (0, 0);
        }

        var variables = BuildStatusReportVariables(rule, runtimeCode, reportId, digest, now);
        var healthState = digest["healthState"]!.GetValue<string>();
        var activeWorkers = digest["activeWorkers"]!.GetValue<long>();
        var activeRuns = digest["activeRuns"]!.GetValue<long>();
        var queueWaitMs = digest["queueWaitMs"]!.GetValue<double>();
        var windowCallsTotal = digest["windowCallsTotal"]!.GetValue<int>();
        var windowCallsFailed = digest["windowCallsFailed"]!.GetValue<int>();
        var failureRatePercent = digest["failureRatePercent"]!.GetValue<double>();
        var succeededTasks = digest["succeededTasks"]!.GetValue<long>();
        var deadTasks = digest["deadTasks"]!.GetValue<long>();

        var defaultSubject = $"[运行状态汇报] {rule.Name} ({runtimeCode})";
        var defaultBody = $"{summaryText}\n规则：{rule.Name}\n运行域：{runtimeCode}\n汇报周期：每 {intervalMinutes} 分钟\n健康状态：{healthState}\n在线节点：{activeWorkers}\n活跃运行：{activeRuns}\n队列等待：{queueWaitMs} ms\n近窗口调用：{windowCallsTotal} 次（失败 {windowCallsFailed} 次，失败率 {failureRatePercent.ToString("F1", CultureInfo.InvariantCulture)}%）\n任务统计：成功 {succeededTasks}，死信 {deadTasks}\n生成时间：{generatedAtUtc}";
        var fallbackWebhookPayload = new JsonObject
        {
            ["event"] = "maguire.status_report",
            ["runtimeCode"] = runtimeCode,
            ["ruleName"] = rule.Name,
            ["severity"] = rule.Severity,
            ["summaryText"] = summaryText,
            ["digest"] = digest.DeepClone(),
            ["generatedAtUtc"] = generatedAtUtc,
        };

        var dispatchOutcome = await DispatchRuleNotificationsAsync(
            scopes,
            rule,
            reportId,
            defaultSubject,
            defaultBody,
            StatusReportEmailBusinessType,
            fallbackWebhookPayload,
            variables,
            now,
            logger,
            cancellationToken).ConfigureAwait(false);

        if (dispatchOutcome.HasAnyDispatch)
        {
            await RecordDispatchResultsAsync(
                scopes,
                reportId,
                dispatchOutcome.EmailStatus,
                dispatchOutcome.EmailQueuedCount,
                dispatchOutcome.WebhookStatus,
                dispatchOutcome.DispatchedChannels,
                now,
                cancellationToken).ConfigureAwait(false);
        }

        return isNew ? (1, 0) : (0, 1);
    }

    /// <summary>
    /// 从平台持久化数据采集运行域状态摘要
    /// </summary>
    /// <param name="scopes">作用域工厂</param>
    /// <param name="rule">规则实体</param>
    /// <param name="runtimeCode">目标运行时编码</param>
    /// <param name="runtime">运行时连接实体（可为空）</param>
    /// <param name="intervalMinutes">汇报周期（分钟）</param>
    /// <param name="windowStart">统计窗口起始时间</param>
    /// <param name="now">当前 UTC 时间</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>状态摘要 JSON 对象</returns>
    private static async Task<JsonObject> BuildStatusDigestAsync(
        IServiceScopeFactory scopes,
        MgAlertRule rule,
        string runtimeCode,
        MgRuntimeConnection? runtime,
        int intervalMinutes,
        DateTimeOffset windowStart,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        return await StoreScope.ReadAsync(scopes, async (services, token) =>
        {
            var uow = services.GetRequiredService<SqlSugarUnitOfWork>();
            var healthState = runtime is null || string.IsNullOrWhiteSpace(runtime.LastHealthState)
                ? "unknown"
                : runtime.LastHealthState.Trim();

            var totalCalls = 0;
            var failedCalls = 0;
            var callQueryEnabled = true;
            List<Guid>? bindingIds = null;
            if (!string.Equals(runtimeCode, "*", StringComparison.Ordinal))
            {
                bindingIds = await uow.ConnectionFor(typeof(MgServiceBinding))
                    .Queryable<MgServiceBinding>()
                    .Where(b => !b.IsDeleted && b.OwnerTenantId == rule.OwnerTenantId && b.RuntimeCode == runtimeCode)
                    .Select(b => b.Id)
                    .ToListAsync(token)
                    .ConfigureAwait(false);
                if (bindingIds.Count == 0)
                {
                    callQueryEnabled = false;
                }
            }

            if (callQueryEnabled)
            {
                var callQuery = uow.ConnectionFor(typeof(MgApiCallLog))
                    .Queryable<MgApiCallLog>()
                    .Where(c => c.OwnerTenantId == rule.OwnerTenantId && c.OccurredAtUtc >= windowStart);
                if (bindingIds is not null)
                {
                    callQuery = callQuery.Where(c => c.ServiceBindingId != null && bindingIds.Contains(c.ServiceBindingId.Value));
                }

                var statuses = await callQuery.Select(c => c.BusinessStatus).ToListAsync(token).ConfigureAwait(false);
                var summary = MaguireCallMetrics.Summarize(statuses);
                totalCalls = summary.Total;
                failedCalls = summary.Failed + summary.Rejected;
            }

            var failureRatePercent = totalCalls == 0 ? 0.0 : Math.Round(failedCalls * 100.0 / totalCalls, 2);

            var bucketQuery = uow.ConnectionFor(typeof(MgMetricBucket))
                .Queryable<MgMetricBucket>()
                .Where(b => b.OwnerTenantId == rule.OwnerTenantId && b.BucketUtc >= windowStart);
            if (!string.Equals(runtimeCode, "*", StringComparison.Ordinal))
            {
                bucketQuery = bucketQuery.Where(b => b.RuntimeCode == runtimeCode);
            }

            var buckets = await bucketQuery
                .OrderByDescending(b => b.BucketUtc)
                .ToListAsync(token)
                .ConfigureAwait(false);

            var latestMetrics = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var bucket in buckets)
            {
                latestMetrics.TryAdd(bucket.MetricName, bucket.LatestValue);
            }

            var activeWorkers = ReadRoundedMetric(latestMetrics, "active_workers", "workers_active", "workers_online");
            var queueWaitMs = latestMetrics.TryGetValue("queue_wait_ms", out var waitValue) ? Math.Round(waitValue, 2) : 0.0;
            var activeRuns = ReadRoundedMetric(latestMetrics, "active_runs");
            var succeededTasks = ReadRoundedMetric(latestMetrics, "succeeded_tasks", "tasks_succeeded");
            var deadTasks = ReadRoundedMetric(latestMetrics, "dead_tasks", "tasks_dead");
            var generatedAtUtc = now.ToString("O");
            var summaryText = $"运行域 {runtimeCode} 定时状态汇报（每 {intervalMinutes} 分钟）：状态 {healthState}，在线节点 {activeWorkers}，近窗口调用 {totalCalls} 次（失败率 {failureRatePercent.ToString("F1", CultureInfo.InvariantCulture)}%），死信 {deadTasks}。";

            return new JsonObject
            {
                ["ruleKind"] = PeriodicStatusReportRuleKind,
                ["runtimeCode"] = runtimeCode,
                ["healthState"] = healthState,
                ["intervalMinutes"] = intervalMinutes,
                ["windowCallsTotal"] = totalCalls,
                ["windowCallsFailed"] = failedCalls,
                ["failureRatePercent"] = failureRatePercent,
                ["activeWorkers"] = activeWorkers,
                ["queueWaitMs"] = queueWaitMs,
                ["activeRuns"] = activeRuns,
                ["succeededTasks"] = succeededTasks,
                ["deadTasks"] = deadTasks,
                ["generatedAtUtc"] = generatedAtUtc,
                ["summaryText"] = summaryText,
            };
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 按候选指标名顺序读取最新的非负整数指标值
    /// </summary>
    /// <param name="latestMetrics">指标字典</param>
    /// <param name="metricNames">候选指标名</param>
    /// <returns>取整后的非负值，缺省返回 0</returns>
    private static long ReadRoundedMetric(Dictionary<string, double> latestMetrics, params string[] metricNames)
    {
        foreach (var name in metricNames)
        {
            if (latestMetrics.TryGetValue(name, out var value))
            {
                return Math.Max(0, (long)Math.Round(value, MidpointRounding.AwayFromZero));
            }
        }

        return 0;
    }

    /// <summary>
    /// 在事件上下文 JSON 中补充防风暴归并与通知渠道元数据
    /// </summary>
    /// <param name="payloadJson">评估器产生的原始载荷 JSON</param>
    /// <param name="rule">告警规则</param>
    /// <param name="antiStormMerged">是否命中活跃事件去重归并</param>
    /// <param name="previousPayloadJson">上一版事件载荷 JSON（用于保留首次派发状态）</param>
    /// <returns>补充后的 JSON 字符串</returns>
    private static string EnrichIncidentPayload(string payloadJson, MgAlertRule rule, bool antiStormMerged, string? previousPayloadJson)
    {
        var node = ParseObjectOrEmpty(payloadJson);
        node["windowMinutes"] = Math.Max(1, rule.WindowMinutes);
        node["antiStormMerged"] = antiStormMerged;
        if (!string.IsNullOrWhiteSpace(rule.NotificationChannel))
        {
            node["notificationChannel"] = rule.NotificationChannel.Trim();
        }

        if (!string.IsNullOrWhiteSpace(previousPayloadJson))
        {
            var previous = ParseObjectOrEmpty(previousPayloadJson);
            if (previous.TryGetPropertyValue("emailDispatchStatus", out var status) && status is not null)
            {
                node["emailDispatchStatus"] = status.DeepClone();
            }

            if (previous.TryGetPropertyValue("emailQueuedCount", out var count) && count is not null)
            {
                node["emailQueuedCount"] = count.DeepClone();
            }

            if (previous.TryGetPropertyValue("webhookDispatchStatus", out var webhookStatus) && webhookStatus is not null)
            {
                node["webhookDispatchStatus"] = webhookStatus.DeepClone();
            }

            if (previous.TryGetPropertyValue("dispatchedChannels", out var dispatched) && dispatched is not null)
            {
                node["dispatchedChannels"] = dispatched.DeepClone();
            }
        }

        return node.ToJsonString();
    }

    /// <summary>
    /// 使用变量字典替换模板中的占位符
    /// </summary>
    /// <param name="template">包含 {{var}} 占位符的模板</param>
    /// <param name="variables">变量键值字典</param>
    /// <returns>替换后的文本</returns>
    public static string RenderTemplate(string template, IReadOnlyDictionary<string, string> variables)
    {
        ArgumentNullException.ThrowIfNull(variables);
        if (string.IsNullOrEmpty(template))
        {
            return string.Empty;
        }

        return TemplatePlaceholderRegex().Replace(template, match =>
        {
            var key = match.Groups[1].Value;
            return variables.TryGetValue(key, out var value) ? value : match.Value;
        });
    }

    /// <summary>
    /// 渲染通知模板并在 JSON 卡片场景自动转义
    /// </summary>
    /// <param name="template">文本或 JSON 卡片模板</param>
    /// <param name="variables">变量键值字典</param>
    /// <returns>渲染后的文本或合法 JSON 字符串</returns>
    public static string RenderJsonAwareTemplate(string template, IReadOnlyDictionary<string, string> variables)
    {
        ArgumentNullException.ThrowIfNull(variables);
        if (string.IsNullOrEmpty(template))
        {
            return string.Empty;
        }

        var trimmed = template.TrimStart();
        if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
        {
            // 先按 JSON 字符串转义替换，避免变量中的引号或换行破坏卡片 JSON
            var escaped = TemplatePlaceholderRegex().Replace(template, match =>
            {
                var key = match.Groups[1].Value;
                if (!variables.TryGetValue(key, out var value))
                {
                    return match.Value;
                }

                return JsonEncodedText.Encode(value, JavaScriptEncoder.UnsafeRelaxedJsonEscaping).ToString();
            });

            if (TryParseJsonNode(escaped) is not null)
            {
                return escaped;
            }
        }

        return RenderTemplate(template, variables);
    }

    /// <summary>
    /// 构建用于通道测试发送的示例变量字典
    /// </summary>
    /// <param name="now">当前 UTC 时间</param>
    /// <returns>标准模板变量字典</returns>
    public static IReadOnlyDictionary<string, string> BuildSampleVariables(DateTimeOffset now)
    {
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["runtimeCode"] = "prod-cluster",
            ["ruleName"] = "通道连通性测试",
            ["ruleKind"] = "failure_rate",
            ["severity"] = "warning",
            ["incidentId"] = "00000000-0000-0000-0000-000000000001",
            ["targetKey"] = "failure_rate:prod-cluster",
            ["healthState"] = "healthy",
            ["activeWorkers"] = "3",
            ["activeRuns"] = "2",
            ["queueWaitMs"] = "128.5",
            ["windowCallsTotal"] = "120",
            ["windowCallsFailed"] = "6",
            ["failureRatePercent"] = "5.0",
            ["succeededTasks"] = "480",
            ["deadTasks"] = "1",
            ["occurrenceCount"] = "1",
            ["windowMinutes"] = "5",
            ["summaryText"] = "运行域 prod-cluster 通道测试：状态 healthy，在线节点 3，近窗口调用 120 次（失败率 5.0%）。",
            ["generatedAtUtc"] = now.ToString("O"),
        };
    }

    /// <summary>
    /// 解析通道 ID 列表 JSON 字符串
    /// </summary>
    /// <param name="json">JSON 数组字符串</param>
    /// <returns>去重后的通道主键列表</returns>
    internal static IReadOnlyList<Guid> ParseChannelIds(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            var list = JsonSerializer.Deserialize<List<Guid>>(json);
            if (list is null || list.Count == 0)
            {
                return [];
            }

            return list.Where(static id => id != Guid.Empty).Distinct().ToList();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>
    /// 序列化通道 ID 列表为 JSON 数组字符串
    /// </summary>
    /// <param name="channelIds">通道主键列表</param>
    /// <returns>JSON 字符串；为空时返回 null</returns>
    internal static string? SerializeChannelIds(IReadOnlyList<Guid>? channelIds)
    {
        if (channelIds is null)
        {
            return null;
        }

        var normalized = channelIds.Where(static id => id != Guid.Empty).Distinct().ToList();
        return normalized.Count == 0 ? null : JsonSerializer.Serialize(normalized);
    }

    /// <summary>
    /// 解析逗号或分号分隔的邮件收件人列表
    /// </summary>
    /// <param name="rawTargets">原始收件人字符串</param>
    /// <returns>去重后的合法邮箱列表</returns>
    internal static List<string> ParseEmailRecipients(string? rawTargets)
    {
        var recipients = new List<string>();
        if (string.IsNullOrWhiteSpace(rawTargets))
        {
            return recipients;
        }

        foreach (var part in rawTargets.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (part.Contains('@', StringComparison.Ordinal) && !recipients.Contains(part, StringComparer.OrdinalIgnoreCase))
            {
                recipients.Add(part);
            }
        }

        return recipients;
    }

    /// <summary>
    /// 构造 Webhook POST 的 JSON 请求体
    /// </summary>
    /// <param name="template">自定义或通道默认模板</param>
    /// <param name="variables">变量键值字典</param>
    /// <param name="fallbackPayload">标准回退 JSON 载荷</param>
    /// <returns>最终发送的 JSON 文本及渲染预览</returns>
    internal static (string JsonBody, string RenderedPreview) BuildWebhookBody(
        string? template,
        IReadOnlyDictionary<string, string> variables,
        JsonObject fallbackPayload)
    {
        if (!string.IsNullOrWhiteSpace(template))
        {
            var rendered = RenderJsonAwareTemplate(template, variables);
            if (TryParseJsonNode(rendered) is not null)
            {
                // 模板渲染后是合法 JSON 卡片时，直接作为 HTTP POST 请求体发送
                return (rendered, rendered);
            }

            var wrapped = (JsonObject)fallbackPayload.DeepClone();
            wrapped["text"] = rendered;
            return (wrapped.ToJsonString(), rendered);
        }

        var defaultText = variables.TryGetValue("summaryText", out var summary) ? summary : string.Empty;
        var defaultWrapped = (JsonObject)fallbackPayload.DeepClone();
        if (!defaultWrapped.ContainsKey("text"))
        {
            defaultWrapped["text"] = defaultText;
        }

        return (defaultWrapped.ToJsonString(), defaultWrapped.ToJsonString());
    }

    /// <summary>
    /// 向单个邮箱目标列表发送通知邮件
    /// </summary>
    /// <param name="scopes">作用域工厂</param>
    /// <param name="ownerTenantId">属主租户 ID</param>
    /// <param name="businessId">业务事件或通道主键</param>
    /// <param name="targetLabel">日志展示用目标标识</param>
    /// <param name="title">邮件标题</param>
    /// <param name="content">邮件正文</param>
    /// <param name="businessType">通知业务类型</param>
    /// <param name="recipients">收件人列表</param>
    /// <param name="logger">日志记录器</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>派发状态与成功入队封数</returns>
    internal static async Task<(string Status, int QueuedCount)> TryDispatchEmailToRecipientsAsync(
        IServiceScopeFactory scopes,
        string ownerTenantId,
        Guid businessId,
        string targetLabel,
        string title,
        string content,
        string businessType,
        List<string> recipients,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        if (recipients.Count == 0)
        {
            return ("invalid_recipient", 0);
        }

        try
        {
            ITenantScopeRunner? runner;
            await using (var resolveScope = scopes.CreateAsyncScope())
            {
                runner = resolveScope.ServiceProvider.GetService<ITenantScopeRunner>();
            }

            if (runner is null)
            {
                return ("skipped_no_runner", 0);
            }

            var status = "skipped_unconfigured";
            var queuedCount = 0;
            var side = string.IsNullOrWhiteSpace(ownerTenantId) ? TenantIds.Platform : ownerTenantId;

            var outcome = await runner.RunAsync(side, async context =>
            {
                var sender = context.Services.GetService<IMessageSender>();
                if (sender is null)
                {
                    status = "skipped_no_sender";
                    return Result.Success();
                }

                if (!await sender.CanSendAsync(context, MessageKind.Email, NotificationEmailTemplateCode).ConfigureAwait(false))
                {
                    status = "skipped_unconfigured";
                    return Result.Success();
                }

                foreach (var recipient in recipients)
                {
                    var queued = await sender.EnqueueAsync(context, new OutgoingMessage(
                        MessageKind.Email,
                        recipient,
                        NotificationEmailTemplateCode,
                        [
                            new("title", title),
                            new("content", content),
                            new("link", "/maguire/alerts"),
                        ],
                        ReceiverId: null,
                        BusinessType: businessType,
                        BusinessId: businessId.ToString())).ConfigureAwait(false);
                    if (queued.IsSuccess)
                    {
                        queuedCount++;
                    }
                    else
                    {
                        LogEmailDispatchRejected(logger, businessId, recipient, queued.Error!.Code);
                    }
                }

                status = queuedCount == recipients.Count
                    ? "queued"
                    : queuedCount > 0
                        ? "partial"
                        : "failed";
                return Result.Success();
            }, cancellationToken).ConfigureAwait(false);

            if (outcome.IsFailure)
            {
                LogEmailDispatchRejected(logger, businessId, targetLabel, outcome.Error!.Code);
                return ("failed", queuedCount);
            }

            return (status, queuedCount);
        }
#pragma warning disable CA1031 // 邮件通知不可用时只记日志，绝不阻断告警评估
        catch (Exception exception) when (exception is not OperationCanceledException)
#pragma warning restore CA1031
        {
            LogEmailDispatchFailed(logger, exception, businessId, targetLabel);
            return ("failed", 0);
        }
    }

    /// <summary>
    /// 向单个 Webhook 地址发送 JSON POST 请求
    /// </summary>
    /// <param name="scopes">作用域工厂</param>
    /// <param name="label">规则或通道名称</param>
    /// <param name="businessId">业务事件或通道主键</param>
    /// <param name="rawUrl">目标 URL</param>
    /// <param name="jsonBody">请求 JSON 正文</param>
    /// <param name="logger">日志记录器</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>是否成功、状态码文本与可选详情</returns>
    internal static async Task<(bool Succeeded, string Status, string? Detail)> SendWebhookJsonAsync(
        IServiceScopeFactory scopes,
        string label,
        Guid businessId,
        string? rawUrl,
        string jsonBody,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(rawUrl)
            || !MaguireRuntimeGateway.ValidateBaseUrl(rawUrl).IsSuccess
            || !Uri.TryCreate(rawUrl, UriKind.Absolute, out var uri))
        {
            LogWebhookDispatchFailed(logger, null, businessId, label, "invalid_url");
            return (false, "invalid_url", "Webhook URL 未通过安全校验");
        }

        IHttpClientFactory? factory;
        await using (var resolveScope = scopes.CreateAsyncScope())
        {
            factory = resolveScope.ServiceProvider.GetService<IHttpClientFactory>();
        }

        var client = factory?.CreateClient() ?? _fallbackWebhookClient;

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, uri)
            {
                Content = new StringContent(jsonBody, Encoding.UTF8, "application/json"),
            };
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(_webhookTimeout);

            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                return (true, "sent", $"HTTP {(int)response.StatusCode}");
            }

            var code = $"http_{(int)response.StatusCode}";
            LogWebhookDispatchFailed(logger, null, businessId, label, code);
            return (false, code, $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}".Trim());
        }
#pragma warning disable CA1031 // Webhook 通知不可用时只记日志，绝不阻断告警评估
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
        {
            LogWebhookDispatchFailed(logger, exception, businessId, label, "failed");
            return (false, "failed", exception.Message);
        }
    }

    /// <summary>
    /// 按异常告警上下文构建标准模板变量字典
    /// </summary>
    /// <param name="rule">告警规则</param>
    /// <param name="runtimeCode">目标运行时编码</param>
    /// <param name="incidentId">事件主键</param>
    /// <param name="targetKey">对象归并键</param>
    /// <param name="evaluationPayloadJson">评估载荷 JSON</param>
    /// <param name="now">当前 UTC 时间</param>
    /// <returns>标准模板变量字典</returns>
    private static Dictionary<string, string> BuildAlertVariables(
        MgAlertRule rule,
        string runtimeCode,
        Guid incidentId,
        string targetKey,
        string evaluationPayloadJson,
        DateTimeOffset now)
    {
        var payload = ParseObjectOrEmpty(evaluationPayloadJson);
        var generatedAtUtc = now.ToString("O");
        var summaryText = $"[{rule.Severity.ToUpperInvariant()}] {rule.Name} ({runtimeCode})";

        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["runtimeCode"] = runtimeCode,
            ["ruleName"] = rule.Name,
            ["ruleKind"] = rule.RuleKind,
            ["severity"] = rule.Severity,
            ["incidentId"] = incidentId.ToString(),
            ["targetKey"] = targetKey,
            ["healthState"] = ReadNodeString(payload, "healthState", "unknown"),
            ["activeWorkers"] = ReadNodeString(payload, "activeWorkers", "0"),
            ["activeRuns"] = ReadNodeString(payload, "activeRuns", "0"),
            ["queueWaitMs"] = ReadNodeString(payload, "maxWaitMs", ReadNodeString(payload, "queueWaitMs", "0")),
            ["windowCallsTotal"] = ReadNodeString(payload, "totalCalls", "0"),
            ["windowCallsFailed"] = ReadNodeString(payload, "failedCalls", "0"),
            ["failureRatePercent"] = ReadNodeString(payload, "failureRate", "0"),
            ["succeededTasks"] = ReadNodeString(payload, "succeededTasks", "0"),
            ["deadTasks"] = ReadNodeString(payload, "deadTasks", "0"),
            ["occurrenceCount"] = "1",
            ["windowMinutes"] = Math.Max(1, rule.WindowMinutes).ToString(CultureInfo.InvariantCulture),
            ["summaryText"] = summaryText,
            ["generatedAtUtc"] = generatedAtUtc,
        };
    }

    /// <summary>
    /// 按定时状态汇报摘要构建标准模板变量字典
    /// </summary>
    /// <param name="rule">定时汇报规则</param>
    /// <param name="runtimeCode">目标运行时编码</param>
    /// <param name="reportId">汇报记录主键</param>
    /// <param name="digest">状态摘要对象</param>
    /// <param name="now">当前 UTC 时间</param>
    /// <returns>标准模板变量字典</returns>
    private static Dictionary<string, string> BuildStatusReportVariables(
        MgAlertRule rule,
        string runtimeCode,
        Guid reportId,
        JsonObject digest,
        DateTimeOffset now)
    {
        var failureRate = digest["failureRatePercent"]?.GetValue<double>() ?? 0.0;
        var generatedAtUtc = ReadNodeString(digest, "generatedAtUtc", now.ToString("O"));
        var summaryText = ReadNodeString(digest, "summaryText", $"运行域 {runtimeCode} 定时状态汇报");

        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["runtimeCode"] = runtimeCode,
            ["ruleName"] = rule.Name,
            ["ruleKind"] = rule.RuleKind,
            ["severity"] = rule.Severity,
            ["incidentId"] = reportId.ToString(),
            ["targetKey"] = $"status_report:{runtimeCode}",
            ["healthState"] = ReadNodeString(digest, "healthState", "unknown"),
            ["activeWorkers"] = ReadNodeString(digest, "activeWorkers", "0"),
            ["activeRuns"] = ReadNodeString(digest, "activeRuns", "0"),
            ["queueWaitMs"] = ReadNodeString(digest, "queueWaitMs", "0"),
            ["windowCallsTotal"] = ReadNodeString(digest, "windowCallsTotal", "0"),
            ["windowCallsFailed"] = ReadNodeString(digest, "windowCallsFailed", "0"),
            ["failureRatePercent"] = failureRate.ToString("F1", CultureInfo.InvariantCulture),
            ["succeededTasks"] = ReadNodeString(digest, "succeededTasks", "0"),
            ["deadTasks"] = ReadNodeString(digest, "deadTasks", "0"),
            ["occurrenceCount"] = "1",
            ["windowMinutes"] = Math.Max(1, rule.WindowMinutes).ToString(CultureInfo.InvariantCulture),
            ["summaryText"] = summaryText,
            ["generatedAtUtc"] = generatedAtUtc,
        };
    }

    /// <summary>
    /// 统一解析多通道或兼容渠道并派发规则通知
    /// </summary>
    /// <param name="scopes">作用域工厂</param>
    /// <param name="rule">规则实体</param>
    /// <param name="incidentId">事件或汇报主键</param>
    /// <param name="defaultSubject">默认邮件标题</param>
    /// <param name="defaultBody">默认邮件正文</param>
    /// <param name="emailBusinessType">邮件业务类型</param>
    /// <param name="fallbackWebhookPayload">标准回退 Webhook 载荷</param>
    /// <param name="variables">模板变量字典</param>
    /// <param name="now">当前 UTC 时间</param>
    /// <param name="logger">日志记录器</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>聚合后的派发结果</returns>
    private static async Task<RuleDispatchOutcome> DispatchRuleNotificationsAsync(
        IServiceScopeFactory scopes,
        MgAlertRule rule,
        Guid incidentId,
        string defaultSubject,
        string defaultBody,
        string emailBusinessType,
        JsonObject fallbackWebhookPayload,
        IReadOnlyDictionary<string, string> variables,
        DateTimeOffset now,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        var dispatchedChannels = new JsonArray();
        var emailStatuses = new List<string>();
        var webhookStatuses = new List<string>();
        var emailQueuedTotal = 0;

        var boundChannelIds = ParseChannelIds(rule.ChannelIdsJson);
        if (boundChannelIds.Count > 0)
        {
            var side = string.IsNullOrWhiteSpace(rule.OwnerTenantId) ? TenantIds.Platform : rule.OwnerTenantId;
            var loadedChannels = await StoreScope.ReadAsync(scopes, async (services, token) =>
            {
                var uow = services.GetRequiredService<SqlSugarUnitOfWork>();
                return await uow.ConnectionFor(typeof(MgNotificationChannel))
                    .Queryable<MgNotificationChannel>()
                    .Where(c => !c.IsDeleted
                        && c.IsEnabled
                        && boundChannelIds.Contains(c.Id)
                        && (c.OwnerTenantId == side || c.OwnerTenantId == TenantIds.Platform))
                    .ToListAsync(token)
                    .ConfigureAwait(false);
            }, cancellationToken).ConfigureAwait(false);

            var channelMap = loadedChannels.ToDictionary(static c => c.Id);
            foreach (var channelId in boundChannelIds)
            {
                if (!channelMap.TryGetValue(channelId, out var channel))
                {
                    continue;
                }

                // 规则级模板优先，留空时回退通道默认模板
                var effectiveTemplate = !string.IsNullOrWhiteSpace(rule.TemplateContent)
                    ? rule.TemplateContent
                    : channel.DefaultTemplate;
                var kind = channel.ChannelKind.Trim().ToLowerInvariant();

                switch (kind)
                {
                    case "in_app":
                        dispatchedChannels.Add(new JsonObject
                        {
                            ["channelId"] = channel.Id.ToString(),
                            ["name"] = channel.Name,
                            ["channelKind"] = "in_app",
                            ["status"] = "recorded",
                            ["succeeded"] = true,
                        });
                        break;

                    case "email":
                        var recipients = ParseEmailRecipients(channel.Target);
                        var emailBody = !string.IsNullOrWhiteSpace(effectiveTemplate)
                            ? RenderTemplate(effectiveTemplate, variables)
                            : defaultBody;
                        var emailDispatch = await TryDispatchEmailToRecipientsAsync(
                            scopes,
                            rule.OwnerTenantId,
                            incidentId,
                            channel.Name,
                            defaultSubject,
                            emailBody,
                            emailBusinessType,
                            recipients,
                            logger,
                            cancellationToken).ConfigureAwait(false);
                        emailStatuses.Add(emailDispatch.Status);
                        emailQueuedTotal += emailDispatch.QueuedCount;
                        dispatchedChannels.Add(new JsonObject
                        {
                            ["channelId"] = channel.Id.ToString(),
                            ["name"] = channel.Name,
                            ["channelKind"] = "email",
                            ["status"] = emailDispatch.Status,
                            ["succeeded"] = emailDispatch.Status is "queued" or "partial",
                        });
                        break;

                    case "webhook":
                        var (jsonBody, _) = BuildWebhookBody(effectiveTemplate, variables, fallbackWebhookPayload);
                        var webhookResult = await SendWebhookJsonAsync(
                            scopes,
                            channel.Name,
                            incidentId,
                            channel.Target,
                            jsonBody,
                            logger,
                            cancellationToken).ConfigureAwait(false);
                        webhookStatuses.Add(webhookResult.Status);
                        var webhookEntry = new JsonObject
                        {
                            ["channelId"] = channel.Id.ToString(),
                            ["name"] = channel.Name,
                            ["channelKind"] = "webhook",
                            ["status"] = webhookResult.Status,
                            ["succeeded"] = webhookResult.Succeeded,
                        };
                        if (!string.IsNullOrWhiteSpace(webhookResult.Detail))
                        {
                            webhookEntry["detail"] = webhookResult.Detail;
                        }

                        dispatchedChannels.Add(webhookEntry);
                        break;
                }
            }
        }
        else
        {
            // 未绑定通道 ID 时兼容原有 email:...|webhook:... 写法
            var legacyChannels = ParseNotificationChannels(rule.NotificationChannel);
            if (legacyChannels.HasEmailChannel)
            {
                var emailBody = !string.IsNullOrWhiteSpace(rule.TemplateContent)
                    ? RenderTemplate(rule.TemplateContent, variables)
                    : defaultBody;
                var dispatch = await TryDispatchEmailToRecipientsAsync(
                    scopes,
                    rule.OwnerTenantId,
                    incidentId,
                    rule.NotificationChannel ?? string.Empty,
                    defaultSubject,
                    emailBody,
                    emailBusinessType,
                    legacyChannels.EmailRecipients,
                    logger,
                    cancellationToken).ConfigureAwait(false);
                emailStatuses.Add(dispatch.Status);
                emailQueuedTotal += dispatch.QueuedCount;
                dispatchedChannels.Add(new JsonObject
                {
                    ["name"] = "legacy-email",
                    ["channelKind"] = "email",
                    ["status"] = dispatch.Status,
                    ["succeeded"] = dispatch.Status is "queued" or "partial",
                });
            }

            if (legacyChannels.HasWebhookChannel)
            {
                var (jsonBody, _) = BuildWebhookBody(rule.TemplateContent, variables, fallbackWebhookPayload);
                var legacyWebhookStatus = await TryDispatchWebhookAsync(
                    scopes,
                    rule,
                    incidentId,
                    jsonBody,
                    legacyChannels.WebhookUrls,
                    logger,
                    cancellationToken).ConfigureAwait(false);
                webhookStatuses.Add(legacyWebhookStatus);
                dispatchedChannels.Add(new JsonObject
                {
                    ["name"] = "legacy-webhook",
                    ["channelKind"] = "webhook",
                    ["status"] = legacyWebhookStatus,
                    ["succeeded"] = string.Equals(legacyWebhookStatus, "sent", StringComparison.Ordinal),
                });
            }
        }

        _ = now;
        var aggEmail = emailStatuses.Count == 0
            ? null
            : emailStatuses.All(static s => string.Equals(s, "queued", StringComparison.Ordinal))
                ? "queued"
                : emailStatuses.Any(static s => s is "queued" or "partial")
                    ? "partial"
                    : emailStatuses[0];
        var aggWebhook = webhookStatuses.Count == 0
            ? null
            : webhookStatuses.All(static s => string.Equals(s, "sent", StringComparison.Ordinal))
                ? "sent"
                : webhookStatuses.Any(static s => string.Equals(s, "sent", StringComparison.Ordinal))
                    ? "partial"
                    : webhookStatuses[0];

        return new RuleDispatchOutcome(
            aggEmail,
            emailStatuses.Count == 0 ? null : emailQueuedTotal,
            aggWebhook,
            dispatchedChannels);
    }

    /// <summary>
    /// 解析规则通知渠道字符串（支持 <c>|</c> 分隔的 <c>email:</c> 与 <c>webhook:</c> 多渠道组合）
    /// </summary>
    /// <param name="notificationChannel">规则通知渠道配置</param>
    /// <returns>解析后的邮件与 Webhook 目标集合</returns>
    private static (List<string> EmailRecipients, bool HasEmailChannel, List<string> WebhookUrls, bool HasWebhookChannel) ParseNotificationChannels(string? notificationChannel)
    {
        var emailRecipients = new List<string>();
        var webhookUrls = new List<string>();
        var hasEmail = false;
        var hasWebhook = false;

        if (string.IsNullOrWhiteSpace(notificationChannel))
        {
            return (emailRecipients, false, webhookUrls, false);
        }

        foreach (var segment in notificationChannel.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (segment.StartsWith(EmailChannelPrefix, StringComparison.OrdinalIgnoreCase))
            {
                hasEmail = true;
                var rawTargets = segment[EmailChannelPrefix.Length..];
                foreach (var part in rawTargets.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (part.Contains('@', StringComparison.Ordinal) && !emailRecipients.Contains(part, StringComparer.OrdinalIgnoreCase))
                    {
                        emailRecipients.Add(part);
                    }
                }
            }
            else if (segment.StartsWith(WebhookChannelPrefix, StringComparison.OrdinalIgnoreCase))
            {
                hasWebhook = true;
                var rawUrl = segment[WebhookChannelPrefix.Length..].Trim();
                if (!string.IsNullOrWhiteSpace(rawUrl) && !webhookUrls.Contains(rawUrl, StringComparer.Ordinal))
                {
                    webhookUrls.Add(rawUrl);
                }
            }
        }

        return (emailRecipients, hasEmail, webhookUrls, hasWebhook);
    }

    /// <summary>
    /// 向配置的 Webhook 地址列表发送 JSON POST 通知并聚合派发状态
    /// </summary>
    /// <remarks>
    /// 仅允许 http/https，拒绝内嵌凭据与云元数据地址，单次超时 10 秒，失败绝不阻断评估循环
    /// </remarks>
    /// <param name="scopes">作用域工厂</param>
    /// <param name="rule">告警规则</param>
    /// <param name="incidentId">事件或汇报记录主键</param>
    /// <param name="jsonBody">序列化后的 JSON 请求载荷</param>
    /// <param name="webhookUrls">Webhook 目标地址集合</param>
    /// <param name="logger">日志记录器</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>派发状态（sent、partial、invalid_url、http_XXX 或 failed）</returns>
    private static async Task<string> TryDispatchWebhookAsync(
        IServiceScopeFactory scopes,
        MgAlertRule rule,
        Guid incidentId,
        string jsonBody,
        List<string> webhookUrls,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        if (webhookUrls.Count == 0)
        {
            return "invalid_url";
        }

        var statuses = new List<string>(webhookUrls.Count);
        foreach (var rawUrl in webhookUrls)
        {
            var result = await SendWebhookJsonAsync(scopes, rule.Name, incidentId, rawUrl, jsonBody, logger, cancellationToken).ConfigureAwait(false);
            statuses.Add(result.Status);
        }

        if (statuses.All(static s => string.Equals(s, "sent", StringComparison.Ordinal)))
        {
            return "sent";
        }

        if (statuses.Any(static s => string.Equals(s, "sent", StringComparison.Ordinal)))
        {
            return "partial";
        }

        return statuses[0];
    }

    /// <summary>
    /// 将邮件、Webhook 与各通道派发结果回写到事件载荷
    /// </summary>
    /// <param name="scopes">作用域工厂</param>
    /// <param name="incidentId">事件主键</param>
    /// <param name="emailStatus">邮件派发状态（可空）</param>
    /// <param name="emailQueuedCount">邮件入队封数（可空）</param>
    /// <param name="webhookStatus">Webhook 派发状态（可空）</param>
    /// <param name="dispatchedChannels">各通道派发详情数组</param>
    /// <param name="now">当前 UTC 时间</param>
    /// <param name="cancellationToken">取消令牌</param>
    private static async Task RecordDispatchResultsAsync(
        IServiceScopeFactory scopes,
        Guid incidentId,
        string? emailStatus,
        int? emailQueuedCount,
        string? webhookStatus,
        JsonArray dispatchedChannels,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await StoreScope.WriteAsync(scopes, async (services, token) =>
        {
            var uow = services.GetRequiredService<SqlSugarUnitOfWork>();
            var client = uow.ConnectionFor(typeof(MgAlertIncident));
            var incident = await client.Queryable<MgAlertIncident>()
                .Where(i => i.Id == incidentId)
                .FirstAsync(token)
                .ConfigureAwait(false);
            if (incident is null)
            {
                return Result.Success();
            }

            var node = ParseObjectOrEmpty(incident.PayloadJson);
            if (emailStatus is not null)
            {
                node["emailDispatchStatus"] = emailStatus;
            }

            if (emailQueuedCount is { } count)
            {
                node["emailQueuedCount"] = count;
            }

            if (webhookStatus is not null)
            {
                node["webhookDispatchStatus"] = webhookStatus;
            }

            if (dispatchedChannels.Count > 0)
            {
                node["dispatchedChannels"] = dispatchedChannels.DeepClone();
            }

            incident.PayloadJson = node.ToJsonString();
            incident.ModifiedAt = now;
            incident.ConcurrencyStamp = Guid.NewGuid().ToString("N");
            await client.Updateable(incident).ExecuteCommandAsync(token).ConfigureAwait(false);
            return Result.Success();
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 尝试解析任意合法 JSON 节点
    /// </summary>
    /// <param name="json">待解析 JSON 字符串</param>
    /// <returns>成功返回节点，否则返回 null</returns>
    private static JsonNode? TryParseJsonNode(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// 读取 JSON 对象指定字段的字符串值
    /// </summary>
    /// <param name="node">JSON 对象</param>
    /// <param name="propertyName">字段名</param>
    /// <param name="fallback">缺省值</param>
    /// <returns>字段字符串值或缺省值</returns>
    private static string ReadNodeString(JsonObject node, string propertyName, string fallback)
    {
        if (!node.TryGetPropertyValue(propertyName, out var value) || value is null)
        {
            return fallback;
        }

        return value is JsonValue jsonValue
            ? jsonValue.ToString()
            : value.ToJsonString();
    }

    /// <summary>
    /// 安全解析 JSON 对象，异常或非对象时返回空对象
    /// </summary>
    /// <param name="json">JSON 字符串</param>
    /// <returns>JSON 对象节点</returns>
    private static JsonObject ParseObjectOrEmpty(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new JsonObject();
        }

        try
        {
            return JsonNode.Parse(json) as JsonObject ?? new JsonObject();
        }
        catch (JsonException)
        {
            return new JsonObject();
        }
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
    /// 规则多通道通知派发汇总
    /// </summary>
    /// <param name="EmailStatus">聚合邮件状态</param>
    /// <param name="EmailQueuedCount">聚合入队封数</param>
    /// <param name="WebhookStatus">聚合 Webhook 状态</param>
    /// <param name="DispatchedChannels">各通道派发详情数组</param>
    private sealed record RuleDispatchOutcome(
        string? EmailStatus,
        int? EmailQueuedCount,
        string? WebhookStatus,
        JsonArray DispatchedChannels)
    {
        /// <summary>
        /// 是否产生至少一条派发记录
        /// </summary>
        public bool HasAnyDispatch => EmailStatus is not null || WebhookStatus is not null || DispatchedChannels.Count > 0;
    }

    /// <summary>
    /// 匹配模板占位符 {{varName}}
    /// </summary>
    /// <returns>编译后的正则实例</returns>
    [GeneratedRegex(@"\{\{\s*([a-zA-Z0-9_]+)\s*\}\}", RegexOptions.CultureInvariant)]
    private static partial Regex TemplatePlaceholderRegex();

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

    /// <summary>
    /// 记录告警邮件通知被拒绝日志
    /// </summary>
    /// <param name="logger">日志记录器</param>
    /// <param name="incidentId">告警事件主键</param>
    /// <param name="target">收件地址或渠道</param>
    /// <param name="errorCode">错误码</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Maguire alert email notification for incident '{IncidentId}' to '{Target}' was not queued: {ErrorCode}.")]
    private static partial void LogEmailDispatchRejected(ILogger logger, Guid incidentId, string target, string errorCode);

    /// <summary>
    /// 记录告警邮件通知异常日志
    /// </summary>
    /// <param name="logger">日志记录器</param>
    /// <param name="exception">异常实例</param>
    /// <param name="incidentId">告警事件主键</param>
    /// <param name="channel">通知渠道</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Maguire alert email notification for incident '{IncidentId}' on channel '{Channel}' failed.")]
    private static partial void LogEmailDispatchFailed(ILogger logger, Exception exception, Guid incidentId, string channel);

    /// <summary>
    /// 记录 Webhook 通知派发失败日志
    /// </summary>
    /// <param name="logger">日志记录器</param>
    /// <param name="exception">异常实例（可选）</param>
    /// <param name="incidentId">事件或汇报主键</param>
    /// <param name="ruleName">规则名称</param>
    /// <param name="status">派发状态</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Maguire webhook notification for incident '{IncidentId}' (rule '{RuleName}') finished with status '{Status}'.")]
    private static partial void LogWebhookDispatchFailed(ILogger logger, Exception? exception, Guid incidentId, string ruleName, string status);
}
