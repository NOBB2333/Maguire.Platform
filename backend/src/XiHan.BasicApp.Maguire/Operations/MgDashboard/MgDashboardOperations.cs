// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using SqlSugar;
using XiHan.BasicApp.Maguire.Domain.Entities;
using XiHan.BasicApp.Maguire.Infrastructure;
using XiHan.BasicApp.Runtime.Queries;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Persistence.SqlSugar;
using XiHan.Framework.Primitives;

namespace XiHan.BasicApp.Maguire.Operations.MgDashboard;

/// <summary>
/// 查询 Maguire 控制平面总览指标
/// </summary>
/// <param name="gateway">运行时网关</param>
/// <param name="unitOfWork">SqlSugar 工作单元</param>
/// <param name="clock">时间源</param>
[Operation(Id, Stability = Stability.Preview, ReadOnly = true, Expose = Expose.Http, Permission = MaguirePermissions.DashboardRead)]
public sealed class GetMgDashboardOverview(
    MaguireRuntimeGateway gateway,
    SqlSugarUnitOfWork unitOfWork,
    TimeProvider clock) : IOperation<MgDashboardQueryRequest, MgDashboardOverviewResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-dashboard.overview";

    /// <inheritdoc />
    public async ValueTask<Result<MgDashboardOverviewResponse>> HandleAsync(MgDashboardQueryRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var ct = context.CancellationToken;
        var now = clock.GetUtcNow();

        var ownerTenantId = MaguireOwnership.OwnerOf(context);
        var runtimes = await gateway.ListEnabledRuntimesAsync(request.RuntimeCode, ct, ownerTenantId).ConfigureAwait(false);
        var items = new List<MgRuntimeOverviewItem>(runtimes.Count);
        var coverages = new List<string>(runtimes.Count);
        long? activeRunsSum = null;
        int? workersSum = null;
        long? failuresSum = null;
        long? browserSum = null;
        var reachable = 0;

        foreach (var rt in runtimes)
        {
            var summaryTask = gateway.GetAsync(rt, "/v1/runs/summary", ct, request.TargetTenantId);
            var workersTask = gateway.GetAsync(rt, "/v1/workers", ct, request.TargetTenantId);
            var resourcesTask = gateway.GetAsync(rt, "/v1/resources/snapshot", ct, request.TargetTenantId);
            var failuresTask = gateway.GetAsync(rt, "/v1/failures?mode=current&includeSummary=true&limit=1", ct, request.TargetTenantId);
            await Task.WhenAll(summaryTask, workersTask, resourcesTask, failuresTask).ConfigureAwait(false);

            var summary = summaryTask.Result;
            var workers = workersTask.Result;
            var resources = resourcesTask.Result;
            var failures = failuresTask.Result;
            var rtCoverage = MaguireRuntimeGateway.CombineCoverage([summary.Coverage, workers.Coverage, resources.Coverage, failures.Coverage]);
            coverages.Add(rtCoverage);

            if (rtCoverage != MaguireCoverage.Unreachable)
            {
                reachable++;
            }

            var rtActiveRuns = MaguireJsonHelpers.ReadInt64(summary.Payload, "activeRunCount", "activeRuns", "runningRuns");
            var rtFailures = MaguireJsonHelpers.ReadNestedInt64(failures.Payload, "summary", "totalCount");
            var rtWorkers = MaguireJsonHelpers.ReadArrayLength(workers.Payload, "items", "workers");
            var rtBrowsers = MaguireJsonHelpers.ReadNestedInt64(resources.Payload, "browserSessions", "activeSessionCount")
                ?? MaguireJsonHelpers.ReadInt64(resources.Payload, "browserActiveSessions", "activeBrowserSessions");

            if (rtActiveRuns is { } ar)
            {
                activeRunsSum = (activeRunsSum ?? 0) + ar;
            }

            if (rtWorkers is { } wc)
            {
                workersSum = (workersSum ?? 0) + wc;
            }

            if (rtFailures is { } fc)
            {
                failuresSum = (failuresSum ?? 0) + fc;
            }

            if (rtBrowsers is { } bc)
            {
                browserSum = (browserSum ?? 0) + bc;
            }

            items.Add(new MgRuntimeOverviewItem(
                rt.RuntimeCode,
                rt.Name,
                rtCoverage,
                rt.LastHealthState,
                rtActiveRuns,
                rtWorkers,
                rtFailures,
                summary.ErrorMessage ?? workers.ErrorMessage ?? resources.ErrorMessage ?? failures.ErrorMessage));
        }

        // 统计本地告警与 24 小时 OpenAPI 调用质量
        var incidentQuery = (await TenantScopedQuery.ForAsync<MgAlertIncident>(unitOfWork.ConnectionFor(typeof(MgAlertIncident)), context).ConfigureAwait(false))
            .OwnedByCurrentTenantOrPlatform(context)
            .Where(i => i.Status != "resolved");
        if (!string.IsNullOrWhiteSpace(request.RuntimeCode))
        {
            var code = request.RuntimeCode.Trim();
            incidentQuery = incidentQuery.Where(i => i.RuntimeCode == code);
        }

        var openIncidents = await incidentQuery.CountAsync(ct).ConfigureAwait(false);

        var since = now.AddHours(-24);
        var statuses = await (await TenantScopedQuery.ForAsync<MgApiCallLog>(unitOfWork.ConnectionFor(typeof(MgApiCallLog)), context).ConfigureAwait(false))
            .OwnedByCurrentTenantOrPlatform(context)
            .Where(c => c.OccurredAtUtc >= since)
            .Select(c => c.BusinessStatus)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        // 与调用汇总共用同一口径：排除沙盒 dry-run，succeeded / accepted / queued 视为成功
        var callSummary = MaguireCallMetrics.Summarize(statuses);
        var totalCalls = callSummary.Total;
        var successRate = callSummary.SuccessRate;

        return new MgDashboardOverviewResponse(
            MaguireRuntimeGateway.CombineCoverage(coverages),
            now,
            runtimes.Count,
            reachable,
            activeRunsSum,
            workersSum,
            failuresSum,
            browserSum,
            openIncidents,
            totalCalls,
            successRate,
            items);
    }
}

