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

namespace XiHan.BasicApp.Maguire.Operations.MgClients;

/// <summary>
/// 分页查询 OpenAPI 客户列表
/// </summary>
/// <param name="unitOfWork">SqlSugar 工作单元</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.ClientsRead)]
public sealed class ListMgApiClients(SqlSugarUnitOfWork unitOfWork) : IOperation<PageRequest, PageResult<MgApiClientResponse>>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-clients.list";

    /// <inheritdoc />
    public async ValueTask<Result<PageResult<MgApiClientResponse>>> HandleAsync(PageRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var query = (await TenantScopedQuery.ForAsync<MgApiClient>(unitOfWork.ConnectionFor(typeof(MgApiClient)), context).ConfigureAwait(false)).OwnedByCurrentTenantOrPlatform(context);
        if (!string.IsNullOrWhiteSpace(request.Keyword))
        {
            var keyword = request.Keyword.Trim();
            query = query.Where(c => c.ClientCode.Contains(keyword) || c.Name.Contains(keyword) || (c.ContactEmail != null && c.ContactEmail.Contains(keyword)));
        }

        foreach (var filter in request.Filters)
        {
            var value = filter.Value ?? string.Empty;
            var filtered = (filter.Field, filter.Operator) switch
            {
                ("clientCode", "eq") => Result.Success(query.Where(c => c.ClientCode == value)),
                ("billingPlan", "eq") => Result.Success(query.Where(c => c.BillingPlan == value)),
                ("isActive", "eq") when bool.TryParse(value, out var active) => Result.Success(query.Where(c => c.IsActive == active)),
                _ => Error.Validation(MaguireErrors.QueryUnsupported, MaguireMessages.FilterUnsupported, MessageArguments.Of(("field", filter.Field), ("operator", filter.Operator))),
            };
            if (!filtered.TryGetValue(out query))
            {
                return filtered.Error!;
            }
        }

        query = query.OrderBy(c => c.ClientCode, OrderByType.Asc);
        var total = new RefAsync<int>();
        var rows = await query.ToStablePageAsync(request.Page, total, context.CancellationToken).ConfigureAwait(false);
        return new PageResult<MgApiClientResponse>(rows.Select(MgApiClientResponse.From).ToList(), total.Value, request.Page);
    }
}

/// <summary>
/// 新建 OpenAPI 客户
/// </summary>
/// <param name="repository">客户仓储</param>
/// <param name="unitOfWork">SqlSugar 工作单元</param>
/// <param name="ids">主键生成器</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.ClientsManage)]
public sealed class CreateMgApiClient(
    IRepository<MgApiClient, Guid> repository,
    SqlSugarUnitOfWork unitOfWork,
    IIdGenerator<Guid> ids) : IOperation<CreateMgApiClientRequest, MgApiClientResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-clients.create";

    /// <inheritdoc />
    public async ValueTask<Result<MgApiClientResponse>> HandleAsync(CreateMgApiClientRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var code = request.ClientCode.Trim();

        var exists = await unitOfWork.ConnectionFor(typeof(MgApiClient))
            .Queryable<MgApiClient>()
            .Where(c => !c.IsDeleted && c.ClientCode == code)
            .AnyAsync(context.CancellationToken)
            .ConfigureAwait(false);
        if (exists)
        {
            return Error.Conflict(MaguireErrors.ClientCodeTaken, MaguireMessages.ClientCodeTaken, MessageArguments.Of(("code", code)));
        }

        var entity = new MgApiClient
        {
            Id = ids.NewId(),
            OwnerTenantId = MaguireOwnership.OwnerOf(context),
            ClientCode = code,
            Name = request.Name.Trim(),
            ContactEmail = string.IsNullOrWhiteSpace(request.ContactEmail) ? null : request.ContactEmail.Trim(),
            BillingPlan = string.IsNullOrWhiteSpace(request.BillingPlan) ? "standard" : request.BillingPlan.Trim(),
            IsActive = request.IsActive,
            Notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim(),
        };

        var added = await repository.AddAsync(entity, context.CancellationToken).ConfigureAwait(false);
        return added.IsFailure ? added.Error! : MgApiClientResponse.From(entity);
    }
}

