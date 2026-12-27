// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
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

namespace XiHan.BasicApp.Maguire.Operations.MgRuntimes;

/// <summary>
/// 分页查询 Maguire 运行时连接列表
/// </summary>
/// <param name="unitOfWork">SqlSugar 工作单元</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.RuntimesRead)]
public sealed class ListMgRuntimes(SqlSugarUnitOfWork unitOfWork) : IOperation<PageRequest, PageResult<MgRuntimeResponse>>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-runtimes.list";

    /// <inheritdoc />
    public async ValueTask<Result<PageResult<MgRuntimeResponse>>> HandleAsync(PageRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var query = (await TenantScopedQuery.ForAsync<MgRuntimeConnection>(unitOfWork.ConnectionFor(typeof(MgRuntimeConnection)), context).ConfigureAwait(false)).OwnedByCurrentTenantOrPlatform(context);
        if (!string.IsNullOrWhiteSpace(request.Keyword))
        {
            var keyword = request.Keyword.Trim();
            query = query.Where(r => r.RuntimeCode.Contains(keyword) || r.Name.Contains(keyword) || r.BaseUrl.Contains(keyword));
        }

        foreach (var filter in request.Filters)
        {
            var value = filter.Value ?? string.Empty;
            var filtered = (filter.Field, filter.Operator) switch
            {
                ("runtimeCode", "eq") => Result.Success(query.Where(r => r.RuntimeCode == value)),
                ("runtimeCode", "contains") => Result.Success(query.Where(r => r.RuntimeCode.Contains(value))),
                ("isEnabled", "eq") when bool.TryParse(value, out var enabled) => Result.Success(query.Where(r => r.IsEnabled == enabled)),
                ("lastHealthState", "eq") => Result.Success(query.Where(r => r.LastHealthState == value)),
                _ => Error.Validation(MaguireErrors.QueryUnsupported, MaguireMessages.FilterUnsupported, MessageArguments.Of(("field", filter.Field), ("operator", filter.Operator))),
            };
            if (!filtered.TryGetValue(out query))
            {
                return filtered.Error!;
            }
        }

        query = query.OrderBy(r => r.RuntimeCode, OrderByType.Asc);
        var total = new RefAsync<int>();
        var rows = await query.ToStablePageAsync(request.Page, total, context.CancellationToken).ConfigureAwait(false);
        return new PageResult<MgRuntimeResponse>(rows.Select(MgRuntimeResponse.From).ToList(), total.Value, request.Page);
    }
}

/// <summary>
/// 新建 Maguire 运行时连接
/// </summary>
/// <param name="repository">运行时仓储</param>
/// <param name="unitOfWork">SqlSugar 工作单元</param>
/// <param name="protector">凭据保护器</param>
/// <param name="ids">主键生成器</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.RuntimesManage)]
public sealed class CreateMgRuntime(
    IRepository<MgRuntimeConnection, Guid> repository,
    SqlSugarUnitOfWork unitOfWork,
    MaguireCredentialProtector protector,
    IIdGenerator<Guid> ids) : IOperation<CreateMgRuntimeRequest, MgRuntimeResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-runtimes.create";

    /// <inheritdoc />
    public async ValueTask<Result<MgRuntimeResponse>> HandleAsync(CreateMgRuntimeRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var validatedUrl = MaguireRuntimeGateway.ValidateBaseUrl(request.BaseUrl);
        if (!validatedUrl.TryGetValue(out var baseUrl))
        {
            return validatedUrl.Error!;
        }

        var code = request.RuntimeCode.Trim();
        var exists = await unitOfWork.ConnectionFor(typeof(MgRuntimeConnection))
            .Queryable<MgRuntimeConnection>()
            .Where(r => !r.IsDeleted && r.RuntimeCode == code)
            .AnyAsync(context.CancellationToken)
            .ConfigureAwait(false);
        if (exists)
        {
            return Error.Conflict(MaguireErrors.RuntimeCodeTaken, MaguireMessages.RuntimeCodeTaken, MessageArguments.Of(("code", code)));
        }

        var authKindResult = ValidateAuthKind(request.AuthKind);
        if (!authKindResult.TryGetValue(out var authKind))
        {
            return authKindResult.Error!;
        }

        var entity = new MgRuntimeConnection
        {
            Id = ids.NewId(),
            OwnerTenantId = MaguireOwnership.OwnerOf(context),
            RuntimeCode = code,
            Name = request.Name.Trim(),
            BaseUrl = baseUrl,
            AuthKind = authKind,
            EncryptedCredential = string.IsNullOrWhiteSpace(request.Credential) ? null : protector.Protect(request.Credential.Trim()),
            IsEnabled = request.IsEnabled,
            LastHealthState = "unknown",
        };

        var added = await repository.AddAsync(entity, context.CancellationToken).ConfigureAwait(false);
        return added.IsFailure ? added.Error! : MgRuntimeResponse.From(entity);
    }

    private static readonly HashSet<string> _supportedAuthKinds = new(StringComparer.Ordinal)
    {
        "none",
        "bearer",
        "apikey",
    };

    /// <summary>
    /// 规范化并校验鉴权类型字符串
    /// </summary>
    /// <param name="authKind">输入鉴权类型</param>
    /// <returns>受支持的小写鉴权类型或校验错误</returns>
    internal static Result<string> ValidateAuthKind(string? authKind)
    {
        var normalized = string.IsNullOrWhiteSpace(authKind) ? "none" : authKind.Trim().ToLowerInvariant();
        if (!_supportedAuthKinds.Contains(normalized))
        {
            return Error.Validation(MaguireErrors.ArgumentInvalid, MaguireMessages.ArgumentInvalid, MessageArguments.Of(("field", "authKind")));
        }

        return normalized;
    }
}