/// <summary>
/// 查询分钟级指标趋势序列
/// </summary>
/// <param name="unitOfWork">SqlSugar 工作单元</param>
/// <param name="clock">时间源</param>
[Operation(Id, Stability = Stability.Preview, ReadOnly = true, Expose = Expose.Http, Permission = MaguirePermissions.DashboardRead)]
public sealed class GetMgDashboardTrends(SqlSugarUnitOfWork unitOfWork, TimeProvider clock) : IOperation<MgDashboardTrendsRequest, MgDashboardTrendsResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-dashboard.trends";

    /// <inheritdoc />
    public async ValueTask<Result<MgDashboardTrendsResponse>> HandleAsync(MgDashboardTrendsRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var now = clock.GetUtcNow();
        var hours = Math.Clamp(request.Hours, 1, 168);
        var since = now.AddHours(-hours);

        var baseQuery = (await TenantScopedQuery.ForAsync<MgMetricBucket>(unitOfWork.ConnectionFor(typeof(MgMetricBucket)), context).ConfigureAwait(false))
            .OwnedByCurrentTenantOrPlatform(context)
            .Where(b => b.BucketUtc >= since);

        if (!string.IsNullOrWhiteSpace(request.RuntimeCode))
        {
            var code = request.RuntimeCode.Trim();
            baseQuery = baseQuery.Where(b => b.RuntimeCode == code);
        }

        if (!string.IsNullOrWhiteSpace(request.MetricName))
        {
            var metric = request.MetricName.Trim();
            baseQuery = baseQuery.Where(b => b.MetricName == metric);
        }

        var query = baseQuery;
        string? requestedTenant = string.IsNullOrWhiteSpace(request.TargetTenantId) ? null : request.TargetTenantId.Trim();
        if (requestedTenant is not null)
        {
            query = query.Where(b => b.TargetTenantId == requestedTenant);
        }

        // 按时间倒序截取最新 20,000 条（采样器固定写入 target_tenant_id="all"，指定租户无点位时回退聚合桶）
        var rawRows = await query.OrderBy(b => b.BucketUtc, OrderByType.Desc).Take(20_000).ToListAsync(context.CancellationToken).ConfigureAwait(false);
        if (rawRows.Count == 0 && requestedTenant is not null && !string.Equals(requestedTenant, "all", StringComparison.OrdinalIgnoreCase))
        {
            rawRows = await baseQuery
                .Where(b => b.TargetTenantId == "all")
                .OrderBy(b => b.BucketUtc, OrderByType.Desc)
                .Take(20_000)
                .ToListAsync(context.CancellationToken)
                .ConfigureAwait(false);
        }
        rawRows.Reverse();

        // 按窗口自适应降采样（1m / 5m / 30m / 60m），避免长窗口被 Take(2000) 静默截断
        var bucketMinutes = hours <= 6 ? 1 : hours <= 24 ? 5 : hours <= 72 ? 30 : 60;
        var points = rawRows
            .GroupBy(b =>
            {
                var flooredTicks = b.BucketUtc.UtcTicks - (b.BucketUtc.UtcTicks % TimeSpan.FromMinutes(bucketMinutes).Ticks);
                return (b.RuntimeCode, b.TargetTenantId, b.MetricName, b.DimensionKey, BucketUtc: new DateTimeOffset(flooredTicks, TimeSpan.Zero));
            })
            .OrderBy(g => g.Key.BucketUtc)
            .Select(g =>
            {
                var ordered = g.OrderBy(x => x.BucketUtc).ToList();
                var last = ordered[^1];
                return new MgMetricPointResponse(
                    g.Key.RuntimeCode,
                    g.Key.TargetTenantId,
                    g.Key.MetricName,
                    g.Key.DimensionKey,
                    g.Key.BucketUtc,
                    ordered.Sum(x => x.SampleCount),
                    last.LatestValue,
                    ordered.Min(x => x.MinValue),
                    ordered.Max(x => x.MaxValue),
                    ordered.Sum(x => x.DeltaValue));
            })
            .ToList();

        var coverage = points.Count > 0 ? MaguireCoverage.Complete : MaguireCoverage.Partial;
        return new MgDashboardTrendsResponse(coverage, now, points);
    }
}

