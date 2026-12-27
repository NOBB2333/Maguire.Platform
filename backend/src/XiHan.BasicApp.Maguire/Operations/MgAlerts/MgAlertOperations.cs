// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using SqlSugar;
using XiHan.BasicApp.Contracts.Paging;
using XiHan.BasicApp.Maguire.Domain.Entities;
using XiHan.BasicApp.Maguire.Infrastructure;
using XiHan.BasicApp.Runtime.Queries;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Persistence.Abstractions.Identifiers;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Persistence.SqlSugar;
using XiHan.Framework.Primitives;

namespace XiHan.BasicApp.Maguire.Operations.MgAlerts;

/// <summary>
/// 分页查询告警规则列表
/// </summary>
/// <param name="unitOfWork">SqlSugar 工作单元</param>
[Operation(Id, Stability = Stability.Preview, ReadOnly = true, Expose = Expose.Http, Permission = MaguirePermissions.AlertsRead)]
public sealed class ListMgAlertRules(SqlSugarUnitOfWork unitOfWork) : IOperation<PageRequest, PageResult<MgAlertRuleResponse>>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-alerts.rules";

    /// <inheritdoc />
    public async ValueTask<Result<PageResult<MgAlertRuleResponse>>> HandleAsync(PageRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var query = (await TenantScopedQuery.ForAsync<MgAlertRule>(unitOfWork.ConnectionFor(typeof(MgAlertRule)), context).ConfigureAwait(false)).OwnedByCurrentTenantOrPlatform(context);
        if (!string.IsNullOrWhiteSpace(request.Keyword))
        {
            var keyword = request.Keyword.Trim();
            query = query.Where(r => r.Name.Contains(keyword) || r.RuntimeCode.Contains(keyword) || r.RuleKind.Contains(keyword));
        }

        foreach (var filter in request.Filters)
        {
            var value = filter.Value ?? string.Empty;
            var filtered = (filter.Field, filter.Operator) switch
            {
                ("runtimeCode", "eq") => Result.Success(query.Where(r => r.RuntimeCode == value)),
                ("ruleKind", "eq") => Result.Success(query.Where(r => r.RuleKind == value)),
                ("severity", "eq") => Result.Success(query.Where(r => r.Severity == value)),
                ("isEnabled", "eq") when bool.TryParse(value, out var enabled) => Result.Success(query.Where(r => r.IsEnabled == enabled)),
                _ => Error.Validation(MaguireErrors.QueryUnsupported, MaguireMessages.FilterUnsupported, MessageArguments.Of(("field", filter.Field), ("operator", filter.Operator))),
            };
            if (!filtered.TryGetValue(out query))
            {
                return filtered.Error!;
            }
        }

        query = query.OrderBy(r => r.RuntimeCode, OrderByType.Asc).OrderBy(r => r.Name, OrderByType.Asc);
        var total = new RefAsync<int>();
        var rows = await query.ToStablePageAsync(request.Page, total, context.CancellationToken).ConfigureAwait(false);
        return new PageResult<MgAlertRuleResponse>(rows.Select(MgAlertRuleResponse.From).ToList(), total.Value, request.Page);
    }
}

/// <summary>
/// 新建告警规则
/// </summary>
/// <param name="repository">规则仓储</param>
/// <param name="unitOfWork">SqlSugar 工作单元</param>
/// <param name="ids">主键生成器</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.AlertsManage)]
public sealed class CreateMgAlertRule(
    IRepository<MgAlertRule, Guid> repository,
    SqlSugarUnitOfWork unitOfWork,
    IIdGenerator<Guid> ids) : IOperation<CreateMgAlertRuleRequest, MgAlertRuleResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-alerts.create-rule";

    private static readonly HashSet<string> _severities = new(StringComparer.OrdinalIgnoreCase) { "info", "warning", "critical" };

    /// <inheritdoc />
    public async ValueTask<Result<MgAlertRuleResponse>> HandleAsync(CreateMgAlertRuleRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var severity = NormalizeSeverity(request.Severity);
        if (severity is null)
        {
            return Error.Validation(MaguireErrors.ArgumentInvalid, MaguireMessages.ArgumentInvalid, MessageArguments.Of(("field", "severity")));
        }

        var runtimeCode = request.RuntimeCode.Trim();
        var name = request.Name.Trim();
        var exists = await unitOfWork.ConnectionFor(typeof(MgAlertRule))
            .Queryable<MgAlertRule>()
            .Where(r => !r.IsDeleted && r.RuntimeCode == runtimeCode && r.Name == name)
            .AnyAsync(context.CancellationToken)
            .ConfigureAwait(false);
        if (exists)
        {
            return Error.Conflict(MaguireErrors.AlertRuleNameTaken, MaguireMessages.AlertRuleNameTaken, MessageArguments.Of(("name", name)));
        }

        var entity = new MgAlertRule
        {
            Id = ids.NewId(),
            OwnerTenantId = MaguireOwnership.OwnerOf(context),
            RuntimeCode = runtimeCode,
            Name = name,
            RuleKind = request.RuleKind.Trim(),
            Severity = severity,
            WindowMinutes = request.WindowMinutes,
            Threshold = request.Threshold,
            NotificationChannel = string.IsNullOrWhiteSpace(request.NotificationChannel) ? null : request.NotificationChannel.Trim(),
            IsEnabled = request.IsEnabled,
        };

        var added = await repository.AddAsync(entity, context.CancellationToken).ConfigureAwait(false);
        return added.IsFailure ? added.Error! : MgAlertRuleResponse.From(entity);
    }

    /// <summary>
    /// 校验并规范化告警级别
    /// </summary>
    /// <param name="raw">原始告警级别</param>
    /// <returns>规范化级别，非法返回空</returns>
    internal static string? NormalizeSeverity(string? raw)
    {
        var value = string.IsNullOrWhiteSpace(raw) ? "warning" : raw.Trim().ToLowerInvariant();
        return _severities.Contains(value) ? value : null;
    }
}