/// <summary>
/// 更新 Maguire 运行时连接
/// </summary>
/// <param name="repository">运行时仓储</param>
/// <param name="protector">凭据保护器</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.RuntimesManage)]
public sealed class UpdateMgRuntime(
    IRepository<MgRuntimeConnection, Guid> repository,
    MaguireCredentialProtector protector) : IOperation<UpdateMgRuntimeRequest, MgRuntimeResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-runtimes.update";

    /// <inheritdoc />
    public async ValueTask<Result<MgRuntimeResponse>> HandleAsync(UpdateMgRuntimeRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var validatedUrl = MaguireRuntimeGateway.ValidateBaseUrl(request.BaseUrl);
        if (!validatedUrl.TryGetValue(out var baseUrl))
        {
            return validatedUrl.Error!;
        }

        var authKindResult = CreateMgRuntime.ValidateAuthKind(request.AuthKind);
        if (!authKindResult.TryGetValue(out var nextAuthKind))
        {
            return authKindResult.Error!;
        }

        var found = await repository.FindAsync(request.Id, context.CancellationToken).ConfigureAwait(false);
        if (!found.TryGetValue(out var entity) || !MaguireOwnership.IsOwnedBy(entity, context))
        {
            return Error.NotFound(MaguireErrors.RuntimeNotFound, MaguireMessages.RuntimeNotFound, MessageArguments.Of(("code", request.Id.ToString())));
        }

        var originChanged = !HasSameOrigin(entity.BaseUrl, baseUrl);
        var authKindChanged = !string.Equals(entity.AuthKind, nextAuthKind, StringComparison.OrdinalIgnoreCase);

        entity.Name = request.Name.Trim();
        entity.BaseUrl = baseUrl;
        entity.AuthKind = nextAuthKind;
        entity.IsEnabled = request.IsEnabled;

        // 显式清除、或变更源站/鉴权方式且未提供新凭据时清空密文，防止凭据泄露至新主机
        if (request.ClearCredential || ((originChanged || authKindChanged) && string.IsNullOrWhiteSpace(request.Credential)))
        {
            entity.EncryptedCredential = null;
        }
        else if (!string.IsNullOrWhiteSpace(request.Credential))
        {
            entity.EncryptedCredential = protector.Protect(request.Credential.Trim());
        }

        var updated = await repository.UpdateAsync(entity, context.CancellationToken).ConfigureAwait(false);
        return updated.IsFailure ? updated.Error! : MgRuntimeResponse.From(entity);
    }

    /// <summary>
    /// 比较两个绝对地址是否属于同一源站
    /// </summary>
    /// <param name="left">原地址</param>
    /// <param name="right">新地址</param>
    /// <returns>协议、主机与端口一致时返回真</returns>
    private static bool HasSameOrigin(string left, string right)
    {
        if (!Uri.TryCreate(left, UriKind.Absolute, out var a) || !Uri.TryCreate(right, UriKind.Absolute, out var b))
        {
            return false;
        }

        return string.Equals(a.Scheme, b.Scheme, StringComparison.OrdinalIgnoreCase)
            && string.Equals(a.Host, b.Host, StringComparison.OrdinalIgnoreCase)
            && a.Port == b.Port;
    }
}

