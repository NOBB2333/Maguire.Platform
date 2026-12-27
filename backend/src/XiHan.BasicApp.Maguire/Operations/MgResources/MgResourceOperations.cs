// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using XiHan.BasicApp.Maguire.Infrastructure;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Primitives;

namespace XiHan.BasicApp.Maguire.Operations.MgResources;

/// <summary>
/// 查询目标运行时的资源、配额与浏览器会话快照
/// </summary>
/// <param name="gateway">运行时网关</param>
[Operation(Id, Stability = Stability.Preview, ReadOnly = true, Expose = Expose.Http, Permission = MaguirePermissions.ResourcesRead)]
public sealed class GetMgResourcesSnapshot(MaguireRuntimeGateway gateway) : IOperation<MgResourcesSnapshotRequest, MgResourcesSnapshotResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-resources.snapshot";

    /// <inheritdoc />
    public async ValueTask<Result<MgResourcesSnapshotResponse>> HandleAsync(MgResourcesSnapshotRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var path = MaguireJsonHelpers.BuildPathWithQuery("/v1/resources/snapshot", ("runId", request.RunId));
        var resp = await gateway.QueryRuntimeAsync(request.RuntimeCode, path, context.CancellationToken, request.TargetTenantId, MaguireOwnership.OwnerOf(context)).ConfigureAwait(false);

        return new MgResourcesSnapshotResponse(
            resp.RuntimeCode,
            resp.Coverage,
            resp.HttpStatus,
            resp.SampledAtUtc,
            resp.Payload,
            resp.ErrorMessage);
    }
}

