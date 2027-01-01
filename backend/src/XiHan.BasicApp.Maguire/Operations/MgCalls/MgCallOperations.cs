// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using System.Text.Json;
using SqlSugar;
using XiHan.BasicApp.Contracts.Paging;
using XiHan.BasicApp.Maguire.Domain.Entities;
using XiHan.BasicApp.Maguire.Infrastructure;
using XiHan.BasicApp.Maguire.Operations.MgServices;
using XiHan.BasicApp.Runtime.Queries;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Persistence.SqlSugar;
using XiHan.Framework.Primitives;

namespace XiHan.BasicApp.Maguire.Operations.MgCalls;

/// <summary>
/// 分页查询 OpenAPI 与沙盒调用日志
/// </summary>
/// <param name="unitOfWork">SqlSugar 工作单元</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.CallsRead)]
public sealed class ListMgApiCalls(SqlSugarUnitOfWork unitOfWork) : IOperation<PageRequest, PageResult<MgApiCallLogResponse>>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-calls.list";

    /// <inheritdoc />
    public ValueTask<Result<PageResult<MgApiCallLogResponse>>> HandleAsync(PageRequest request, InvocationContext context)
        => QueryCallsAsync(unitOfWork, request, asyncOnly: false, context);

    /// <summary>
    /// 通用调用日志分页查询实现
    /// </summary>
    /// <param name="unitOfWork">SqlSugar 工作单元</param>
    /// <param name="request">分页请求</param>
    /// <param name="asyncOnly">是否仅查询异步作业</param>
    /// <param name="context">调用上下文</param>
    /// <returns>调用日志分页结果</returns>
    internal static async ValueTask<Result<PageResult<MgApiCallLogResponse>>> QueryCallsAsync(
        SqlSugarUnitOfWork unitOfWork,
        PageRequest request,
        bool asyncOnly,
        InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var query = (await TenantScopedQuery.ForAsync<MgApiCallLog>(unitOfWork.ConnectionFor(typeof(MgApiCallLog)), context).ConfigureAwait(false)).OwnedByCurrentTenantOrPlatform(context);
        if (asyncOnly)
        {
            query = query.Where(c => c.IsAsyncJob);
        }

        if (!string.IsNullOrWhiteSpace(request.Keyword))
        {
            var keyword = request.Keyword.Trim();
            query = query.Where(c => c.RequestId.Contains(keyword) || c.EndpointCode.Contains(keyword) || (c.PrimaryRunId != null && c.PrimaryRunId.Contains(keyword)));
        }

        foreach (var filter in request.Filters)
        {
            var value = filter.Value ?? string.Empty;
            var filtered = (filter.Field, filter.Operator) switch
            {
                ("endpointCode", "eq") => Result.Success(query.Where(c => c.EndpointCode == value)),
                ("businessStatus", "eq") => Result.Success(query.Where(c => c.BusinessStatus == value)),
                ("jobState", "eq") => Result.Success(query.Where(c => c.JobState == value)),
                ("errorCode", "eq") => Result.Success(query.Where(c => c.ErrorCode == value)),
                ("appId", "eq") when Guid.TryParse(value, out var appId) => Result.Success(query.Where(c => c.AppId == appId)),
                ("isAsyncJob", "eq") when bool.TryParse(value, out var isAsync) => Result.Success(query.Where(c => c.IsAsyncJob == isAsync)),
                _ => Error.Validation(MaguireErrors.QueryUnsupported, MaguireMessages.FilterUnsupported, MessageArguments.Of(("field", filter.Field), ("operator", filter.Operator))),
            };
            if (!filtered.TryGetValue(out query))
            {
                return filtered.Error!;
            }
        }

        query = query.OrderBy(c => c.OccurredAtUtc, OrderByType.Desc);
        var total = new RefAsync<int>();
        var rows = await query.ToStablePageAsync(request.Page, total, context.CancellationToken).ConfigureAwait(false);
        var enriched = await EnrichCallLogsAsync(unitOfWork, rows, context.CancellationToken).ConfigureAwait(false);
        return new PageResult<MgApiCallLogResponse>(enriched, total.Value, request.Page);
    }

    /// <summary>
    /// 批量补全调用日志的客户、应用与服务名称
    /// </summary>
    /// <param name="unitOfWork">SqlSugar 工作单元</param>
    /// <param name="rows">调用日志实体列表</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>包含可读名称与响应预览的日志响应列表</returns>
    internal static async Task<List<MgApiCallLogResponse>> EnrichCallLogsAsync(
        SqlSugarUnitOfWork unitOfWork,
        IReadOnlyList<MgApiCallLog> rows,
        CancellationToken cancellationToken)
    {
        if (rows.Count == 0)
        {
            return [];
        }

        var clientIds = rows.Where(static r => r.ClientId.HasValue).Select(static r => r.ClientId!.Value).Distinct().ToList();
        var appIds = rows.Where(static r => r.AppId.HasValue).Select(static r => r.AppId!.Value).Distinct().ToList();
        var bindingIds = rows.Where(static r => r.ServiceBindingId.HasValue).Select(static r => r.ServiceBindingId!.Value).Distinct().ToList();

        var clients = clientIds.Count == 0
            ? new Dictionary<Guid, (string Code, string Name)>()
            : (await unitOfWork.ConnectionFor(typeof(MgApiClient))
                .Queryable<MgApiClient>()
                .Where(c => clientIds.Contains(c.Id))
                .Select(c => new { c.Id, c.ClientCode, c.Name })
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false))
                .ToDictionary(static c => c.Id, static c => (Code: c.ClientCode, Name: c.Name));

        var apps = appIds.Count == 0
            ? new Dictionary<Guid, (string Code, string Name)>()
            : (await unitOfWork.ConnectionFor(typeof(MgApiApplication))
                .Queryable<MgApiApplication>()
                .Where(a => appIds.Contains(a.Id))
                .Select(a => new { a.Id, a.AppCode, a.Name })
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false))
                .ToDictionary(static a => a.Id, static a => (Code: a.AppCode, Name: a.Name));

        var bindings = bindingIds.Count == 0
            ? new Dictionary<Guid, string>()
            : (await unitOfWork.ConnectionFor(typeof(MgServiceBinding))
                .Queryable<MgServiceBinding>()
                .Where(b => bindingIds.Contains(b.Id))
                .Select(b => new { b.Id, b.DisplayName })
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false))
                .ToDictionary(static b => b.Id, static b => b.DisplayName);

        return rows.Select(row =>
        {
            var clientInfo = row.ClientId.HasValue && clients.TryGetValue(row.ClientId.Value, out var ci) ? ci : default;
            var appInfo = row.AppId.HasValue && apps.TryGetValue(row.AppId.Value, out var ai) ? ai : default;
            var displayName = row.ServiceBindingId.HasValue && bindings.TryGetValue(row.ServiceBindingId.Value, out var bn) ? bn : null;
            return MgApiCallLogResponse.From(
                row,
                clientInfo.Code,
                clientInfo.Name,
                appInfo.Code,
                appInfo.Name,
                displayName);
        }).ToList();
    }
}