/// <summary>
/// 删除 Maguire 运行时连接
/// </summary>
/// <param name="repository">运行时仓储</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.RuntimesManage)]
public sealed class DeleteMgRuntime(IRepository<MgRuntimeConnection, Guid> repository) : IOperation<MgRuntimeIdRequest, MgRuntimeDeleteResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-runtimes.delete";

    /// <inheritdoc />
    public async ValueTask<Result<MgRuntimeDeleteResponse>> HandleAsync(MgRuntimeIdRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var found = await repository.FindAsync(request.Id, context.CancellationToken).ConfigureAwait(false);
        if (!found.TryGetValue(out var entity) || !MaguireOwnership.IsOwnedBy(entity, context))
        {
            return Error.NotFound(MaguireErrors.RuntimeNotFound, MaguireMessages.RuntimeNotFound, MessageArguments.Of(("code", request.Id.ToString())));
        }

        var removed = await repository.RemoveAsync(entity, context.CancellationToken).ConfigureAwait(false);
        return removed.IsFailure ? removed.Error! : new MgRuntimeDeleteResponse(entity.Id, true);
    }
}

/// <summary>
/// 测试 Maguire 运行时连通性与能力声明
/// </summary>
/// <param name="repository">运行时仓储</param>
/// <param name="gateway">运行时网关</param>
/// <param name="clock">时间源</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.RuntimesManage)]
public sealed class TestMgRuntime(
    IRepository<MgRuntimeConnection, Guid> repository,
    MaguireRuntimeGateway gateway,
    TimeProvider clock) : IOperation<MgRuntimeIdRequest, MgRuntimeTestResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-runtimes.test";

    /// <inheritdoc />
    public async ValueTask<Result<MgRuntimeTestResponse>> HandleAsync(MgRuntimeIdRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var found = await repository.FindAsync(request.Id, context.CancellationToken).ConfigureAwait(false);
        if (!found.TryGetValue(out var entity) || !MaguireOwnership.IsOwnedBy(entity, context))
        {
            return Error.NotFound(MaguireErrors.RuntimeNotFound, MaguireMessages.RuntimeNotFound, MessageArguments.Of(("code", request.Id.ToString())));
        }

        var testedAt = clock.GetUtcNow();
        var capabilities = await gateway.GetAsync(entity, "/v1/capabilities", context.CancellationToken).ConfigureAwait(false);
        var health = await gateway.GetAsync(entity, "/health/ready", context.CancellationToken).ConfigureAwait(false);

        string healthState;
        if (capabilities.IsSuccess && health.IsSuccess)
        {
            healthState = "healthy";
        }
        else if (capabilities.IsSuccess || health.IsSuccess)
        {
            healthState = "degraded";
        }
        else
        {
            healthState = "unreachable";
        }

        var dbEngine = MaguireJsonHelpers.ReadString(capabilities.Payload, "storageProvider", "dbEngine", "databaseEngine", "persistenceProvider")
            ?? MaguireJsonHelpers.ReadString(health.Payload, "storage", "dbEngine", "store");
        var schemaVersion = MaguireJsonHelpers.ReadInt64(capabilities.Payload, "schemaVersion")?.ToString(CultureInfo.InvariantCulture)
            ?? MaguireJsonHelpers.ReadString(capabilities.Payload, "schemaVersion", "protocolVersion", "version");
        var capabilitiesJson = capabilities.Payload?.GetRawText();

        entity.LastHealthState = healthState;
        entity.LastTestedAtUtc = testedAt;
        if (!string.IsNullOrWhiteSpace(dbEngine))
        {
            entity.DbEngine = dbEngine;
        }

        if (!string.IsNullOrWhiteSpace(schemaVersion))
        {
            entity.SchemaVersion = schemaVersion;
        }

        if (!string.IsNullOrWhiteSpace(capabilitiesJson))
        {
            entity.CapabilitiesJson = capabilitiesJson;
        }

        var updated = await repository.UpdateAsync(entity, context.CancellationToken).ConfigureAwait(false);
        if (updated.IsFailure)
        {
            return updated.Error!;
        }

        var coverage = MaguireRuntimeGateway.CombineCoverage([capabilities.Coverage, health.Coverage]);
        var status = capabilities.HttpStatus > 0 ? capabilities.HttpStatus : health.HttpStatus;
        var errorMessage = capabilities.ErrorMessage ?? health.ErrorMessage;

        return new MgRuntimeTestResponse(
            entity.Id,
            entity.RuntimeCode,
            healthState,
            coverage,
            status,
            capabilities.DurationMs + health.DurationMs,
            entity.DbEngine,
            entity.SchemaVersion,
            entity.CapabilitiesJson,
            errorMessage,
            testedAt);
    }
}
