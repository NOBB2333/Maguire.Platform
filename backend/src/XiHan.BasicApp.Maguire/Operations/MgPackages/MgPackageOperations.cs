// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using System.Text.Json.Nodes;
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

namespace XiHan.BasicApp.Maguire.Operations.MgPackages;

/// <summary>
/// 分页查询已登记的爬虫包版本列表
/// </summary>
/// <param name="unitOfWork">SqlSugar 工作单元</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.PackagesRead)]
public sealed class ListMgPackages(SqlSugarUnitOfWork unitOfWork) : IOperation<PageRequest, PageResult<MgSpiderPackageResponse>>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-packages.list";

    /// <inheritdoc />
    public async ValueTask<Result<PageResult<MgSpiderPackageResponse>>> HandleAsync(PageRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var query = (await TenantScopedQuery.ForAsync<MgSpiderPackage>(unitOfWork.ConnectionFor(typeof(MgSpiderPackage)), context).ConfigureAwait(false)).OwnedByCurrentTenantOrPlatform(context);
        if (!string.IsNullOrWhiteSpace(request.Keyword))
        {
            var keyword = request.Keyword.Trim();
            query = query.Where(p => p.PackageCode.Contains(keyword) || p.Version.Contains(keyword) || p.EntryAssembly.Contains(keyword));
        }

        foreach (var filter in request.Filters)
        {
            var value = filter.Value ?? string.Empty;
            var filtered = (filter.Field, filter.Operator) switch
            {
                ("runtimeCode", "eq") => Result.Success(query.Where(p => p.RuntimeCode == value)),
                ("packageCode", "eq") => Result.Success(query.Where(p => p.PackageCode == value)),
                ("lifecycleState", "eq") => Result.Success(query.Where(p => p.LifecycleState == value)),
                ("isDefaultActive", "eq") when bool.TryParse(value, out var active) => Result.Success(query.Where(p => p.IsDefaultActive == active)),
                _ => Error.Validation(MaguireErrors.QueryUnsupported, MaguireMessages.FilterUnsupported, MessageArguments.Of(("field", filter.Field), ("operator", filter.Operator))),
            };
            if (!filtered.TryGetValue(out query))
            {
                return filtered.Error!;
            }
        }

        query = query.OrderBy(p => p.CreatedAt, OrderByType.Desc);
        var total = new RefAsync<int>();
        var rows = await query.ToStablePageAsync(request.Page, total, context.CancellationToken).ConfigureAwait(false);
        return new PageResult<MgSpiderPackageResponse>(rows.Select(MgSpiderPackageResponse.From).ToList(), total.Value, request.Page);
    }
}

/// <summary>
/// 查询集群插件分布矩阵与控制平面台账
/// </summary>
/// <param name="gateway">运行时网关</param>
/// <param name="unitOfWork">SqlSugar 工作单元</param>
[Operation(Id, Stability = Stability.Preview, ReadOnly = true, Expose = Expose.Http, Permission = MaguirePermissions.PackagesRead)]
public sealed class GetMgPackageMatrix(MaguireRuntimeGateway gateway, SqlSugarUnitOfWork unitOfWork) : IOperation<MgPackageMatrixRequest, MgPackageMatrixResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-packages.matrix";

    /// <inheritdoc />
    public async ValueTask<Result<MgPackageMatrixResponse>> HandleAsync(MgPackageMatrixRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var ct = context.CancellationToken;

        var matrixResp = await gateway.QueryRuntimeAsync(request.RuntimeCode, "/v1/cluster/plugins/matrix", ct, ownerTenantId: MaguireOwnership.OwnerOf(context)).ConfigureAwait(false);

        var query = (await TenantScopedQuery.ForAsync<MgSpiderPackage>(unitOfWork.ConnectionFor(typeof(MgSpiderPackage)), context).ConfigureAwait(false)).OwnedByCurrentTenantOrPlatform(context);
        if (!string.IsNullOrWhiteSpace(request.RuntimeCode))
        {
            var code = request.RuntimeCode.Trim();
            query = query.Where(p => p.RuntimeCode == code);
        }

        var localPackages = await query.OrderByDescending(p => p.CreatedAt).Take(200).ToListAsync(ct).ConfigureAwait(false);
        return new MgPackageMatrixResponse(
            matrixResp.RuntimeCode,
            matrixResp.Coverage,
            matrixResp.SampledAtUtc,
            matrixResp.Payload,
            localPackages.Select(MgSpiderPackageResponse.From).ToList(),
            matrixResp.ErrorMessage);
    }
}