/// <summary>
/// 统计窗口内的调用吞吐、成功率与 P95 时延
/// </summary>
/// <param name="unitOfWork">SqlSugar 工作单元</param>
/// <param name="clock">时间源</param>
[Operation(Id, Stability = Stability.Preview, ReadOnly = true, Expose = Expose.Http, Permission = MaguirePermissions.CallsRead)]
public sealed class GetMgCallsSummary(SqlSugarUnitOfWork unitOfWork, TimeProvider clock) : IOperation<MgCallsSummaryRequest, MgCallsSummaryResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-calls.summary";

    /// <inheritdoc />
    public async ValueTask<Result<MgCallsSummaryResponse>> HandleAsync(MgCallsSummaryRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var now = clock.GetUtcNow();
        var hours = Math.Clamp(request.Hours, 1, 720);
        var since = now.AddHours(-hours);

        var query = (await TenantScopedQuery.ForAsync<MgApiCallLog>(unitOfWork.ConnectionFor(typeof(MgApiCallLog)), context).ConfigureAwait(false))
            .OwnedByCurrentTenantOrPlatform(context)
            .Where(c => c.OccurredAtUtc >= since);

        if (!string.IsNullOrWhiteSpace(request.EndpointCode))
        {
            var ep = request.EndpointCode.Trim();
            query = query.Where(c => c.EndpointCode == ep);
        }

        if (request.AppId is { } appId)
        {
            query = query.Where(c => c.AppId == appId);
        }

        var rawRows = await query.Select(c => new { c.BusinessStatus, c.DurationMs, c.IsAsyncJob, c.OccurredAtUtc }).ToListAsync(context.CancellationToken).ConfigureAwait(false);
        // 统一排除沙盒 dry-run 调用，与控制平面总览成功率口径一致
        var rows = rawRows.Where(static r => !MaguireCallMetrics.IsDryRun(r.BusinessStatus)).ToList();
        var (total, succeeded, rejected, failed, successRate) = MaguireCallMetrics.Summarize(rows.Select(static r => r.BusinessStatus));
        var asyncJobs = rows.Count(static r => r.IsAsyncJob);
        var avgDuration = total == 0 ? 0.0 : Math.Round(rows.Average(static r => r.DurationMs), 2);
        var p95 = ComputeP95(rows.Select(static r => r.DurationMs).ToList());
        var bucketByDay = hours > 72;
        var buckets = rows
            .GroupBy(r => AlignBucketUtc(r.OccurredAtUtc, bucketByDay))
            .OrderBy(static g => g.Key)
            .Select(static g =>
            {
                var b = MaguireCallMetrics.Summarize(g.Select(static r => r.BusinessStatus));
                var bAvg = b.Total == 0 ? 0.0 : Math.Round(g.Average(static r => r.DurationMs), 2);
                return new MgCallsTrendBucket(g.Key, b.Total, b.Succeeded, b.Failed, b.Rejected, bAvg);
            })
            .ToList();

        return new MgCallsSummaryResponse(hours, total, succeeded, failed, rejected, asyncJobs, successRate, avgDuration, p95, now, buckets);
    }

    /// <summary>
    /// 将时间戳对齐到小时或自然日 UTC 桶起点
    /// </summary>
    /// <param name="timestamp">原始时间戳</param>
    /// <param name="byDay">是否按天聚合</param>
    /// <returns>对齐后的 UTC 时间桶</returns>
    private static DateTimeOffset AlignBucketUtc(DateTimeOffset timestamp, bool byDay)
    {
        var utc = timestamp.ToUniversalTime();
        return byDay
            ? new DateTimeOffset(utc.Year, utc.Month, utc.Day, 0, 0, 0, TimeSpan.Zero)
            : new DateTimeOffset(utc.Year, utc.Month, utc.Day, utc.Hour, 0, 0, TimeSpan.Zero);
    }

    /// <summary>
    /// 计算长整型耗时列表的 P95 分位值
    /// </summary>
    /// <param name="durations">耗时集合</param>
    /// <returns>P95 毫秒数</returns>
    private static long ComputeP95(List<long> durations)
    {
        if (durations.Count == 0)
        {
            return 0;
        }

        durations.Sort();
        var index = (int)Math.Ceiling(durations.Count * 0.95) - 1;
        return durations[Math.Clamp(index, 0, durations.Count - 1)];
    }
}