/// <summary>
/// 更新告警规则配置
/// </summary>
/// <param name="repository">规则仓储</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.AlertsManage)]
public sealed class UpdateMgAlertRule(IRepository<MgAlertRule, Guid> repository) : IOperation<UpdateMgAlertRuleRequest, MgAlertRuleResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-alerts.update-rule";

    /// <inheritdoc />
    public async ValueTask<Result<MgAlertRuleResponse>> HandleAsync(UpdateMgAlertRuleRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var severity = CreateMgAlertRule.NormalizeSeverity(request.Severity);
        if (severity is null)
        {
            return Error.Validation(MaguireErrors.ArgumentInvalid, MaguireMessages.ArgumentInvalid, MessageArguments.Of(("field", "severity")));
        }

        var found = await repository.FindAsync(request.Id, context.CancellationToken).ConfigureAwait(false);
        if (!found.TryGetValue(out var entity) || !MaguireOwnership.IsOwnedBy(entity, context))
        {
            return Error.NotFound(MaguireErrors.AlertRuleNotFound, MaguireMessages.AlertRuleNotFound, MessageArguments.Of(("id", request.Id.ToString())));
        }

        entity.Name = request.Name.Trim();
        entity.RuleKind = request.RuleKind.Trim();
        entity.Severity = severity;
        entity.WindowMinutes = request.WindowMinutes;
        entity.Threshold = request.Threshold;
        entity.NotificationChannel = string.IsNullOrWhiteSpace(request.NotificationChannel) ? null : request.NotificationChannel.Trim();
        entity.IsEnabled = request.IsEnabled;

        var updated = await repository.UpdateAsync(entity, context.CancellationToken).ConfigureAwait(false);
        return updated.IsFailure ? updated.Error! : MgAlertRuleResponse.From(entity);
    }
}

/// <summary>
/// 删除告警规则
/// </summary>
/// <param name="repository">规则仓储</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.AlertsManage)]
public sealed class DeleteMgAlertRule(IRepository<MgAlertRule, Guid> repository) : IOperation<MgAlertRuleIdRequest, MgAlertRuleDeleteResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-alerts.delete-rule";

    /// <inheritdoc />
    public async ValueTask<Result<MgAlertRuleDeleteResponse>> HandleAsync(MgAlertRuleIdRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var found = await repository.FindAsync(request.Id, context.CancellationToken).ConfigureAwait(false);
        if (!found.TryGetValue(out var entity) || !MaguireOwnership.IsOwnedBy(entity, context))
        {
            return Error.NotFound(MaguireErrors.AlertRuleNotFound, MaguireMessages.AlertRuleNotFound, MessageArguments.Of(("id", request.Id.ToString())));
        }

        var removed = await repository.RemoveAsync(entity, context.CancellationToken).ConfigureAwait(false);
        return removed.IsFailure ? removed.Error! : new MgAlertRuleDeleteResponse(entity.Id, true);
    }
}

