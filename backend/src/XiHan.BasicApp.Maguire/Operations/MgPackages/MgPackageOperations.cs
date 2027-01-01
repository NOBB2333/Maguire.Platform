// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using XiHan.BasicApp.Contracts.Paging;
using XiHan.BasicApp.Maguire.Domain.Entities;
using XiHan.BasicApp.Maguire.Infrastructure;
using XiHan.BasicApp.Runtime.Persistence;
using XiHan.BasicApp.Runtime.Queries;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Persistence.Abstractions.Identifiers;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Persistence.SqlSugar;
using XiHan.Framework.Primitives;

namespace XiHan.BasicApp.Maguire.Operations.MgPackages;

/// <summary>
/// 分页查询已登记的爬虫包版本列表（查询前自动从启用运行时同步 /v1/spiders）
/// </summary>
/// <param name="unitOfWork">SqlSugar 工作单元</param>
/// <param name="gateway">运行时网关</param>
/// <param name="scopes">作用域工厂（用于在只读 list 管道外提交同步写入）</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.PackagesRead)]
public sealed class ListMgPackages(
    SqlSugarUnitOfWork unitOfWork,
    MaguireRuntimeGateway gateway,
    IServiceScopeFactory scopes) : IOperation<PageRequest, PageResult<MgSpiderPackageResponse>>
{
    private static readonly TimeSpan _syncSuccessCooldown = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan _syncFailureCooldown = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan _readPathSyncTimeout = TimeSpan.FromMilliseconds(1500);
    private static readonly ConcurrentDictionary<Guid, DateTimeOffset> _nextRuntimeSyncUtc = new();
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> _runtimeSyncLocks = new();

    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-packages.list";

    /// <summary>
    /// 清除指定运行时的同步冷却窗口
    /// </summary>
    /// <param name="runtimeId">运行时连接主键</param>
    public static void InvalidateRuntimeSync(Guid runtimeId) => _nextRuntimeSyncUtc.TryRemove(runtimeId, out _);

    /// <summary>
    /// 后台强制同步全部已启用运行时的爬虫包台账
    /// </summary>
    /// <param name="scopes">作用域工厂</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>异步任务</returns>
    public static async Task SyncEnabledRuntimesAsync(IServiceScopeFactory scopes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scopes);
        IReadOnlyList<MgRuntimeConnection> runtimes;
        await using (var readScope = scopes.CreateAsyncScope())
        {
            var gateway = readScope.ServiceProvider.GetRequiredService<MaguireRuntimeGateway>();
            try
            {
                runtimes = await gateway.ListEnabledRuntimesAsync(null, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                return;
            }
        }

        foreach (var runtime in runtimes)
        {
            await SyncSingleRuntimeAsync(scopes, runtime, ignoreCooldown: true, timeout: null, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async ValueTask<Result<PageResult<MgSpiderPackageResponse>>> HandleAsync(PageRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var ct = context.CancellationToken;

        string? runtimeCodeFilter = null;
        var query = (await TenantScopedQuery.ForAsync<MgSpiderPackage>(unitOfWork.ConnectionFor(typeof(MgSpiderPackage)), context).ConfigureAwait(false)).OwnedByCurrentTenantOrPlatform(context);
        if (!string.IsNullOrWhiteSpace(request.Keyword))
        {
            var keyword = request.Keyword.Trim();
            query = query.Where(p => p.PackageCode.Contains(keyword) || p.Version.Contains(keyword) || p.EntryAssembly.Contains(keyword));
        }

        foreach (var filter in request.Filters)
        {
            var value = filter.Value ?? string.Empty;
            if (filter.Field == "runtimeCode" && filter.Operator == "eq")
            {
                runtimeCodeFilter = value;
            }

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

        await SyncRuntimePackagesAsync(runtimeCodeFilter, MaguireOwnership.OwnerOf(context), ct).ConfigureAwait(false);

        query = query.OrderBy(p => p.CreatedAt, OrderByType.Desc);
        var total = new RefAsync<int>();
        var rows = await query.ToStablePageAsync(request.Page, total, ct).ConfigureAwait(false);
        return new PageResult<MgSpiderPackageResponse>(rows.Select(MgSpiderPackageResponse.From).ToList(), total.Value, request.Page);
    }

    /// <summary>
    /// 按冷却窗口与短超时从目标运行时同步爬虫包台账
    /// </summary>
    /// <remarks>
    /// 仅在冷却期到期时触发单飞同步，避免高频翻页或节点抖动反复发起远端请求与写事务
    /// </remarks>
    private async Task SyncRuntimePackagesAsync(
        string? runtimeCodeFilter,
        string ownerTenantId,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<MgRuntimeConnection> runtimes;
        try
        {
            runtimes = await gateway.ListEnabledRuntimesAsync(runtimeCodeFilter, cancellationToken, ownerTenantId).ConfigureAwait(false);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return;
        }

        foreach (var runtime in runtimes)
        {
            await SyncSingleRuntimeAsync(scopes, runtime, ignoreCooldown: false, _readPathSyncTimeout, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task SyncSingleRuntimeAsync(
        IServiceScopeFactory scopes,
        MgRuntimeConnection runtime,
        bool ignoreCooldown,
        TimeSpan? timeout,
        CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        if (!ignoreCooldown && _nextRuntimeSyncUtc.TryGetValue(runtime.Id, out var nextAt) && now < nextAt)
        {
            return;
        }

        var gate = _runtimeSyncLocks.GetOrAdd(runtime.Id, static _ => new SemaphoreSlim(1, 1));
        if (!await gate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            // 已有并发请求正在同步该运行时，读路径直接返回本地台账避免堆积
            return;
        }

        try
        {
            now = DateTimeOffset.UtcNow;
            if (!ignoreCooldown && _nextRuntimeSyncUtc.TryGetValue(runtime.Id, out nextAt) && now < nextAt)
            {
                return;
            }

            using var timeoutCts = timeout is { } t ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken) : null;
            if (timeoutCts is not null)
            {
                timeoutCts.CancelAfter(timeout!.Value);
            }

            var syncCt = timeoutCts?.Token ?? cancellationToken;
            var succeeded = false;
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var gateway = scope.ServiceProvider.GetRequiredService<MaguireRuntimeGateway>();
                var uow = scope.ServiceProvider.GetRequiredService<SqlSugarUnitOfWork>();

                var resp = await gateway.GetAsync(runtime, "/v1/spiders", syncCt).ConfigureAwait(false);
                if (!resp.IsSuccess || resp.Payload is not { } payload || !TryExtractItemsArray(payload, out var items))
                {
                    return;
                }

                var existingRows = await uow.ConnectionFor(typeof(MgSpiderPackage))
                    .Queryable<MgSpiderPackage>()
                    .Where(p => p.RuntimeCode == runtime.RuntimeCode)
                    .ToListAsync(syncCt)
                    .ConfigureAwait(false);

                var existingByKey = new Dictionary<(string PackageCode, string Version), MgSpiderPackage>();
                foreach (var row in existingRows)
                {
                    existingByKey.TryAdd((row.PackageCode, row.Version), row);
                }

                var toInsert = new List<MgSpiderPackage>();
                var toUpdate = new List<MgSpiderPackage>();
                var seenKeys = new HashSet<(string PackageCode, string Version)>();

                foreach (var item in items.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var packageCode = MaguireJsonHelpers.ReadString(item, "packageId", "packageCode")?.Trim();
                    var version = MaguireJsonHelpers.ReadString(item, "version")?.Trim();
                    if (string.IsNullOrWhiteSpace(packageCode) || string.IsNullOrWhiteSpace(version))
                    {
                        continue;
                    }

                    var key = (packageCode, version);
                    if (!seenKeys.Add(key))
                    {
                        continue;
                    }

                    var remoteState = MaguireJsonHelpers.ReadString(item, "state")?.Trim().ToLowerInvariant();
                    var isDefaultActive = MaguireJsonHelpers.ReadBool(item, "isDefaultActive");
                    var contentHash = MaguireJsonHelpers.ReadString(item, "contentHash", "sha256")?.Trim();
                    var entryAssembly = MaguireJsonHelpers.ReadString(item, "entryAssembly")?.Trim();
                    var sdkVersion = MaguireJsonHelpers.ReadString(item, "sdkVersion")?.Trim();
                    var spiderIdsJson = TryReadSpiderIdsArrayJson(item);

                    if (existingByKey.TryGetValue(key, out var existing))
                    {
                        if (existing.IsDeleted || !string.Equals(existing.OwnerTenantId, runtime.OwnerTenantId, StringComparison.Ordinal))
                        {
                            continue;
                        }

                        var changed = false;
                        if (!string.IsNullOrWhiteSpace(remoteState) && !string.Equals(existing.LifecycleState, remoteState, StringComparison.Ordinal))
                        {
                            existing.LifecycleState = remoteState;
                            changed = true;
                        }

                        if (isDefaultActive is { } active && existing.IsDefaultActive != active)
                        {
                            existing.IsDefaultActive = active;
                            changed = true;
                        }

                        if (!string.IsNullOrWhiteSpace(contentHash) && !string.Equals(existing.ContentHash, contentHash, StringComparison.Ordinal))
                        {
                            existing.ContentHash = contentHash;
                            changed = true;
                        }

                        if (!string.IsNullOrWhiteSpace(entryAssembly) && !string.Equals(existing.EntryAssembly, entryAssembly, StringComparison.Ordinal))
                        {
                            existing.EntryAssembly = entryAssembly;
                            changed = true;
                        }

                        if (!string.IsNullOrWhiteSpace(sdkVersion) && !string.Equals(existing.SdkVersion, sdkVersion, StringComparison.Ordinal))
                        {
                            existing.SdkVersion = sdkVersion;
                            changed = true;
                        }

                        if (spiderIdsJson is not null && !string.Equals(existing.SpiderIdsJson, spiderIdsJson, StringComparison.Ordinal))
                        {
                            existing.SpiderIdsJson = spiderIdsJson;
                            changed = true;
                        }

                        if (changed)
                        {
                            toUpdate.Add(existing);
                        }

                        continue;
                    }

                    toInsert.Add(new MgSpiderPackage
                    {
                        OwnerTenantId = runtime.OwnerTenantId,
                        RuntimeCode = runtime.RuntimeCode,
                        PackageCode = packageCode,
                        Version = version,
                        ContentHash = contentHash ?? string.Empty,
                        SpiderIdsJson = spiderIdsJson ?? "[]",
                        EntryAssembly = string.IsNullOrWhiteSpace(entryAssembly) ? $"{packageCode}.dll" : entryAssembly,
                        SdkVersion = sdkVersion ?? string.Empty,
                        LifecycleState = string.IsNullOrWhiteSpace(remoteState)
                            ? isDefaultActive == true ? "active" : "registered"
                            : remoteState,
                        IsDefaultActive = isDefaultActive ?? false,
                    });
                }

                if (toInsert.Count > 0 || toUpdate.Count > 0)
                {
                    // mg-packages.list 的外层工作单元是只读的；在独立作用域内提交同步写入，无变更时不开写事务
                    await StoreScope.WriteAsync(scopes, async (services, token) =>
                    {
                        var repo = services.GetRequiredService<IRepository<MgSpiderPackage, Guid>>();
                        var idGen = services.GetRequiredService<IIdGenerator<Guid>>();
                        foreach (var entity in toInsert)
                        {
                            entity.Id = idGen.NewId();
                            var added = await repo.AddAsync(entity, token).ConfigureAwait(false);
                            if (added.IsFailure)
                            {
                                return added.Error!;
                            }
                        }

                        foreach (var entity in toUpdate)
                        {
                            var updated = await repo.UpdateAsync(entity, token).ConfigureAwait(false);
                            if (updated.IsFailure)
                            {
                                return updated.Error!;
                            }
                        }

                        return Result.Success();
                    }, syncCt).ConfigureAwait(false);
                }

                succeeded = true;
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                // 运行时不可达或超时时忽略同步并进入退避窗口，保留本地台账查询结果
            }
            finally
            {
                _nextRuntimeSyncUtc[runtime.Id] = DateTimeOffset.UtcNow + (succeeded ? _syncSuccessCooldown : _syncFailureCooldown);
            }
        }
        finally
        {
            gate.Release();
        }
    }

    private static bool TryExtractItemsArray(JsonElement payload, out JsonElement items)
    {
        if (payload.ValueKind == JsonValueKind.Array)
        {
            items = payload;
            return true;
        }

        if (payload.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in payload.EnumerateObject())
            {
                if (string.Equals(prop.Name, "items", StringComparison.OrdinalIgnoreCase) && prop.Value.ValueKind == JsonValueKind.Array)
                {
                    items = prop.Value;
                    return true;
                }
            }
        }

        items = default;
        return false;
    }

    private static string? TryReadSpiderIdsArrayJson(JsonElement item)
    {
        foreach (var prop in item.EnumerateObject())
        {
            if (string.Equals(prop.Name, "spiderIds", StringComparison.OrdinalIgnoreCase) && prop.Value.ValueKind == JsonValueKind.Array)
            {
                return prop.Value.GetRawText();
            }
        }

        return null;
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

/// <summary>
/// 代理上传爬虫包制品至目标运行时
/// </summary>
/// <param name="repository">爬虫包仓储</param>
/// <param name="unitOfWork">SqlSugar 工作单元</param>
/// <param name="gateway">运行时网关</param>
/// <param name="ids">主键生成器</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.PackagesManage)]
public sealed class UploadMgPackage(
    IRepository<MgSpiderPackage, Guid> repository,
    SqlSugarUnitOfWork unitOfWork,
    MaguireRuntimeGateway gateway,
    IIdGenerator<Guid> ids) : IOperation<UploadMgPackageRequest, MgPackageActionResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-packages.upload";

    private const int MaxDecodedBytes = 64 * 1024 * 1024;

    /// <inheritdoc />
    public async ValueTask<Result<MgPackageActionResponse>> HandleAsync(UploadMgPackageRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var ct = context.CancellationToken;

        byte[] content;
        try
        {
            var raw = request.Base64Content.Trim();
            var commaIndex = raw.IndexOf(',', StringComparison.Ordinal);
            if (raw.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && commaIndex >= 0)
            {
                raw = raw[(commaIndex + 1)..];
            }

            content = Convert.FromBase64String(raw);
        }
        catch (FormatException)
        {
            return Error.Validation(MaguireErrors.ArgumentInvalid, MaguireMessages.ArgumentInvalid, MessageArguments.Of(("field", "base64Content")));
        }

        if (content.Length == 0 || content.Length > MaxDecodedBytes)
        {
            return Error.Validation(MaguireErrors.ArgumentInvalid, MaguireMessages.ArgumentInvalid, MessageArguments.Of(("field", "base64Content")));
        }

        var runtimeCode = request.RuntimeCode.Trim();
        var fileName = Path.GetFileName(request.FileName.Trim());
        if (string.IsNullOrWhiteSpace(fileName))
        {
            fileName = "package.spider";
        }

        var uploadPath = $"/v1/packages/uploads?activate={(request.Activate ? "true" : "false")}";
        var owner = MaguireOwnership.OwnerOf(context);
        var uploaded = await gateway.UploadMultipartAsync(runtimeCode, uploadPath, "file", fileName, content, ct, owner).ConfigureAwait(false);
        if (!uploaded.TryGetValue(out var resp))
        {
            return uploaded.Error!;
        }

        var payload = resp.Payload;
        var packageCode = MaguireJsonHelpers.ReadString(payload, "packageId", "packageCode", "spiderId")
            ?? Path.GetFileNameWithoutExtension(fileName);
        var version = MaguireJsonHelpers.ReadString(payload, "version") ?? "0.0.0";
        var contentHash = MaguireJsonHelpers.ReadString(payload, "contentHash", "sha256")
            ?? Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(content));
        var entryAssembly = MaguireJsonHelpers.ReadString(payload, "entryAssembly") ?? $"{packageCode}.dll";
        var sdkVersion = MaguireJsonHelpers.ReadString(payload, "sdkVersion") ?? "1.0.0";
        var remoteState = MaguireJsonHelpers.ReadString(payload, "state")?.ToLowerInvariant()
            ?? (request.Activate ? "active" : "registered");
        var isDefaultActive = MaguireJsonHelpers.ReadBool(payload, "isDefaultActive") ?? request.Activate;
        var spiderIdsJson = ExtractSpiderIdsJson(payload, packageCode);

        var existing = await unitOfWork.ConnectionFor(typeof(MgSpiderPackage))
            .Queryable<MgSpiderPackage>()
            .Where(p => !p.IsDeleted && p.OwnerTenantId == owner && p.RuntimeCode == runtimeCode && p.PackageCode == packageCode && p.Version == version)
            .FirstAsync(ct)
            .ConfigureAwait(false);

        MgSpiderPackage entity;
        if (existing is not null)
        {
            existing.ContentHash = contentHash;
            existing.SpiderIdsJson = spiderIdsJson;
            existing.EntryAssembly = entryAssembly;
            existing.SdkVersion = sdkVersion;
            existing.LifecycleState = remoteState;
            existing.IsDefaultActive = isDefaultActive;
            existing.ArtifactPath = fileName;
            var updated = await repository.UpdateAsync(existing, ct).ConfigureAwait(false);
            if (updated.IsFailure)
            {
                return updated.Error!;
            }

            entity = existing;
        }
        else
        {
            entity = new MgSpiderPackage
            {
                Id = ids.NewId(),
                OwnerTenantId = owner,
                RuntimeCode = runtimeCode,
                PackageCode = packageCode,
                Version = version,
                ContentHash = contentHash,
                SpiderIdsJson = spiderIdsJson,
                EntryAssembly = entryAssembly,
                SdkVersion = sdkVersion,
                LifecycleState = remoteState,
                IsDefaultActive = isDefaultActive,
                ArtifactPath = fileName,
            };
            var added = await repository.AddAsync(entity, ct).ConfigureAwait(false);
            if (added.IsFailure)
            {
                return added.Error!;
            }
        }

        // 若新上传版本已成为默认激活版，清理同运行时同包下其它版本的默认激活标记
        if (isDefaultActive)
        {
            var others = await unitOfWork.ConnectionFor(typeof(MgSpiderPackage))
                .Queryable<MgSpiderPackage>()
                .Where(p => !p.IsDeleted && p.OwnerTenantId == owner && p.RuntimeCode == runtimeCode && p.PackageCode == packageCode && p.Id != entity.Id && p.IsDefaultActive)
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

        return new MgPackageActionResponse(MgSpiderPackageResponse.From(entity), resp.Coverage, payload, null);
    }

    /// <summary>
    /// 从上传回执中提取爬虫标识数组 JSON
    /// </summary>
    /// <param name="payload">运行时上传回执 JSON</param>
    /// <param name="fallbackPackageCode">回退包标识</param>
    /// <returns>爬虫标识 JSON 数组字符串</returns>
    private static string ExtractSpiderIdsJson(JsonElement? payload, string fallbackPackageCode)
    {
        if (payload is { ValueKind: JsonValueKind.Object } root)
        {
            foreach (var prop in root.EnumerateObject())
            {
                if (string.Equals(prop.Name, "spiderIds", StringComparison.OrdinalIgnoreCase) && prop.Value.ValueKind == JsonValueKind.Array)
                {
                    return prop.Value.GetRawText();
                }
            }

            if (MaguireJsonHelpers.ReadString(root, "spiderId") is { Length: > 0 } singleId)
            {
                return new JsonArray(singleId).ToJsonString();
            }
        }

        return new JsonArray(fallbackPackageCode).ToJsonString();
    }
}

/// <summary>
/// 查询爬虫包版本的内嵌文档索引（默认同时返回入口 Markdown 内容）
/// </summary>
/// <param name="gateway">运行时网关</param>
/// <param name="clock">时间源</param>
[Operation(Id, Stability = Stability.Preview, ReadOnly = true, Expose = Expose.Http, Permission = MaguirePermissions.PackagesRead)]
public sealed class GetMgPackageDocs(MaguireRuntimeGateway gateway, TimeProvider clock) : IOperation<MgPackageDocsRequest, MgPackageDocsResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-packages.docs";

    /// <inheritdoc />
    public async ValueTask<Result<MgPackageDocsResponse>> HandleAsync(MgPackageDocsRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var ct = context.CancellationToken;
        var packageId = request.PackageId.Trim();
        var version = request.Version.Trim();
        var requestedPath = string.IsNullOrWhiteSpace(request.Path) ? null : request.Path.Trim();

        var resolved = await gateway.ResolveRuntimeAsync(request.RuntimeCode, ct, MaguireOwnership.OwnerOf(context)).ConfigureAwait(false);
        if (!resolved.TryGetValue(out var runtime))
        {
            return new MgPackageDocsResponse(
                request.RuntimeCode?.Trim() ?? "none",
                MaguireCoverage.Unreachable,
                clock.GetUtcNow(),
                packageId,
                version,
                false,
                "docs",
                null,
                null,
                null,
                [],
                resolved.Error?.Code ?? MaguireErrors.RuntimeNotFound);
        }

        var indexResp = await gateway.GetPackageDocsAsync(runtime, packageId, version, ct, request.TargetTenantId).ConfigureAwait(false);
        if (!indexResp.IsSuccess || indexResp.Payload is not { } root)
        {
            return new MgPackageDocsResponse(
                indexResp.RuntimeCode,
                indexResp.Coverage,
                indexResp.SampledAtUtc,
                packageId,
                version,
                false,
                "docs",
                null,
                null,
                null,
                [],
                indexResp.ErrorMessage);
        }

        var hasDocumentation = MaguireJsonHelpers.ReadBool(root, "hasDocumentation") ?? false;
        var docRoot = MaguireJsonHelpers.ReadString(root, "root") ?? "docs";
        var entry = MaguireJsonHelpers.ReadString(root, "entry");
        var files = ReadDocFiles(root);
        if (!hasDocumentation && files.Count > 0)
        {
            hasDocumentation = true;
        }

        var targetPath = requestedPath ?? (hasDocumentation && !string.IsNullOrWhiteSpace(entry) ? entry : null);
        string? activePath = null;
        string? activeContent = null;
        var coverage = indexResp.Coverage;
        var errorMessage = indexResp.ErrorMessage;

        if (!string.IsNullOrWhiteSpace(targetPath))
        {
            var matched = files.FirstOrDefault(f => string.Equals(f.Path, targetPath, StringComparison.OrdinalIgnoreCase));
            activePath = matched?.Path ?? targetPath;

            var shouldFetchText = matched is null
                || string.Equals(matched.Kind, "markdown", StringComparison.OrdinalIgnoreCase)
                || matched.ContentType.StartsWith("text/", StringComparison.OrdinalIgnoreCase)
                || activePath.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
                || activePath.EndsWith(".markdown", StringComparison.OrdinalIgnoreCase);

            if (shouldFetchText)
            {
                var fileResp = await gateway.GetPackageDocFileAsync(runtime, packageId, version, activePath, ct, request.TargetTenantId).ConfigureAwait(false);
                if (fileResp.IsSuccess)
                {
                    if (fileResp.ContentType.StartsWith("text/", StringComparison.OrdinalIgnoreCase)
                        || activePath.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
                        || activePath.EndsWith(".markdown", StringComparison.OrdinalIgnoreCase))
                    {
                        activeContent = DecodeUtf8Text(fileResp.Content);
                    }
                }
                else
                {
                    coverage = fileResp.Coverage;
                    errorMessage = fileResp.ErrorMessage;
                }
            }
        }

        return new MgPackageDocsResponse(
            indexResp.RuntimeCode,
            coverage,
            indexResp.SampledAtUtc,
            MaguireJsonHelpers.ReadString(root, "packageId") ?? packageId,
            MaguireJsonHelpers.ReadString(root, "version") ?? version,
            hasDocumentation,
            docRoot,
            entry,
            activePath,
            activeContent,
            files,
            errorMessage);
    }

    private static List<MgPackageDocFileItem> ReadDocFiles(JsonElement root)
    {
        var result = new List<MgPackageDocFileItem>();
        if (root.ValueKind != JsonValueKind.Object)
        {
            return result;
        }

        foreach (var prop in root.EnumerateObject())
        {
            if (!string.Equals(prop.Name, "files", StringComparison.OrdinalIgnoreCase) || prop.Value.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var item in prop.Value.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var path = MaguireJsonHelpers.ReadString(item, "path");
                if (string.IsNullOrWhiteSpace(path))
                {
                    continue;
                }

                var title = MaguireJsonHelpers.ReadString(item, "title") ?? Path.GetFileName(path);
                var kind = MaguireJsonHelpers.ReadString(item, "kind") ?? "markdown";
                var contentType = MaguireJsonHelpers.ReadString(item, "contentType") ?? "application/octet-stream";
                var sizeBytes = MaguireJsonHelpers.ReadInt64(item, "sizeBytes") ?? 0;
                result.Add(new MgPackageDocFileItem(path, title, kind, contentType, sizeBytes));
            }

            break;
        }

        return result;
    }

    internal static string DecodeUtf8Text(byte[] bytes)
    {
        if (bytes.Length == 0)
        {
            return string.Empty;
        }

        var text = Encoding.UTF8.GetString(bytes);
        return text.Length > 0 && text[0] == '\uFEFF' ? text[1..] : text;
    }
}

/// <summary>
/// 读取爬虫包版本的单个内嵌文档文件（Markdown 文本或 Base64 二进制资产）
/// </summary>
/// <param name="gateway">运行时网关</param>
/// <param name="clock">时间源</param>
[Operation(Id, Stability = Stability.Preview, ReadOnly = true, Expose = Expose.Http, Permission = MaguirePermissions.PackagesRead)]
public sealed class GetMgPackageDocFile(MaguireRuntimeGateway gateway, TimeProvider clock) : IOperation<MgPackageDocFileRequest, MgPackageDocFileResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-packages.doc-file";

    /// <inheritdoc />
    public async ValueTask<Result<MgPackageDocFileResponse>> HandleAsync(MgPackageDocFileRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var ct = context.CancellationToken;
        var packageId = request.PackageId.Trim();
        var version = request.Version.Trim();
        var docPath = request.Path.Trim();

        var resolved = await gateway.ResolveRuntimeAsync(request.RuntimeCode, ct, MaguireOwnership.OwnerOf(context)).ConfigureAwait(false);
        if (!resolved.TryGetValue(out var runtime))
        {
            return new MgPackageDocFileResponse(
                request.RuntimeCode?.Trim() ?? "none",
                MaguireCoverage.Unreachable,
                clock.GetUtcNow(),
                packageId,
                version,
                docPath,
                "application/octet-stream",
                false,
                null,
                null,
                0,
                resolved.Error?.Code ?? MaguireErrors.RuntimeNotFound);
        }

        var fileResp = await gateway.GetPackageDocFileAsync(runtime, packageId, version, docPath, ct, request.TargetTenantId).ConfigureAwait(false);
        if (!fileResp.IsSuccess)
        {
            return new MgPackageDocFileResponse(
                fileResp.RuntimeCode,
                fileResp.Coverage,
                fileResp.SampledAtUtc,
                packageId,
                version,
                docPath,
                fileResp.ContentType,
                false,
                null,
                null,
                0,
                fileResp.ErrorMessage);
        }

        var isText = fileResp.ContentType.StartsWith("text/", StringComparison.OrdinalIgnoreCase);
        return new MgPackageDocFileResponse(
            fileResp.RuntimeCode,
            fileResp.Coverage,
            fileResp.SampledAtUtc,
            packageId,
            version,
            docPath,
            fileResp.ContentType,
            !isText,
            isText ? GetMgPackageDocs.DecodeUtf8Text(fileResp.Content) : null,
            isText ? null : Convert.ToBase64String(fileResp.Content),
            fileResp.Content.LongLength,
            null);
    }
}
