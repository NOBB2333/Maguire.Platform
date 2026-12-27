// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using SqlSugar;
using XiHan.BasicApp.Contracts.Paging;
using XiHan.BasicApp.Maguire.Domain.Entities;
using XiHan.BasicApp.Maguire.Infrastructure;
using XiHan.BasicApp.Runtime.Queries;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Persistence.Abstractions.Identifiers;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Persistence.SqlSugar;
using XiHan.Framework.Primitives;

namespace XiHan.BasicApp.Maguire.Operations.MgDatasources;

/// <summary>
/// 分页查询数据源与白名单策略列表
/// </summary>
/// <param name="unitOfWork">SqlSugar 工作单元</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.DatasourcesRead)]
public sealed class ListMgDataSources(SqlSugarUnitOfWork unitOfWork) : IOperation<PageRequest, PageResult<MgDataSourceResponse>>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-datasources.list";

    /// <inheritdoc />
    public async ValueTask<Result<PageResult<MgDataSourceResponse>>> HandleAsync(PageRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var query = (await TenantScopedQuery.ForAsync<MgDataSource>(unitOfWork.ConnectionFor(typeof(MgDataSource)), context).ConfigureAwait(false)).OwnedByCurrentTenantOrPlatform(context);
        if (!string.IsNullOrWhiteSpace(request.Keyword))
        {
            var keyword = request.Keyword.Trim();
            query = query.Where(d => d.SourceCode.Contains(keyword) || d.Name.Contains(keyword) || d.RuntimeCode.Contains(keyword));
        }

        foreach (var filter in request.Filters)
        {
            var value = filter.Value ?? string.Empty;
            var filtered = (filter.Field, filter.Operator) switch
            {
                ("runtimeCode", "eq") => Result.Success(query.Where(d => d.RuntimeCode == value)),
                ("sourceCode", "eq") => Result.Success(query.Where(d => d.SourceCode == value)),
                ("isActive", "eq") when bool.TryParse(value, out var active) => Result.Success(query.Where(d => d.IsActive == active)),
                _ => Error.Validation(MaguireErrors.QueryUnsupported, MaguireMessages.FilterUnsupported, MessageArguments.Of(("field", filter.Field), ("operator", filter.Operator))),
            };
            if (!filtered.TryGetValue(out query))
            {
                return filtered.Error!;
            }
        }

        query = query.OrderBy(d => d.RuntimeCode, OrderByType.Asc).OrderBy(d => d.SourceCode, OrderByType.Asc);
        var total = new RefAsync<int>();
        var rows = await query.ToStablePageAsync(request.Page, total, context.CancellationToken).ConfigureAwait(false);
        return new PageResult<MgDataSourceResponse>(rows.Select(MgDataSourceResponse.From).ToList(), total.Value, request.Page);
    }
}

/// <summary>
/// 新建数据源与域名白名单策略
/// </summary>
/// <param name="repository">数据源仓储</param>
/// <param name="unitOfWork">SqlSugar 工作单元</param>
/// <param name="ids">主键生成器</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.DatasourcesManage)]
public sealed class CreateMgDataSource(
    IRepository<MgDataSource, Guid> repository,
    SqlSugarUnitOfWork unitOfWork,
    IIdGenerator<Guid> ids) : IOperation<CreateMgDataSourceRequest, MgDataSourceResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-datasources.create";

    /// <inheritdoc />
    public async ValueTask<Result<MgDataSourceResponse>> HandleAsync(CreateMgDataSourceRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var domains = MaguireJsonHelpers.EnsureValidJson(request.AllowedDomainsJson, "allowedDomainsJson", JsonValueKind.Array);
        if (!domains.TryGetValue(out var normalizedDomains))
        {
            return domains.Error!;
        }

        var runtimeCode = request.RuntimeCode.Trim();
        var sourceCode = request.SourceCode.Trim();
        var exists = await unitOfWork.ConnectionFor(typeof(MgDataSource))
            .Queryable<MgDataSource>()
            .Where(d => !d.IsDeleted && d.RuntimeCode == runtimeCode && d.SourceCode == sourceCode)
            .AnyAsync(context.CancellationToken)
            .ConfigureAwait(false);
        if (exists)
        {
            return Error.Conflict(MaguireErrors.DataSourceCodeTaken, MaguireMessages.DataSourceCodeTaken, MessageArguments.Of(("code", sourceCode)));
        }

        var entity = new MgDataSource
        {
            Id = ids.NewId(),
            OwnerTenantId = MaguireOwnership.OwnerOf(context),
            RuntimeCode = runtimeCode,
            SourceCode = sourceCode,
            Name = request.Name.Trim(),
            AllowedDomainsJson = normalizedDomains,
            SecretRef = string.IsNullOrWhiteSpace(request.SecretRef) ? null : request.SecretRef.Trim(),
            MaxConcurrency = request.MaxConcurrency,
            PolicyRevision = 1,
            IsActive = request.IsActive,
        };

        var added = await repository.AddAsync(entity, context.CancellationToken).ConfigureAwait(false);
        return added.IsFailure ? added.Error! : MgDataSourceResponse.From(entity);
    }
}

