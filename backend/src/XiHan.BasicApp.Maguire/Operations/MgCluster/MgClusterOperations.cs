// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using System.Text.Json.Nodes;
using XiHan.BasicApp.Maguire.Infrastructure;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Primitives;

namespace XiHan.BasicApp.Maguire.Operations.MgCluster;

/// <summary>
/// 查询集群工作节点与可选单节点活动详情
/// </summary>
/// <param name="gateway">运行时网关</param>
[Operation(Id, Stability = Stability.Preview, ReadOnly = true, Expose = Expose.Http, Permission = MaguirePermissions.ClusterRead)]
public sealed class ListMgClusterWorkers(MaguireRuntimeGateway gateway) : IOperation<MgClusterWorkersRequest, MgClusterWorkersResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-cluster.workers";

    /// <inheritdoc />
    public async ValueTask<Result<MgClusterWorkersResponse>> HandleAsync(MgClusterWorkersRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var ct = context.CancellationToken;

        var resolved = await gateway.ResolveRuntimeAsync(request.RuntimeCode, ct, MaguireOwnership.OwnerOf(context)).ConfigureAwait(false);
        if (!resolved.TryGetValue(out var runtime))
        {
            return new MgClusterWorkersResponse(
                request.RuntimeCode?.Trim() ?? "none",
                MaguireCoverage.Unreachable,
                0,
                DateTimeOffset.UtcNow,
                null,
                null,
                resolved.Error?.Code ?? MaguireErrors.RuntimeNotFound);
        }

        // 先解析一次运行时，后续并发纯 HTTP 请求避免 Npgsql 并发命令异常
        if (string.IsNullOrWhiteSpace(request.WorkerId))
        {
            var onlyWorkers = await gateway.GetAsync(runtime, "/v1/workers", ct).ConfigureAwait(false);
            return new MgClusterWorkersResponse(
                onlyWorkers.RuntimeCode,
                onlyWorkers.Coverage,
                onlyWorkers.HttpStatus,
                onlyWorkers.SampledAtUtc,
                onlyWorkers.Payload,
                null,
                onlyWorkers.ErrorMessage);
        }

        var workersTask = gateway.GetAsync(runtime, "/v1/workers", ct);
        var activityTask = gateway.GetAsync(runtime, $"/v1/workers/{Uri.EscapeDataString(request.WorkerId.Trim())}/activity", ct);
        await Task.WhenAll(workersTask, activityTask).ConfigureAwait(false);

        var workersResp = workersTask.Result;
        var activityResp = activityTask.Result;
        return new MgClusterWorkersResponse(
            workersResp.RuntimeCode,
            MaguireRuntimeGateway.CombineCoverage([workersResp.Coverage, activityResp.Coverage]),
            workersResp.HttpStatus,
            workersResp.SampledAtUtc,
            workersResp.Payload,
            activityResp.Payload,
            workersResp.ErrorMessage ?? activityResp.ErrorMessage);
    }
}

/// <summary>
/// 查询集群分区归属状态
/// </summary>
/// <param name="gateway">运行时网关</param>
[Operation(Id, Stability = Stability.Preview, ReadOnly = true, Expose = Expose.Http, Permission = MaguirePermissions.ClusterRead)]
public sealed class ListMgClusterPartitions(MaguireRuntimeGateway gateway) : IOperation<MgClusterQueryRequest, MgClusterPartitionsResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-cluster.partitions";

    /// <inheritdoc />
    public async ValueTask<Result<MgClusterPartitionsResponse>> HandleAsync(MgClusterQueryRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var resp = await gateway.QueryRuntimeAsync(request.RuntimeCode, "/v1/partitions", context.CancellationToken, ownerTenantId: MaguireOwnership.OwnerOf(context)).ConfigureAwait(false);
        return new MgClusterPartitionsResponse(
            resp.RuntimeCode,
            resp.Coverage,
            resp.HttpStatus,
            resp.SampledAtUtc,
            resp.Payload,
            resp.ErrorMessage);
    }
}