/// <summary>
/// 查询单次请求的六阶段履约时间轴与配额流水
/// </summary>
/// <param name="unitOfWork">SqlSugar 工作单元</param>
[Operation(Id, Stability = Stability.Preview, ReadOnly = true, Expose = Expose.Http, Permission = MaguirePermissions.CallsRead)]
public sealed class GetMgCallTimeline(SqlSugarUnitOfWork unitOfWork) : IOperation<MgCallTimelineRequest, MgCallTimelineResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-calls.timeline";

    /// <inheritdoc />
    public async ValueTask<Result<MgCallTimelineResponse>> HandleAsync(MgCallTimelineRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var ct = context.CancellationToken;
        var requestId = request.RequestId.Trim();

        var log = await (await TenantScopedQuery.ForAsync<MgApiCallLog>(unitOfWork.ConnectionFor(typeof(MgApiCallLog)), context).ConfigureAwait(false))
            .OwnedByCurrentTenantOrPlatform(context)
            .Where(c => c.RequestId == requestId)
            .FirstAsync(ct)
            .ConfigureAwait(false);
        if (log is null)
        {
            return Error.NotFound(MaguireErrors.CallLogNotFound, MaguireMessages.CallLogNotFound, MessageArguments.Of(("requestId", requestId)));
        }

        var ledgers = await (await TenantScopedQuery.ForAsync<MgQuotaLedger>(unitOfWork.ConnectionFor(typeof(MgQuotaLedger)), context).ConfigureAwait(false))
            .OwnedByCurrentTenantOrPlatform(context)
            .Where(l => l.RequestId == requestId)
            .OrderBy(l => l.OccurredAtUtc, OrderByType.Asc)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var stages = ParseStages(log.StageTimingsJson);
        var entries = ledgers.Select(static l => new MgQuotaLedgerEntryResponse(l.Id, l.GrantId, l.Delta, l.Reason, l.OccurredAtUtc)).ToList();
        var enriched = (await ListMgApiCalls.EnrichCallLogsAsync(unitOfWork, [log], ct).ConfigureAwait(false))[0];
        return new MgCallTimelineResponse(enriched, stages, entries);
    }

    /// <summary>
    /// 反序列化六阶段履约耗时 JSON 数组
    /// </summary>
    /// <param name="json">库内存储的阶段 JSON</param>
    /// <returns>阶段列表</returns>
    private static List<MgCallStageTiming> ParseStages(string? json)
    {
        var list = new List<MgCallStageTiming>();
        if (string.IsNullOrWhiteSpace(json))
        {
            return list;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return list;
            }

            foreach (var item in document.RootElement.EnumerateArray())
            {
                var stage = MaguireJsonHelpers.ReadString(item, "stage") ?? "unknown";
                var status = MaguireJsonHelpers.ReadString(item, "status") ?? "unknown";
                var duration = MaguireJsonHelpers.ReadInt64(item, "durationMs") ?? 0;
                var detail = MaguireJsonHelpers.ReadString(item, "detail") ?? string.Empty;
                list.Add(new MgCallStageTiming(stage, status, duration, detail));
            }
        }
        catch (JsonException)
        {
            // 非法 JSON 不抛出，交由调用方查看原始 StageTimingsJson
        }

        return list;
    }
}