/// <summary>
/// 更新数据源策略并递增策略修订版本号
/// </summary>
/// <param name="repository">数据源仓储</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.DatasourcesManage)]
public sealed class UpdateMgDataSource(IRepository<MgDataSource, Guid> repository) : IOperation<UpdateMgDataSourceRequest, MgDataSourceResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-datasources.update";

    /// <inheritdoc />
    public async ValueTask<Result<MgDataSourceResponse>> HandleAsync(UpdateMgDataSourceRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var domains = MaguireJsonHelpers.EnsureValidJson(request.AllowedDomainsJson, "allowedDomainsJson", JsonValueKind.Array);
        if (!domains.TryGetValue(out var normalizedDomains))
        {
            return domains.Error!;
        }

        var found = await repository.FindAsync(request.Id, context.CancellationToken).ConfigureAwait(false);
        if (!found.TryGetValue(out var entity) || !MaguireOwnership.IsOwnedBy(entity, context))
        {
            return Error.NotFound(MaguireErrors.DataSourceNotFound, MaguireMessages.DataSourceNotFound, MessageArguments.Of(("id", request.Id.ToString())));
        }

        entity.Name = request.Name.Trim();
        entity.AllowedDomainsJson = normalizedDomains;
        entity.SecretRef = string.IsNullOrWhiteSpace(request.SecretRef) ? null : request.SecretRef.Trim();
        entity.MaxConcurrency = request.MaxConcurrency;
        entity.PolicyRevision++;
        entity.IsActive = request.IsActive;

        var updated = await repository.UpdateAsync(entity, context.CancellationToken).ConfigureAwait(false);
        return updated.IsFailure ? updated.Error! : MgDataSourceResponse.From(entity);
    }
}

/// <summary>
/// 删除数据源配置
/// </summary>
/// <param name="repository">数据源仓储</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.DatasourcesManage)]
public sealed class DeleteMgDataSource(IRepository<MgDataSource, Guid> repository) : IOperation<MgDataSourceIdRequest, MgDataSourceDeleteResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-datasources.delete";

    /// <inheritdoc />
    public async ValueTask<Result<MgDataSourceDeleteResponse>> HandleAsync(MgDataSourceIdRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var found = await repository.FindAsync(request.Id, context.CancellationToken).ConfigureAwait(false);
        if (!found.TryGetValue(out var entity) || !MaguireOwnership.IsOwnedBy(entity, context))
        {
            return Error.NotFound(MaguireErrors.DataSourceNotFound, MaguireMessages.DataSourceNotFound, MessageArguments.Of(("id", request.Id.ToString())));
        }

        var removed = await repository.RemoveAsync(entity, context.CancellationToken).ConfigureAwait(false);
        return removed.IsFailure ? removed.Error! : new MgDataSourceDeleteResponse(entity.Id, true);
    }
}