/// <summary>
/// 更新 OpenAPI 客户信息
/// </summary>
/// <param name="repository">客户仓储</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.ClientsManage)]
public sealed class UpdateMgApiClient(IRepository<MgApiClient, Guid> repository) : IOperation<UpdateMgApiClientRequest, MgApiClientResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-clients.update";

    /// <inheritdoc />
    public async ValueTask<Result<MgApiClientResponse>> HandleAsync(UpdateMgApiClientRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var found = await repository.FindAsync(request.Id, context.CancellationToken).ConfigureAwait(false);
        if (!found.TryGetValue(out var entity) || !MaguireOwnership.IsOwnedBy(entity, context))
        {
            return Error.NotFound(MaguireErrors.ClientNotFound, MaguireMessages.ClientNotFound, MessageArguments.Of(("id", request.Id.ToString())));
        }

        entity.Name = request.Name.Trim();
        entity.ContactEmail = string.IsNullOrWhiteSpace(request.ContactEmail) ? null : request.ContactEmail.Trim();
        entity.BillingPlan = string.IsNullOrWhiteSpace(request.BillingPlan) ? "standard" : request.BillingPlan.Trim();
        entity.IsActive = request.IsActive;
        entity.Notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim();

        var updated = await repository.UpdateAsync(entity, context.CancellationToken).ConfigureAwait(false);
        return updated.IsFailure ? updated.Error! : MgApiClientResponse.From(entity);
    }
}

/// <summary>
/// 查询客户下属应用列表
/// </summary>
/// <param name="unitOfWork">SqlSugar 工作单元</param>
[Operation(Id, Stability = Stability.Preview, ReadOnly = true, Expose = Expose.Http, Permission = MaguirePermissions.ClientsRead)]
public sealed class ListMgApiApps(SqlSugarUnitOfWork unitOfWork) : IOperation<MgApiAppsListRequest, MgApiAppsListResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-clients.apps";

    /// <inheritdoc />
    public async ValueTask<Result<MgApiAppsListResponse>> HandleAsync(MgApiAppsListRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var query = (await TenantScopedQuery.ForAsync<MgApiApplication>(unitOfWork.ConnectionFor(typeof(MgApiApplication)), context).ConfigureAwait(false)).OwnedByCurrentTenantOrPlatform(context);
        if (request.ClientId is { } clientId)
        {
            query = query.Where(a => a.ClientId == clientId);
        }

        if (!string.IsNullOrWhiteSpace(request.RuntimeCode))
        {
            var rt = request.RuntimeCode.Trim();
            query = query.Where(a => a.RuntimeCode == rt);
        }

        var rows = await query.OrderBy(a => a.AppCode, OrderByType.Asc).ToListAsync(context.CancellationToken).ConfigureAwait(false);
        return new MgApiAppsListResponse(rows.Select(MgApiAppResponse.From).ToList());
    }
}