/// <summary>
/// 聚合查询集群拓扑视图（能力、节点与分区）
/// </summary>
/// <param name="gateway">运行时网关</param>
[Operation(Id, Stability = Stability.Preview, ReadOnly = true, Expose = Expose.Http, Permission = MaguirePermissions.ClusterRead)]
public sealed class GetMgClusterTopology(MaguireRuntimeGateway gateway) : IOperation<MgClusterQueryRequest, MgClusterTopologyResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-cluster.topology";

    /// <inheritdoc />
    public async ValueTask<Result<MgClusterTopologyResponse>> HandleAsync(MgClusterQueryRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var ct = context.CancellationToken;

        var resolved = await gateway.ResolveRuntimeAsync(request.RuntimeCode, ct, MaguireOwnership.OwnerOf(context)).ConfigureAwait(false);
        if (!resolved.TryGetValue(out var runtime))
        {
            return new MgClusterTopologyResponse(
                request.RuntimeCode?.Trim() ?? "none",
                MaguireCoverage.Unreachable,
                DateTimeOffset.UtcNow,
                null,
                null,
                null,
                null,
                null,
                resolved.Error?.Code ?? MaguireErrors.RuntimeNotFound);
        }

        // 先解析一次运行时，后续并发纯 HTTP 请求避免 Npgsql 并发命令异常
        var capTask = gateway.GetAsync(runtime, "/v1/capabilities", ct);
        var workersTask = gateway.GetAsync(runtime, "/v1/workers", ct);
        var partsTask = gateway.GetAsync(runtime, "/v1/partitions", ct);
        await Task.WhenAll(capTask, workersTask, partsTask).ConfigureAwait(false);

        var cap = capTask.Result;
        var workers = workersTask.Result;
        var parts = partsTask.Result;
        var coverages = new List<string> { cap.Coverage, workers.Coverage, parts.Coverage };
        var workerActivities = await FetchWorkerActivitiesAsync(gateway, runtime, workers.Payload, coverages, ct).ConfigureAwait(false);

        return new MgClusterTopologyResponse(
            workers.RuntimeCode,
            MaguireRuntimeGateway.CombineCoverage(coverages),
            workers.SampledAtUtc,
            MaguireJsonHelpers.ReadArrayLength(workers.Payload, "items", "workers"),
            MaguireJsonHelpers.ReadArrayLength(parts.Payload, "items", "partitions"),
            cap.Payload,
            workers.Payload,
            parts.Payload,
            workers.ErrorMessage ?? parts.ErrorMessage ?? cap.ErrorMessage,
            workerActivities);
    }

    /// <summary>
    /// 按有界并发采集各工作节点活动与资源遥测
    /// </summary>
    /// <param name="gateway">运行时网关</param>
    /// <param name="runtime">已解析的运行时连接</param>
    /// <param name="workersPayload">节点列表 JSON</param>
    /// <param name="coverages">覆盖度聚合列表</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>按节点标识索引的活动遥测映射 JSON</returns>
    private static async Task<JsonElement?> FetchWorkerActivitiesAsync(
        MaguireRuntimeGateway gateway,
        Domain.Entities.MgRuntimeConnection runtime,
        JsonElement? workersPayload,
        List<string> coverages,
        CancellationToken cancellationToken)
    {
        var workerIds = ExtractWorkerIds(workersPayload);
        if (workerIds.Count == 0)
        {
            return null;
        }

        using var gate = new SemaphoreSlim(4, 4);
        var tasks = workerIds.Select(async workerId =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var resp = await gateway.GetAsync(runtime, $"/v1/workers/{Uri.EscapeDataString(workerId)}/activity", cancellationToken).ConfigureAwait(false);
                return (WorkerId: workerId, Response: resp);
            }
            finally
            {
                gate.Release();
            }
        }).ToArray();

        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        var map = new JsonObject();
        foreach (var (workerId, resp) in results)
        {
            coverages.Add(resp.Coverage);
            if (resp.IsSuccess && resp.Payload is { } payload)
            {
                map[workerId] = JsonNode.Parse(payload.GetRawText());
            }
        }

        return map.Count == 0 ? null : JsonElement.Parse(map.ToJsonString());
    }

    /// <summary>
    /// 从节点列表 JSON 中提取去重的工作节点标识
    /// </summary>
    /// <param name="workersPayload">节点列表 JSON</param>
    /// <returns>工作节点标识列表</returns>
    private static List<string> ExtractWorkerIds(JsonElement? workersPayload)
    {
        var list = new List<string>();
        if (workersPayload is not { } root)
        {
            return list;
        }

        JsonElement array = default;
        if (root.ValueKind == JsonValueKind.Array)
        {
            array = root;
        }
        else if (root.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in root.EnumerateObject())
            {
                if (prop.Value.ValueKind == JsonValueKind.Array && prop.Name is "items" or "workers")
                {
                    array = prop.Value;
                    break;
                }
            }
        }

        if (array.ValueKind != JsonValueKind.Array)
        {
            return list;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in array.EnumerateArray())
        {
            if (MaguireJsonHelpers.ReadString(item, "workerId", "id") is { Length: > 0 } id && seen.Add(id))
            {
                list.Add(id);
            }
        }

        return list;
    }
}