/// <summary>
/// 查询采集产出统计摘要
/// </summary>
/// <param name="gateway">运行时网关</param>
[Operation(Id, Stability = Stability.Preview, ReadOnly = true, Expose = Expose.Http, Permission = MaguirePermissions.DashboardRead)]
public sealed class GetMgDashboardOutputStats(MaguireRuntimeGateway gateway) : IOperation<MgDashboardOutputStatsRequest, MgDashboardOutputStatsResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-dashboard.output-stats";

    /// <inheritdoc />
    public async ValueTask<Result<MgDashboardOutputStatsResponse>> HandleAsync(MgDashboardOutputStatsRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var path = string.IsNullOrWhiteSpace(request.RunId)
            ? "/v1/outputs/summary"
            : $"/v1/runs/{Uri.EscapeDataString(request.RunId.Trim())}/outputs/summary";
        var response = await gateway.QueryRuntimeAsync(request.RuntimeCode, path, context.CancellationToken, request.TargetTenantId, MaguireOwnership.OwnerOf(context)).ConfigureAwait(false);

        return new MgDashboardOutputStatsResponse(
            response.RuntimeCode,
            response.Coverage,
            response.SampledAtUtc,
            response.Payload,
            response.ErrorMessage);
    }
}

/// <summary>
/// 查询各运行时健康覆盖度与可达性
/// </summary>
/// <remarks>
/// 未配置业务目标总量时返回 <c>coverageMode = "runtime-health"</c>
/// </remarks>
/// <param name="gateway">运行时网关</param>
/// <param name="unitOfWork">SqlSugar 工作单元</param>
/// <param name="clock">时间源</param>
[Operation(Id, Stability = Stability.Preview, ReadOnly = true, Expose = Expose.Http, Permission = MaguirePermissions.DashboardRead)]
public sealed class GetMgDashboardCoverage(
    MaguireRuntimeGateway gateway,
    SqlSugarUnitOfWork unitOfWork,
    TimeProvider clock) : IOperation<MgDashboardQueryRequest, MgDashboardCoverageResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-dashboard.coverage";

    /// <inheritdoc />
    public async ValueTask<Result<MgDashboardCoverageResponse>> HandleAsync(MgDashboardQueryRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var ct = context.CancellationToken;
        var now = clock.GetUtcNow();

        var query = (await TenantScopedQuery.ForAsync<MgRuntimeConnection>(unitOfWork.ConnectionFor(typeof(MgRuntimeConnection)), context).ConfigureAwait(false))
            .OwnedByCurrentTenantOrPlatform(context);
        if (!string.IsNullOrWhiteSpace(request.RuntimeCode))
        {
            var code = request.RuntimeCode.Trim();
            query = query.Where(r => r.RuntimeCode == code);
        }

        var runtimes = await query.OrderBy(r => r.RuntimeCode).ToListAsync(ct).ConfigureAwait(false);
        var items = new List<MgRuntimeCoverageItem>(runtimes.Count);
        var coverages = new List<string>();

        foreach (var rt in runtimes)
        {
            if (!rt.IsEnabled)
            {
                items.Add(new MgRuntimeCoverageItem(rt.RuntimeCode, rt.Name, rt.BaseUrl, false, MaguireCoverage.Unreachable, "disabled", rt.DbEngine, rt.SchemaVersion, 0, rt.LastTestedAtUtc, "runtime_disabled"));
                continue;
            }

            var probe = await gateway.GetAsync(rt, "/v1/capabilities", ct, request.TargetTenantId).ConfigureAwait(false);
            coverages.Add(probe.Coverage);
            items.Add(new MgRuntimeCoverageItem(
                rt.RuntimeCode,
                rt.Name,
                rt.BaseUrl,
                true,
                probe.Coverage,
                probe.IsSuccess ? "healthy" : "unreachable",
                rt.DbEngine,
                rt.SchemaVersion,
                probe.DurationMs,
                rt.LastTestedAtUtc,
                probe.ErrorMessage));
        }

        return new MgDashboardCoverageResponse(MaguireRuntimeGateway.CombineCoverage(coverages), now, items, "runtime-health");
    }
}