/// <summary>
/// 新建客户应用
/// </summary>
/// <param name="clients">客户仓储</param>
/// <param name="apps">应用仓储</param>
/// <param name="unitOfWork">SqlSugar 工作单元</param>
/// <param name="ids">主键生成器</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.ClientsManage)]
public sealed class CreateMgApiApp(
    IRepository<MgApiClient, Guid> clients,
    IRepository<MgApiApplication, Guid> apps,
    SqlSugarUnitOfWork unitOfWork,
    IIdGenerator<Guid> ids) : IOperation<CreateMgApiAppRequest, MgApiAppResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-clients.create-app";

    /// <inheritdoc />
    public async ValueTask<Result<MgApiAppResponse>> HandleAsync(CreateMgApiAppRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var ct = context.CancellationToken;

        var foundClient = await clients.FindAsync(request.ClientId, ct).ConfigureAwait(false);
        if (!foundClient.TryGetValue(out var client) || !MaguireOwnership.IsOwnedBy(client, context))
        {
            return Error.NotFound(MaguireErrors.ClientNotFound, MaguireMessages.ClientNotFound, MessageArguments.Of(("id", request.ClientId.ToString())));
        }

        if (!string.IsNullOrWhiteSpace(request.CallbackWebhookUrl))
        {
            var validUrl = MaguireRuntimeGateway.ValidateBaseUrl(request.CallbackWebhookUrl);
            if (validUrl.IsFailure)
            {
                return validUrl.Error!;
            }
        }

        var appCode = request.AppCode.Trim();
        var exists = await unitOfWork.ConnectionFor(typeof(MgApiApplication))
            .Queryable<MgApiApplication>()
            .Where(a => !a.IsDeleted && a.ClientId == request.ClientId && a.AppCode == appCode)
            .AnyAsync(ct)
            .ConfigureAwait(false);
        if (exists)
        {
            return Error.Conflict(MaguireErrors.AppCodeTaken, MaguireMessages.AppCodeTaken, MessageArguments.Of(("code", appCode)));
        }

        var entity = new MgApiApplication
        {
            Id = ids.NewId(),
            OwnerTenantId = MaguireOwnership.OwnerOf(context),
            ClientId = request.ClientId,
            AppCode = appCode,
            Name = request.Name.Trim(),
            RuntimeCode = request.RuntimeCode.Trim(),
            TargetTenantId = string.IsNullOrWhiteSpace(request.TargetTenantId) ? "default" : request.TargetTenantId.Trim(),
            CallbackWebhookUrl = string.IsNullOrWhiteSpace(request.CallbackWebhookUrl) ? null : request.CallbackWebhookUrl.Trim(),
            IsActive = request.IsActive,
        };

        var added = await apps.AddAsync(entity, ct).ConfigureAwait(false);
        return added.IsFailure ? added.Error! : MgApiAppResponse.From(entity);
    }
}

/// <summary>
/// 更新客户应用配置
/// </summary>
/// <param name="apps">应用仓储</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.ClientsManage)]
public sealed class UpdateMgApiApp(IRepository<MgApiApplication, Guid> apps) : IOperation<UpdateMgApiAppRequest, MgApiAppResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-clients.update-app";

    /// <inheritdoc />
    public async ValueTask<Result<MgApiAppResponse>> HandleAsync(UpdateMgApiAppRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        if (!string.IsNullOrWhiteSpace(request.CallbackWebhookUrl))
        {
            var validUrl = MaguireRuntimeGateway.ValidateBaseUrl(request.CallbackWebhookUrl);
            if (validUrl.IsFailure)
            {
                return validUrl.Error!;
            }
        }

        var found = await apps.FindAsync(request.Id, context.CancellationToken).ConfigureAwait(false);
        if (!found.TryGetValue(out var entity) || !MaguireOwnership.IsOwnedBy(entity, context))
        {
            return Error.NotFound(MaguireErrors.ApplicationNotFound, MaguireMessages.ApplicationNotFound, MessageArguments.Of(("id", request.Id.ToString())));
        }

        entity.Name = request.Name.Trim();
        entity.RuntimeCode = request.RuntimeCode.Trim();
        entity.TargetTenantId = string.IsNullOrWhiteSpace(request.TargetTenantId) ? "default" : request.TargetTenantId.Trim();
        entity.CallbackWebhookUrl = string.IsNullOrWhiteSpace(request.CallbackWebhookUrl) ? null : request.CallbackWebhookUrl.Trim();
        entity.IsActive = request.IsActive;

        var updated = await apps.UpdateAsync(entity, context.CancellationToken).ConfigureAwait(false);
        return updated.IsFailure ? updated.Error! : MgApiAppResponse.From(entity);
    }
}