/// <summary>
/// 排空前预览目标工作节点的在途任务与持有的分区
/// </summary>
/// <param name="gateway">运行时网关</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.ClusterManage)]
public sealed class PreviewMgWorkerDrain(MaguireRuntimeGateway gateway) : IOperation<MgWorkerDrainRequest, MgWorkerDrainPreviewResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-cluster.drain-preview";

    /// <inheritdoc />
    public async ValueTask<Result<MgWorkerDrainPreviewResponse>> HandleAsync(MgWorkerDrainRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var ct = context.CancellationToken;
        var workerId = request.WorkerId.Trim();

        var resolved = await gateway.ResolveRuntimeAsync(request.RuntimeCode, ct, MaguireOwnership.OwnerOf(context)).ConfigureAwait(false);
        if (!resolved.TryGetValue(out var runtime))
        {
            return new MgWorkerDrainPreviewResponse(
                request.RuntimeCode?.Trim() ?? "none",
                workerId,
                MaguireCoverage.Unreachable,
                DateTimeOffset.UtcNow,
                null,
                null,
                resolved.Error?.Code ?? MaguireErrors.RuntimeNotFound);
        }

        // 先解析一次运行时，后续并发纯 HTTP 请求避免 Npgsql 并发命令异常
        var activityTask = gateway.GetAsync(runtime, $"/v1/workers/{Uri.EscapeDataString(workerId)}/activity", ct);
        var partsTask = gateway.GetAsync(runtime, "/v1/partitions", ct);
        await Task.WhenAll(activityTask, partsTask).ConfigureAwait(false);

        var activity = activityTask.Result;
        var parts = partsTask.Result;
        return new MgWorkerDrainPreviewResponse(
            activity.RuntimeCode,
            workerId,
            MaguireRuntimeGateway.CombineCoverage([activity.Coverage, parts.Coverage]),
            activity.SampledAtUtc,
            activity.Payload,
            parts.Payload,
            activity.ErrorMessage ?? parts.ErrorMessage);
    }
}

/// <summary>
/// 向运行时发送工作节点排空指令
/// </summary>
/// <param name="gateway">运行时网关</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.ClusterManage)]
public sealed class DrainMgClusterWorker(MaguireRuntimeGateway gateway) : IOperation<MgWorkerDrainRequest, MgWorkerDrainResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-cluster.drain";

    /// <inheritdoc />
    public async ValueTask<Result<MgWorkerDrainResponse>> HandleAsync(MgWorkerDrainRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var workerId = request.WorkerId.Trim();

        var body = new JsonObject();
        if (!string.IsNullOrWhiteSpace(request.Reason))
        {
            body["reason"] = request.Reason.Trim();
        }

        var path = $"/v1/workers/{Uri.EscapeDataString(workerId)}/drain";
        var resp = await gateway.MutateRuntimeAsync(request.RuntimeCode, HttpMethod.Post, path, body.ToJsonString(), context.CancellationToken, ownerTenantId: MaguireOwnership.OwnerOf(context)).ConfigureAwait(false);
        if (!resp.TryGetValue(out var data))
        {
            return resp.Error!;
        }

        return new MgWorkerDrainResponse(data.RuntimeCode, workerId, data.HttpStatus, data.SampledAtUtc, data.Payload);
    }
}

/// <summary>
/// 手动触发运行时集群 HRW 分片均衡
/// </summary>
/// <param name="gateway">运行时网关</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.ClusterManage)]
public sealed class RebalanceMgCluster(MaguireRuntimeGateway gateway) : IOperation<MgClusterRebalanceRequest, MgClusterRebalanceResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-cluster.rebalance";

    /// <inheritdoc />
    public async ValueTask<Result<MgClusterRebalanceResponse>> HandleAsync(MgClusterRebalanceRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        // 显式指定运行时编码并转发空对象体至重均衡端点
        var resp = await gateway.MutateRuntimeAsync(
            request.RuntimeCode,
            HttpMethod.Post,
            "/v1/cluster/rebalance",
            "{}",
            context.CancellationToken,
            ownerTenantId: MaguireOwnership.OwnerOf(context)).ConfigureAwait(false);
        if (!resp.TryGetValue(out var data))
        {
            return resp.Error!;
        }

        return new MgClusterRebalanceResponse(data.RuntimeCode, data.HttpStatus, data.SampledAtUtc, data.Payload);
    }
}