/// <summary>
/// 分析运行时资源排队等待与阻塞瓶颈
/// </summary>
/// <param name="gateway">运行时网关</param>
[Operation(Id, Stability = Stability.Preview, ReadOnly = true, Expose = Expose.Http, Permission = MaguirePermissions.ResourcesRead)]
public sealed class GetMgResourcesBlocking(MaguireRuntimeGateway gateway) : IOperation<MgResourcesSnapshotRequest, MgResourcesBlockingResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-resources.blocking";

    /// <inheritdoc />
    public async ValueTask<Result<MgResourcesBlockingResponse>> HandleAsync(MgResourcesSnapshotRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var ct = context.CancellationToken;

        var resolved = await gateway.ResolveRuntimeAsync(request.RuntimeCode, ct, MaguireOwnership.OwnerOf(context)).ConfigureAwait(false);
        if (!resolved.TryGetValue(out var runtime))
        {
            return new MgResourcesBlockingResponse(
                request.RuntimeCode?.Trim() ?? "none",
                MaguireCoverage.Unreachable,
                DateTimeOffset.UtcNow,
                null,
                null,
                null,
                null,
                resolved.Error?.Code ?? MaguireErrors.RuntimeNotFound,
                []);
        }

        // 先解析一次运行时，后续并发查询资源快照与等待直方图
        var snapPath = MaguireJsonHelpers.BuildPathWithQuery("/v1/resources/snapshot", ("runId", request.RunId));
        var histPath = string.IsNullOrWhiteSpace(request.RunId)
            ? "/v1/cluster/wait-age-histogram"
            : $"/v1/runs/{Uri.EscapeDataString(request.RunId.Trim())}/wait-age-histogram";
        var snapTask = gateway.GetAsync(runtime, snapPath, ct, request.TargetTenantId);
        var histTask = gateway.GetAsync(runtime, histPath, ct, request.TargetTenantId);
        await Task.WhenAll(snapTask, histTask).ConfigureAwait(false);

        var resp = snapTask.Result;
        var hist = histTask.Result;
        var entries = ExtractBlockingEntries(resp.Payload);
        var scopeWaiters = entries.Count > 0 ? entries.Sum(static e => e.CurrentWaiting) : (long?)null;
        var httpWaiters = MaguireJsonHelpers.ReadNestedInt64(resp.Payload, "httpWaiters", "currentWaiting");
        var byteWaiters = MaguireJsonHelpers.ReadNestedInt64(resp.Payload, "byteWaiters", "currentWaiting");
        var waiters = MaguireJsonHelpers.ReadInt64(resp.Payload, "totalHttpWaiters", "waiterCount", "blockedWaiters", "totalWaiters")
            ?? ((httpWaiters is not null || byteWaiters is not null) ? (httpWaiters ?? 0) + (byteWaiters ?? 0) : scopeWaiters);
        var browsers = MaguireJsonHelpers.ReadNestedInt64(resp.Payload, "browserSessions", "activeSessionCount")
            ?? MaguireJsonHelpers.ReadInt64(resp.Payload, "browserActiveSessions", "activeBrowserSessions");
        var waitMs = MaguireJsonHelpers.ReadDouble(hist.Payload, "oldestWaitingMs")
            ?? MaguireJsonHelpers.ReadDouble(resp.Payload, "queueWaitMs", "maxWaitAgeMs", "p95WaitMs");

        return new MgResourcesBlockingResponse(
            resp.RuntimeCode,
            MaguireRuntimeGateway.CombineCoverage([resp.Coverage, hist.Coverage]),
            resp.SampledAtUtc,
            waiters,
            browsers,
            waitMs,
            resp.Payload,
            resp.ErrorMessage ?? hist.ErrorMessage,
            entries);
    }

    /// <summary>
    /// 从资源快照的 scopes 与 waiters 字段提取结构化阻塞条目
    /// </summary>
    /// <param name="snapshot">资源快照 JSON</param>
    /// <returns>按当前等待数降序排列的阻塞条目列表</returns>
    private static List<MgResourceBlockingEntry> ExtractBlockingEntries(JsonElement? snapshot)
    {
        var entries = new List<MgResourceBlockingEntry>();
        if (snapshot is not { ValueKind: JsonValueKind.Object } root)
        {
            return entries;
        }

        JsonElement scopesArray = default;
        foreach (var prop in root.EnumerateObject())
        {
            if (string.Equals(prop.Name, "scopes", StringComparison.OrdinalIgnoreCase) && prop.Value.ValueKind == JsonValueKind.Array)
            {
                scopesArray = prop.Value;
                break;
            }
        }

        if (scopesArray.ValueKind != JsonValueKind.Array)
        {
            return entries;
        }

        foreach (var item in scopesArray.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var currentWaiting = MaguireJsonHelpers.ReadNestedInt64(item, "waiters", "currentWaiting") ?? 0;
            var totalWaitCount = MaguireJsonHelpers.ReadNestedInt64(item, "waiters", "totalWaitCount") ?? 0;
            var cumulativeWaitMs = MaguireJsonHelpers.ReadObject(item, "waiters") is { } waitersObj
                ? MaguireJsonHelpers.ReadDouble(waitersObj, "cumulativeWaitMs") ?? 0.0
                : 0.0;
            entries.Add(new MgResourceBlockingEntry(
                MaguireJsonHelpers.ReadString(item, "scope") ?? "Unknown",
                MaguireJsonHelpers.ReadString(item, "scopeId") ?? string.Empty,
                MaguireJsonHelpers.ReadString(item, "enforcementState") ?? "Unknown",
                MaguireJsonHelpers.ReadString(item, "primaryWaitCondition") ?? "None",
                currentWaiting,
                totalWaitCount,
                cumulativeWaitMs,
                (int?)MaguireJsonHelpers.ReadInt64(item, "maxConcurrency"),
                (int?)MaguireJsonHelpers.ReadInt64(item, "inUseConcurrency"),
                (int?)MaguireJsonHelpers.ReadInt64(item, "frozenConcurrency"),
                (int?)MaguireJsonHelpers.ReadInt64(item, "availableConcurrency")));
        }

        entries.Sort(static (a, b) =>
        {
            var cmp = b.CurrentWaiting.CompareTo(a.CurrentWaiting);
            return cmp != 0 ? cmp : b.TotalWaitCount.CompareTo(a.TotalWaitCount);
        });
        return entries;
    }
}

/// <summary>
/// 在线热更新运行时资源限额策略
/// </summary>
/// <param name="gateway">运行时网关</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.ResourcesManage)]
public sealed class PatchMgResourcePolicy(MaguireRuntimeGateway gateway) : IOperation<PatchMgResourcePolicyRequest, PatchMgResourcePolicyResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-resources.patch-policy";

    /// <inheritdoc />
    public async ValueTask<Result<PatchMgResourcePolicyResponse>> HandleAsync(PatchMgResourcePolicyRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var json = MaguireJsonHelpers.EnsureValidJson(request.PolicyPatchJson, "policyPatchJson", JsonValueKind.Object);
        if (!json.TryGetValue(out var payload))
        {
            return json.Error!;
        }

        var scope = request.Scope.Trim();
        var scopeId = request.ScopeId.Trim();
        var path = $"/v1/resource-policies/{Uri.EscapeDataString(scope)}/{Uri.EscapeDataString(scopeId)}";
        var resp = await gateway.MutateRuntimeAsync(request.RuntimeCode, HttpMethod.Patch, path, payload, context.CancellationToken, request.TargetTenantId, MaguireOwnership.OwnerOf(context)).ConfigureAwait(false);
        if (!resp.TryGetValue(out var data))
        {
            return resp.Error!;
        }

        return new PatchMgResourcePolicyResponse(data.RuntimeCode, scope, scopeId, data.HttpStatus, data.SampledAtUtc, data.Payload);
    }
}