/// <summary>
/// 查询客户应用 API 密钥列表（脱敏）
/// </summary>
/// <param name="unitOfWork">SqlSugar 工作单元</param>
/// <param name="clock">时间源</param>
[Operation(Id, Stability = Stability.Preview, ReadOnly = true, Expose = Expose.Http, Permission = MaguirePermissions.ClientsRead)]
public sealed class ListMgApiKeys(SqlSugarUnitOfWork unitOfWork, TimeProvider clock) : IOperation<MgApiKeysListRequest, MgApiKeysListResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-clients.keys";

    /// <inheritdoc />
    public async ValueTask<Result<MgApiKeysListResponse>> HandleAsync(MgApiKeysListRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var query = (await TenantScopedQuery.ForAsync<MgApiKey>(unitOfWork.ConnectionFor(typeof(MgApiKey)), context).ConfigureAwait(false)).OwnedByCurrentTenantOrPlatform(context);
        if (request.AppId is { } appId)
        {
            query = query.Where(k => k.AppId == appId);
        }

        if (!request.IncludeRevoked)
        {
            query = query.Where(k => k.RevokedAtUtc == null);
        }

        var rows = await query.OrderBy(k => k.CreatedAt, OrderByType.Desc).ToListAsync(context.CancellationToken).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        return new MgApiKeysListResponse(rows.Select(k => MgApiKeyResponse.From(k, now)).ToList());
    }
}

/// <summary>
/// 为客户应用签发新的 API 密钥（明文仅返回一次）
/// </summary>
/// <param name="apps">应用仓储</param>
/// <param name="keys">密钥仓储</param>
/// <param name="ids">主键生成器</param>
/// <param name="clock">时间源</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.ClientsManage)]
public sealed class CreateMgApiKey(
    IRepository<MgApiApplication, Guid> apps,
    IRepository<MgApiKey, Guid> keys,
    IIdGenerator<Guid> ids,
    TimeProvider clock) : IOperation<CreateMgApiKeyRequest, MgApiKeyIssuedResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-clients.create-key";

    /// <inheritdoc />
    public async ValueTask<Result<MgApiKeyIssuedResponse>> HandleAsync(CreateMgApiKeyRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var ct = context.CancellationToken;

        var foundApp = await apps.FindAsync(request.AppId, ct).ConfigureAwait(false);
        if (!foundApp.TryGetValue(out var app) || !MaguireOwnership.IsOwnedBy(app, context))
        {
            return Error.NotFound(MaguireErrors.ApplicationNotFound, MaguireMessages.ApplicationNotFound, MessageArguments.Of(("id", request.AppId.ToString())));
        }

        var now = clock.GetUtcNow();
        var (plaintext, prefix, hash) = MaguireJsonHelpers.GenerateApiKey();
        var entity = new MgApiKey
        {
            Id = ids.NewId(),
            OwnerTenantId = MaguireOwnership.OwnerOf(context),
            AppId = request.AppId,
            Name = request.Name.Trim(),
            KeyPrefix = prefix,
            KeyHash = hash,
            ExpiresAtUtc = request.ExpiresInDays is { } days ? now.AddDays(days) : null,
        };

        var added = await keys.AddAsync(entity, ct).ConfigureAwait(false);
        return added.IsFailure ? added.Error! : new MgApiKeyIssuedResponse(MgApiKeyResponse.From(entity, now), plaintext);
    }
}

/// <summary>
/// 原子轮换 API 密钥：即时吊销旧密钥并签发继承来源的新密钥
/// </summary>
/// <param name="keys">密钥仓储</param>
/// <param name="ids">主键生成器</param>
/// <param name="clock">时间源</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.ClientsManage)]
public sealed class RotateMgApiKey(
    IRepository<MgApiKey, Guid> keys,
    IIdGenerator<Guid> ids,
    TimeProvider clock) : IOperation<RotateMgApiKeyRequest, MgApiKeyIssuedResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-clients.rotate-key";

    /// <inheritdoc />
    public async ValueTask<Result<MgApiKeyIssuedResponse>> HandleAsync(RotateMgApiKeyRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var ct = context.CancellationToken;

        var found = await keys.FindAsync(request.KeyId, ct).ConfigureAwait(false);
        if (!found.TryGetValue(out var previous) || !MaguireOwnership.IsOwnedBy(previous, context))
        {
            return Error.NotFound(MaguireErrors.ApiKeyNotFound, MaguireMessages.ApiKeyNotFound, MessageArguments.Of(("id", request.KeyId.ToString())));
        }

        if (previous.RevokedAtUtc is not null)
        {
            return Error.Conflict(MaguireErrors.ApiKeyRevoked, MaguireMessages.ApiKeyRevoked, MessageArguments.Of(("prefix", previous.KeyPrefix)));
        }

        var now = clock.GetUtcNow();
        previous.RevokedAtUtc = now;
        var revoked = await keys.UpdateAsync(previous, ct).ConfigureAwait(false);
        if (revoked.IsFailure)
        {
            return revoked.Error!;
        }

        var (plaintext, prefix, hash) = MaguireJsonHelpers.GenerateApiKey();
        var replacement = new MgApiKey
        {
            Id = ids.NewId(),
            OwnerTenantId = previous.OwnerTenantId,
            AppId = previous.AppId,
            Name = string.IsNullOrWhiteSpace(request.NewName) ? previous.Name : request.NewName.Trim(),
            KeyPrefix = prefix,
            KeyHash = hash,
            ExpiresAtUtc = request.ExpiresInDays is { } days ? now.AddDays(days) : previous.ExpiresAtUtc,
            RotatedFromKeyId = previous.Id,
        };

        var added = await keys.AddAsync(replacement, ct).ConfigureAwait(false);
        return added.IsFailure ? added.Error! : new MgApiKeyIssuedResponse(MgApiKeyResponse.From(replacement, now), plaintext);
    }
}