/// <summary>
/// 登记爬虫包版本并可选推送至运行时
/// </summary>
/// <param name="repository">爬虫包仓储</param>
/// <param name="unitOfWork">SqlSugar 工作单元</param>
/// <param name="gateway">运行时网关</param>
/// <param name="ids">主键生成器</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.PackagesManage)]
public sealed class RegisterMgPackage(
    IRepository<MgSpiderPackage, Guid> repository,
    SqlSugarUnitOfWork unitOfWork,
    MaguireRuntimeGateway gateway,
    IIdGenerator<Guid> ids) : IOperation<RegisterMgPackageRequest, MgSpiderPackageResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-packages.register";

    /// <inheritdoc />
    public async ValueTask<Result<MgSpiderPackageResponse>> HandleAsync(RegisterMgPackageRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var spidersJson = MaguireJsonHelpers.EnsureValidJson(request.SpiderIdsJson, "spiderIdsJson", JsonValueKind.Array);
        if (!spidersJson.TryGetValue(out var normalizedSpiders))
        {
            return spidersJson.Error!;
        }

        var runtimeCode = request.RuntimeCode.Trim();
        var packageCode = request.PackageCode.Trim();
        var version = request.Version.Trim();

        var exists = await unitOfWork.ConnectionFor(typeof(MgSpiderPackage))
            .Queryable<MgSpiderPackage>()
            .Where(p => !p.IsDeleted && p.RuntimeCode == runtimeCode && p.PackageCode == packageCode && p.Version == version)
            .AnyAsync(context.CancellationToken)
            .ConfigureAwait(false);
        if (exists)
        {
            return Error.Conflict(
                MaguireErrors.PackageVersionTaken,
                MaguireMessages.PackageVersionTaken,
                MessageArguments.Of(("package", packageCode), ("version", version)));
        }

        if (request.PushToRuntime)
        {
            if (string.IsNullOrWhiteSpace(request.ArtifactPath))
            {
                return Error.Validation(MaguireErrors.ArgumentInvalid, MaguireMessages.ArgumentInvalid, MessageArguments.Of(("field", "artifactPath")));
            }

            // 按运行时 InstallSpiderRequest 精确契约仅发送 sourcePath 与 activate
            var body = new JsonObject
            {
                ["sourcePath"] = request.ArtifactPath.Trim(),
                ["activate"] = false,
            }.ToJsonString();
            var pushed = await gateway.MutateRuntimeAsync(runtimeCode, HttpMethod.Post, "/v1/spiders", body, context.CancellationToken, ownerTenantId: MaguireOwnership.OwnerOf(context)).ConfigureAwait(false);
            if (pushed.IsFailure)
            {
                return pushed.Error!;
            }
        }

        var entity = new MgSpiderPackage
        {
            Id = ids.NewId(),
            OwnerTenantId = MaguireOwnership.OwnerOf(context),
            RuntimeCode = runtimeCode,
            PackageCode = packageCode,
            Version = version,
            ContentHash = request.ContentHash.Trim(),
            SpiderIdsJson = normalizedSpiders,
            EntryAssembly = request.EntryAssembly.Trim(),
            SdkVersion = request.SdkVersion.Trim(),
            LifecycleState = "registered",
            IsDefaultActive = false,
            ArtifactPath = string.IsNullOrWhiteSpace(request.ArtifactPath) ? null : request.ArtifactPath.Trim(),
        };

        var added = await repository.AddAsync(entity, context.CancellationToken).ConfigureAwait(false);
        return added.IsFailure ? added.Error! : MgSpiderPackageResponse.From(entity);
    }
}