/// <summary>
/// 分页查询告警触发事件列表
/// </summary>
/// <param name="unitOfWork">SqlSugar 工作单元</param>
[Operation(Id, Stability = Stability.Preview, ReadOnly = true, Expose = Expose.Http, Permission = MaguirePermissions.AlertsRead)]
public sealed class ListMgAlertIncidents(SqlSugarUnitOfWork unitOfWork) : IOperation<PageRequest, PageResult<MgAlertIncidentResponse>>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-alerts.incidents";

    /// <inheritdoc />
    public async ValueTask<Result<PageResult<MgAlertIncidentResponse>>> HandleAsync(PageRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var query = (await TenantScopedQuery.ForAsync<MgAlertIncident>(unitOfWork.ConnectionFor(typeof(MgAlertIncident)), context).ConfigureAwait(false)).OwnedByCurrentTenantOrPlatform(context);
        if (!string.IsNullOrWhiteSpace(request.Keyword))
        {
            var keyword = request.Keyword.Trim();
            query = query.Where(i => i.TargetKey.Contains(keyword) || i.RuntimeCode.Contains(keyword) || (i.Note != null && i.Note.Contains(keyword)));
        }

        foreach (var filter in request.Filters)
        {
            var value = filter.Value ?? string.Empty;
            var filtered = (filter.Field, filter.Operator) switch
            {
                ("runtimeCode", "eq") => Result.Success(query.Where(i => i.RuntimeCode == value)),
                ("status", "eq") => Result.Success(query.Where(i => i.Status == value)),
                ("severity", "eq") => Result.Success(query.Where(i => i.Severity == value)),
                ("ruleId", "eq") when Guid.TryParse(value, out var ruleId) => Result.Success(query.Where(i => i.RuleId == ruleId)),
                _ => Error.Validation(MaguireErrors.QueryUnsupported, MaguireMessages.FilterUnsupported, MessageArguments.Of(("field", filter.Field), ("operator", filter.Operator))),
            };
            if (!filtered.TryGetValue(out query))
            {
                return filtered.Error!;
            }
        }

        query = query.OrderBy(i => i.LastOccurredAtUtc, OrderByType.Desc);
        var total = new RefAsync<int>();
        var rows = await query.ToStablePageAsync(request.Page, total, context.CancellationToken).ConfigureAwait(false);
        return new PageResult<MgAlertIncidentResponse>(rows.Select(MgAlertIncidentResponse.From).ToList(), total.Value, request.Page);
    }
}

/// <summary>
/// 确认告警事件（从 open 流转至 acked）
/// </summary>
/// <param name="repository">事件仓储</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.AlertsManage)]
public sealed class AckMgAlertIncident(IRepository<MgAlertIncident, Guid> repository) : IOperation<MgAlertIncidentActionRequest, MgAlertIncidentResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-alerts.ack";

    /// <inheritdoc />
    public async ValueTask<Result<MgAlertIncidentResponse>> HandleAsync(MgAlertIncidentActionRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var found = await repository.FindAsync(request.IncidentId, context.CancellationToken).ConfigureAwait(false);
        if (!found.TryGetValue(out var entity) || !MaguireOwnership.IsOwnedBy(entity, context))
        {
            return Error.NotFound(MaguireErrors.AlertIncidentNotFound, MaguireMessages.AlertIncidentNotFound, MessageArguments.Of(("id", request.IncidentId.ToString())));
        }

        if (!string.Equals(entity.Status, "open", StringComparison.Ordinal))
        {
            return Error.Conflict(MaguireErrors.AlertIncidentStateInvalid, MaguireMessages.AlertIncidentStateInvalid, MessageArguments.Of(("status", entity.Status)));
        }

        var principal = context.GetSecurity().Principal;
        var actor = principal.IsAuthenticated && !string.IsNullOrWhiteSpace(principal.Id) ? principal.Id : "operator";
        entity.Status = "acked";
        entity.AckedBy = actor;
        if (!string.IsNullOrWhiteSpace(request.Note))
        {
            entity.Note = request.Note.Trim();
        }

        var updated = await repository.UpdateAsync(entity, context.CancellationToken).ConfigureAwait(false);
        return updated.IsFailure ? updated.Error! : MgAlertIncidentResponse.From(entity);
    }
}

/// <summary>
/// 解决并关闭告警事件（流转至 resolved）
/// </summary>
/// <param name="repository">事件仓储</param>
/// <param name="clock">时间源</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.AlertsManage)]
public sealed class ResolveMgAlertIncident(IRepository<MgAlertIncident, Guid> repository, TimeProvider clock) : IOperation<MgAlertIncidentActionRequest, MgAlertIncidentResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-alerts.resolve";

    /// <inheritdoc />
    public async ValueTask<Result<MgAlertIncidentResponse>> HandleAsync(MgAlertIncidentActionRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var found = await repository.FindAsync(request.IncidentId, context.CancellationToken).ConfigureAwait(false);
        if (!found.TryGetValue(out var entity) || !MaguireOwnership.IsOwnedBy(entity, context))
        {
            return Error.NotFound(MaguireErrors.AlertIncidentNotFound, MaguireMessages.AlertIncidentNotFound, MessageArguments.Of(("id", request.IncidentId.ToString())));
        }

        if (string.Equals(entity.Status, "resolved", StringComparison.Ordinal))
        {
            return Error.Conflict(MaguireErrors.AlertIncidentStateInvalid, MaguireMessages.AlertIncidentStateInvalid, MessageArguments.Of(("status", entity.Status)));
        }

        entity.Status = "resolved";
        entity.ResolvedAtUtc = clock.GetUtcNow();
        if (!string.IsNullOrWhiteSpace(request.Note))
        {
            entity.Note = request.Note.Trim();
        }

        var updated = await repository.UpdateAsync(entity, context.CancellationToken).ConfigureAwait(false);
        return updated.IsFailure ? updated.Error! : MgAlertIncidentResponse.From(entity);
    }
}