/// <summary>
/// 立即吊销指定的 API 密钥
/// </summary>
/// <param name="keys">密钥仓储</param>
/// <param name="clock">时间源</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.ClientsManage)]
public sealed class RevokeMgApiKey(IRepository<MgApiKey, Guid> keys, TimeProvider clock) : IOperation<MgApiKeyIdRequest, MgApiKeyResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-clients.revoke-key";

    /// <inheritdoc />
    public async ValueTask<Result<MgApiKeyResponse>> HandleAsync(MgApiKeyIdRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var ct = context.CancellationToken;

        var found = await keys.FindAsync(request.KeyId, ct).ConfigureAwait(false);
        if (!found.TryGetValue(out var entity) || !MaguireOwnership.IsOwnedBy(entity, context))
        {
            return Error.NotFound(MaguireErrors.ApiKeyNotFound, MaguireMessages.ApiKeyNotFound, MessageArguments.Of(("id", request.KeyId.ToString())));
        }

        if (entity.RevokedAtUtc is not null)
        {
            return Error.Conflict(MaguireErrors.ApiKeyRevoked, MaguireMessages.ApiKeyRevoked, MessageArguments.Of(("prefix", entity.KeyPrefix)));
        }

        var now = clock.GetUtcNow();
        entity.RevokedAtUtc = now;
        var updated = await keys.UpdateAsync(entity, ct).ConfigureAwait(false);
        return updated.IsFailure ? updated.Error! : MgApiKeyResponse.From(entity, now);
    }
}

/// <summary>
/// 查询应用与数据服务的授权配额列表
/// </summary>
/// <param name="unitOfWork">SqlSugar 工作单元</param>
[Operation(Id, Stability = Stability.Preview, ReadOnly = true, Expose = Expose.Http, Permission = MaguirePermissions.ClientsRead)]
public sealed class ListMgApiGrants(SqlSugarUnitOfWork unitOfWork) : IOperation<MgApiGrantsListRequest, MgApiGrantsListResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-clients.grants";

    /// <inheritdoc />
    public async ValueTask<Result<MgApiGrantsListResponse>> HandleAsync(MgApiGrantsListRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var query = (await TenantScopedQuery.ForAsync<MgApiGrant>(unitOfWork.ConnectionFor(typeof(MgApiGrant)), context).ConfigureAwait(false)).OwnedByCurrentTenantOrPlatform(context);
        if (request.AppId is { } appId)
        {
            query = query.Where(g => g.AppId == appId);
        }

        if (request.ServiceBindingId is { } bindingId)
        {
            query = query.Where(g => g.ServiceBindingId == bindingId);
        }

        var rows = await query.OrderBy(g => g.CreatedAt, OrderByType.Desc).ToListAsync(context.CancellationToken).ConfigureAwait(false);
        return new MgApiGrantsListResponse(rows.Select(MgApiGrantResponse.From).ToList());
    }
}