/// <summary>
/// 激活爬虫包版本并设为默认激活版
/// </summary>
/// <param name="repository">爬虫包仓储</param>
/// <param name="unitOfWork">SqlSugar 工作单元</param>
/// <param name="gateway">运行时网关</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.PackagesManage)]
public sealed class ActivateMgPackage(
    IRepository<MgSpiderPackage, Guid> repository,
    SqlSugarUnitOfWork unitOfWork,
    MaguireRuntimeGateway gateway) : IOperation<MgPackageLifecycleRequest, MgPackageActionResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-packages.activate";

    /// <inheritdoc />
    public async ValueTask<Result<MgPackageActionResponse>> HandleAsync(MgPackageLifecycleRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var ct = context.CancellationToken;

        var found = await repository.FindAsync(request.Id, ct).ConfigureAwait(false);
        if (!found.TryGetValue(out var entity) || !MaguireOwnership.IsOwnedBy(entity, context))
        {
            return Error.NotFound(MaguireErrors.PackageNotFound, MaguireMessages.PackageNotFound, MessageArguments.Of(("id", request.Id.ToString())));
        }

        var coverage = MaguireCoverage.Partial;
        JsonElement? rtPayload = null;
        var nextState = "active";
        var nextDefault = true;
        if (request.SyncRuntime)
        {
            var syncResult = await DrainMgPackage.InvokeRemoteLifecycleAsync(gateway, entity, "activate", MaguireOwnership.OwnerOf(context), ct).ConfigureAwait(false);
            if (!syncResult.TryGetValue(out var resp))
            {
                return syncResult.Error!;
            }

            coverage = resp.Coverage;
            rtPayload = resp.Payload;
            if (MaguireJsonHelpers.ReadString(resp.Payload, "state") is { Length: > 0 } remoteState)
            {
                nextState = remoteState.ToLowerInvariant();
            }

            if (MaguireJsonHelpers.ReadBool(resp.Payload, "isDefaultActive") is { } remoteDefault)
            {
                nextDefault = remoteDefault;
            }
        }

        // 远端确认成功后才清除同运行时同爬虫包下其他版本的默认激活标志
        if (nextDefault)
        {
            var others = await unitOfWork.ConnectionFor(typeof(MgSpiderPackage))
                .Queryable<MgSpiderPackage>()
                .Where(p => !p.IsDeleted && p.OwnerTenantId == entity.OwnerTenantId && p.RuntimeCode == entity.RuntimeCode && p.PackageCode == entity.PackageCode && p.Id != entity.Id && p.IsDefaultActive)
                .ToListAsync(ct)
                .ConfigureAwait(false);
            foreach (var other in others)
            {
                other.IsDefaultActive = false;
                var res = await repository.UpdateAsync(other, ct).ConfigureAwait(false);
                if (res.IsFailure)
                {
                    return res.Error!;
                }
            }
        }

        entity.LifecycleState = nextState;
        entity.IsDefaultActive = nextDefault;
        var updated = await repository.UpdateAsync(entity, ct).ConfigureAwait(false);
        return updated.IsFailure
            ? updated.Error!
            : new MgPackageActionResponse(MgSpiderPackageResponse.From(entity), coverage, rtPayload, null);
    }
}