/// <summary>
/// 分页查询异步作业模式的调用列表
/// </summary>
/// <param name="unitOfWork">SqlSugar 工作单元</param>
[Operation(Id, Stability = Stability.Preview, ReadOnly = true, Expose = Expose.Http, Permission = MaguirePermissions.CallsRead)]
public sealed class ListMgAsyncJobs(SqlSugarUnitOfWork unitOfWork) : IOperation<PageRequest, PageResult<MgApiCallLogResponse>>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-calls.jobs";

    /// <inheritdoc />
    public ValueTask<Result<PageResult<MgApiCallLogResponse>>> HandleAsync(PageRequest request, InvocationContext context)
        => ListMgApiCalls.QueryCallsAsync(unitOfWork, request, asyncOnly: true, context);
}

/// <summary>
/// 核对配额周期用量表与幂等计费流水台账的一致性
/// </summary>
/// <param name="unitOfWork">SqlSugar 工作单元</param>
/// <param name="clock">时间源</param>
[Operation(Id, Stability = Stability.Preview, ReadOnly = true, Expose = Expose.Http, Permission = MaguirePermissions.CallsRead)]
public sealed class GetMgQuotaReconciliation(SqlSugarUnitOfWork unitOfWork, TimeProvider clock) : IOperation<MgQuotaReconciliationRequest, MgQuotaReconciliationResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-calls.reconciliation";

    /// <inheritdoc />
    public async ValueTask<Result<MgQuotaReconciliationResponse>> HandleAsync(MgQuotaReconciliationRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var ct = context.CancellationToken;

        var periodWindow = ResolvePeriodWindow(request.PeriodKind, request.PeriodKey);
        if (!periodWindow.TryGetValue(out var window))
        {
            return periodWindow.Error!;
        }

        var grantQuery = (await TenantScopedQuery.ForAsync<MgApiGrant>(unitOfWork.ConnectionFor(typeof(MgApiGrant)), context).ConfigureAwait(false))
            .OwnedByCurrentTenantOrPlatform(context);
        if (request.GrantId is { } grantId)
        {
            grantQuery = grantQuery.Where(g => g.Id == grantId);
        }

        const int maxGrants = 1000;
        var totalGrants = await grantQuery.CountAsync(ct).ConfigureAwait(false);
        var grants = await grantQuery.OrderBy(g => g.CreatedAt, OrderByType.Desc).Take(maxGrants).ToListAsync(ct).ConfigureAwait(false);
        var truncated = totalGrants > grants.Count;
        var grantIds = grants.Select(static g => g.Id).ToList();

        var usageQuery = (await TenantScopedQuery.ForAsync<MgQuotaUsage>(unitOfWork.ConnectionFor(typeof(MgQuotaUsage)), context).ConfigureAwait(false))
            .OwnedByCurrentTenantOrPlatform(context)
            .Where(u => grantIds.Contains(u.GrantId));
        if (!string.IsNullOrWhiteSpace(window.PeriodKind))
        {
            var pk = window.PeriodKind;
            usageQuery = usageQuery.Where(u => u.PeriodKind == pk);
        }
        else
        {
            usageQuery = usageQuery.Where(u => u.PeriodKind != "rpm");
        }

        if (!string.IsNullOrWhiteSpace(window.PeriodKey))
        {
            var key = window.PeriodKey;
            usageQuery = usageQuery.Where(u => u.PeriodKey == key);
        }

        var usages = grantIds.Count == 0
            ? []
            : await usageQuery.ToListAsync(ct).ConfigureAwait(false);

        var ledgerQuery = (await TenantScopedQuery.ForAsync<MgQuotaLedger>(unitOfWork.ConnectionFor(typeof(MgQuotaLedger)), context).ConfigureAwait(false))
            .OwnedByCurrentTenantOrPlatform(context)
            .Where(l => grantIds.Contains(l.GrantId));
        if (window.StartUtc is { } startUtc && window.EndUtc is { } endUtc)
        {
            ledgerQuery = ledgerQuery.Where(l => l.OccurredAtUtc >= startUtc && l.OccurredAtUtc < endUtc);
        }

        var ledgers = grantIds.Count == 0
            ? []
            : await ledgerQuery.ToListAsync(ct).ConfigureAwait(false);

        var usageByGrant = usages.GroupBy(static u => u.GrantId).ToDictionary(static g => g.Key, static g => g.Sum(static u => u.UsedCount));
        var ledgerByGrant = ledgers.GroupBy(static l => l.GrantId).ToDictionary(static g => g.Key, static g => g.ToList());

        // 批量加载关联应用、客户与服务元数据，避免逐条回查
        var appIds = grants.Select(static g => g.AppId).Distinct().ToList();
        var bindingIds = grants.Select(static g => g.ServiceBindingId).Distinct().ToList();

        var apps = appIds.Count == 0
            ? new Dictionary<Guid, (Guid ClientId, string AppCode, string AppName)>()
            : (await unitOfWork.ConnectionFor(typeof(MgApiApplication))
                .Queryable<MgApiApplication>()
                .Where(a => appIds.Contains(a.Id))
                .Select(a => new { a.Id, a.ClientId, a.AppCode, a.Name })
                .ToListAsync(ct)
                .ConfigureAwait(false))
                .ToDictionary(static a => a.Id, static a => (ClientId: a.ClientId, AppCode: a.AppCode, AppName: a.Name));

        var clientIds = apps.Values.Select(static a => a.ClientId).Distinct().ToList();
        var clients = clientIds.Count == 0
            ? new Dictionary<Guid, (string ClientCode, string ClientName)>()
            : (await unitOfWork.ConnectionFor(typeof(MgApiClient))
                .Queryable<MgApiClient>()
                .Where(c => clientIds.Contains(c.Id))
                .Select(c => new { c.Id, c.ClientCode, c.Name })
                .ToListAsync(ct)
                .ConfigureAwait(false))
                .ToDictionary(static c => c.Id, static c => (ClientCode: c.ClientCode, ClientName: c.Name));

        var bindings = bindingIds.Count == 0
            ? new Dictionary<Guid, (string EndpointCode, string DisplayName)>()
            : (await unitOfWork.ConnectionFor(typeof(MgServiceBinding))
                .Queryable<MgServiceBinding>()
                .Where(b => bindingIds.Contains(b.Id))
                .Select(b => new { b.Id, b.EndpointCode, b.DisplayName })
                .ToListAsync(ct)
                .ConfigureAwait(false))
                .ToDictionary(static b => b.Id, static b => (EndpointCode: b.EndpointCode, DisplayName: b.DisplayName));

        var items = new List<MgQuotaReconciliationItem>(grants.Count);
        var unbalanced = 0;
        foreach (var grant in grants)
        {
            var usageTotal = usageByGrant.GetValueOrDefault(grant.Id, 0L);
            var grantLedgers = ledgerByGrant.GetValueOrDefault(grant.Id);
            var netLedger = grantLedgers?.Sum(static l => l.Delta) ?? 0L;
            var charged = grantLedgers?.Where(static l => l.Delta > 0).Sum(static l => l.Delta) ?? 0L;
            var refunded = grantLedgers?.Where(static l => l.Delta < 0).Sum(static l => -l.Delta) ?? 0L;
            var diff = usageTotal - netLedger;
            var balanced = diff == 0;
            if (!balanced)
            {
                unbalanced++;
            }

            var hasApp = apps.TryGetValue(grant.AppId, out var appInfo);
            var hasClient = hasApp && clients.TryGetValue(appInfo.ClientId, out var clientInfo);
            var clientInfoSafe = hasClient ? clients[appInfo.ClientId] : default;
            var hasBinding = bindings.TryGetValue(grant.ServiceBindingId, out var bindingInfo);

            items.Add(new MgQuotaReconciliationItem(
                grant.Id,
                grant.AppId,
                grant.ServiceBindingId,
                grant.DailyQuota,
                grant.MonthlyQuota,
                usageTotal,
                netLedger,
                charged,
                refunded,
                diff,
                balanced,
                hasClient ? clientInfoSafe.ClientCode : null,
                hasClient ? clientInfoSafe.ClientName : null,
                hasApp ? appInfo.AppCode : null,
                hasApp ? appInfo.AppName : null,
                hasBinding ? bindingInfo.EndpointCode : null,
                hasBinding ? bindingInfo.DisplayName : null));
        }

        return new MgQuotaReconciliationResponse(clock.GetUtcNow(), totalGrants, unbalanced, items, truncated);
    }

    /// <summary>
    /// 解析并校验对账周期及对应的 UTC 时间区间
    /// </summary>
    /// <param name="rawPeriodKind">可选周期类型（daily 或 monthly）</param>
    /// <param name="rawPeriodKey">可选周期键（yyyy-MM-dd 或 yyyy-MM）</param>
    /// <returns>规范化周期过滤参数与起止时间</returns>
    private static Result<(string? PeriodKind, string? PeriodKey, DateTimeOffset? StartUtc, DateTimeOffset? EndUtc)> ResolvePeriodWindow(string? rawPeriodKind, string? rawPeriodKey)
    {
        var kind = string.IsNullOrWhiteSpace(rawPeriodKind) ? null : rawPeriodKind.Trim().ToLowerInvariant();
        var key = string.IsNullOrWhiteSpace(rawPeriodKey) ? null : rawPeriodKey.Trim();
        if (kind is not null && kind is not ("daily" or "monthly"))
        {
            return Error.Validation(MaguireErrors.ArgumentInvalid, MaguireMessages.ArgumentInvalid, MessageArguments.Of(("field", "periodKind")));
        }

        if (key is null)
        {
            // 未指定周期时默认只聚合 daily 桶，避免 daily 与 monthly 同时累加导致双倍计入
            return (kind ?? "daily", null, null, null);
        }

        kind ??= key.Length == 7 ? "monthly" : key.Length == 10 ? "daily" : null;
        if (kind == "daily" && DateOnly.TryParseExact(key, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
        {
            var start = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            return (kind, key, start, start.AddDays(1));
        }

        if (kind == "monthly" && DateOnly.TryParseExact(key + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var monthStart))
        {
            var start = new DateTimeOffset(monthStart.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            return (kind, key, start, start.AddMonths(1));
        }

        return Error.Validation(MaguireErrors.ArgumentInvalid, MaguireMessages.ArgumentInvalid, MessageArguments.Of(("field", "periodKey")));
    }
}