/// <summary>
/// 创建或更新应用对数据服务的配额授权策略
/// </summary>
/// <param name="apps">应用仓储</param>
/// <param name="bindings">服务绑定仓储</param>
/// <param name="grants">授权仓储</param>
/// <param name="unitOfWork">SqlSugar 工作单元</param>
/// <param name="ids">主键生成器</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.ClientsManage)]
public sealed class UpsertMgApiGrant(
    IRepository<MgApiApplication, Guid> apps,
    IRepository<MgServiceBinding, Guid> bindings,
    IRepository<MgApiGrant, Guid> grants,
    SqlSugarUnitOfWork unitOfWork,
    IIdGenerator<Guid> ids) : IOperation<UpsertMgApiGrantRequest, MgApiGrantResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-clients.upsert-grant";

    /// <inheritdoc />
    public async ValueTask<Result<MgApiGrantResponse>> HandleAsync(UpsertMgApiGrantRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var ct = context.CancellationToken;

        var tenants = MaguireJsonHelpers.EnsureValidJson(request.AllowedTenantsJson, "allowedTenantsJson", JsonValueKind.Array);
        if (!tenants.TryGetValue(out var normalizedTenants))
        {
            return tenants.Error!;
        }

        var foundApp = await apps.FindAsync(request.AppId, ct).ConfigureAwait(false);
        if (!foundApp.TryGetValue(out var app) || !MaguireOwnership.IsOwnedBy(app, context))
        {
            return Error.NotFound(MaguireErrors.ApplicationNotFound, MaguireMessages.ApplicationNotFound, MessageArguments.Of(("id", request.AppId.ToString())));
        }

        var foundBinding = await bindings.FindAsync(request.ServiceBindingId, ct).ConfigureAwait(false);
        if (!foundBinding.TryGetValue(out var binding) || !MaguireOwnership.CanRead(binding, context))
        {
            return Error.NotFound(MaguireErrors.ServiceBindingNotFound, MaguireMessages.ServiceBindingNotFound, MessageArguments.Of(("id", request.ServiceBindingId.ToString())));
        }

        var existing = await unitOfWork.ConnectionFor(typeof(MgApiGrant))
            .Queryable<MgApiGrant>()
            .Where(g => !g.IsDeleted && g.AppId == request.AppId && g.ServiceBindingId == request.ServiceBindingId)
            .FirstAsync(ct)
            .ConfigureAwait(false);

        if (existing is not null)
        {
            if (!MaguireOwnership.IsOwnedBy(existing, context))
            {
                return Error.NotFound(MaguireErrors.ApplicationNotFound, MaguireMessages.ApplicationNotFound, MessageArguments.Of(("id", request.AppId.ToString())));
            }

            existing.RpmLimit = request.RpmLimit;
            existing.DailyQuota = request.DailyQuota;
            existing.MonthlyQuota = request.MonthlyQuota;
            existing.QuotaTimeZone = string.IsNullOrWhiteSpace(request.QuotaTimeZone) ? "UTC" : request.QuotaTimeZone.Trim();
            existing.BillOnFailure = request.BillOnFailure;
            existing.AllowedTenantsJson = normalizedTenants;
            existing.IsEnabled = request.IsEnabled;

            var updated = await grants.UpdateAsync(existing, ct).ConfigureAwait(false);
            return updated.IsFailure ? updated.Error! : MgApiGrantResponse.From(existing);
        }

        var created = new MgApiGrant
        {
            Id = ids.NewId(),
            OwnerTenantId = MaguireOwnership.OwnerOf(context),
            AppId = request.AppId,
            ServiceBindingId = request.ServiceBindingId,
            RpmLimit = request.RpmLimit,
            DailyQuota = request.DailyQuota,
            MonthlyQuota = request.MonthlyQuota,
            QuotaTimeZone = string.IsNullOrWhiteSpace(request.QuotaTimeZone) ? "UTC" : request.QuotaTimeZone.Trim(),
            BillOnFailure = request.BillOnFailure,
            AllowedTenantsJson = normalizedTenants,
            IsEnabled = request.IsEnabled,
        };

        var added = await grants.AddAsync(created, ct).ConfigureAwait(false);
        return added.IsFailure ? added.Error! : MgApiGrantResponse.From(created);
    }
}