/// <summary>
/// 排空爬虫包版本
/// </summary>
/// <param name="repository">爬虫包仓储</param>
/// <param name="gateway">运行时网关</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.PackagesManage)]
public sealed class DrainMgPackage(
    IRepository<MgSpiderPackage, Guid> repository,
    MaguireRuntimeGateway gateway) : IOperation<MgPackageLifecycleRequest, MgPackageActionResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-packages.drain";

    /// <inheritdoc />
    public async ValueTask<Result<MgPackageActionResponse>> HandleAsync(MgPackageLifecycleRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        return await TransitionPackageAsync(repository, gateway, request, "draining", "drain", clearDefault: false, context).ConfigureAwait(false);
    }

    /// <summary>
    /// 执行爬虫包状态流转并同步通知运行时
    /// </summary>
    /// <param name="repository">爬虫包仓储</param>
    /// <param name="gateway">运行时网关</param>
    /// <param name="request">生命周期请求</param>
    /// <param name="targetState">目标状态</param>
    /// <param name="actionSegment">运行时动作路径段</param>
    /// <param name="clearDefault">是否清除默认激活标记</param>
    /// <param name="context">调用上下文</param>
    /// <returns>更新后的爬虫包及同步结果</returns>
    internal static async Task<Result<MgPackageActionResponse>> TransitionPackageAsync(
        IRepository<MgSpiderPackage, Guid> repository,
        MaguireRuntimeGateway gateway,
        MgPackageLifecycleRequest request,
        string targetState,
        string actionSegment,
        bool clearDefault,
        InvocationContext context)
    {
        var cancellationToken = context.CancellationToken;
        var found = await repository.FindAsync(request.Id, cancellationToken).ConfigureAwait(false);
        if (!found.TryGetValue(out var entity) || !MaguireOwnership.IsOwnedBy(entity, context))
        {
            return Error.NotFound(MaguireErrors.PackageNotFound, MaguireMessages.PackageNotFound, MessageArguments.Of(("id", request.Id.ToString())));
        }

        var coverage = MaguireCoverage.Partial;
        JsonElement? rtPayload = null;
        var nextState = targetState;
        if (request.SyncRuntime)
        {
            var syncResult = await InvokeRemoteLifecycleAsync(gateway, entity, actionSegment, MaguireOwnership.OwnerOf(context), cancellationToken).ConfigureAwait(false);
            if (!syncResult.TryGetValue(out var resp))
            {
                return syncResult.Error!;
            }

            coverage = resp.Coverage;
            rtPayload = resp.Payload;
            if (MaguireJsonHelpers.ReadString(resp.Payload, "state") is { Length: > 0 } remoteState)
            {
                nextState = remoteState.ToLowerInvariant();
            }
        }

        entity.LifecycleState = nextState;
        if (clearDefault)
        {
            entity.IsDefaultActive = false;
        }

        var updated = await repository.UpdateAsync(entity, cancellationToken).ConfigureAwait(false);
        return updated.IsFailure
            ? updated.Error!
            : new MgPackageActionResponse(MgSpiderPackageResponse.From(entity), coverage, rtPayload, null);
    }

    /// <summary>
    /// 向远端运行时发送版本生命周期指令并校验结果状态
    /// </summary>
    /// <remarks>
    /// 远端不可达、非 2xx 或响应体报告 Failed、UnloadFailed 等失败状态时直接返回错误，禁止污染本地镜像
    /// </remarks>
    /// <param name="gateway">运行时网关</param>
    /// <param name="entity">爬虫包实体</param>
    /// <param name="actionSegment">动作路径段（activate、drain、unload）</param>
    /// <param name="ownerTenantId">当前属主租户 ID</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>成功时的远端响应，否则返回明确错误</returns>
    internal static async Task<Result<RuntimeGatewayResponse>> InvokeRemoteLifecycleAsync(
        MaguireRuntimeGateway gateway,
        MgSpiderPackage entity,
        string actionSegment,
        string ownerTenantId,
        CancellationToken cancellationToken)
    {
        var resolved = await gateway.ResolveRuntimeForWriteAsync(entity.RuntimeCode, cancellationToken, ownerTenantId).ConfigureAwait(false);
        if (!resolved.TryGetValue(out var runtime))
        {
            return resolved.Error!;
        }

        var path = $"/v1/spiders/{Uri.EscapeDataString(entity.PackageCode)}/versions/{Uri.EscapeDataString(entity.Version)}/{actionSegment}";
        var resp = await gateway.SendAsync(runtime, HttpMethod.Post, path, "{}", cancellationToken).ConfigureAwait(false);
        if (resp.HttpStatus == 0)
        {
            return Error.Unavailable(
                MaguireErrors.RuntimeUnreachable,
                MaguireMessages.RuntimeUnreachable,
                MessageArguments.Of(("code", runtime.RuntimeCode), ("reason", resp.ErrorMessage ?? "unreachable")));
        }

        if (!resp.IsSuccess)
        {
            return Error.Unavailable(
                MaguireErrors.RuntimeRequestFailed,
                MaguireMessages.RuntimeRequestFailed,
                MessageArguments.Of(("code", runtime.RuntimeCode), ("status", resp.HttpStatus)));
        }

        var remoteStatus = MaguireJsonHelpers.ReadString(resp.Payload, "status");
        var remoteState = MaguireJsonHelpers.ReadString(resp.Payload, "state");
        var failed = string.Equals(remoteStatus, "Failed", StringComparison.OrdinalIgnoreCase)
            || string.Equals(remoteState, "UnloadFailed", StringComparison.OrdinalIgnoreCase)
            || string.Equals(remoteState, "LoadFailed", StringComparison.OrdinalIgnoreCase)
            || string.Equals(remoteState, "ValidationFailed", StringComparison.OrdinalIgnoreCase);
        if (failed)
        {
            return Error.Conflict(
                MaguireErrors.RuntimeRequestFailed,
                MaguireMessages.RuntimeRequestFailed,
                MessageArguments.Of(("code", runtime.RuntimeCode), ("status", resp.HttpStatus)));
        }

        return resp;
    }
}

/// <summary>
/// 卸载爬虫包版本
/// </summary>
/// <param name="repository">爬虫包仓储</param>
/// <param name="gateway">运行时网关</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.PackagesManage)]
public sealed class UnloadMgPackage(
    IRepository<MgSpiderPackage, Guid> repository,
    MaguireRuntimeGateway gateway) : IOperation<MgPackageLifecycleRequest, MgPackageActionResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-packages.unload";

    /// <inheritdoc />
    public async ValueTask<Result<MgPackageActionResponse>> HandleAsync(MgPackageLifecycleRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        return await DrainMgPackage.TransitionPackageAsync(repository, gateway, request, "unloaded", "unload", clearDefault: true, context).ConfigureAwait(false);
    }
}
