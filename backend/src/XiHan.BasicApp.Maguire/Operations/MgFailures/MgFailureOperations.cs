// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using XiHan.BasicApp.Maguire.Infrastructure;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Primitives;

namespace XiHan.BasicApp.Maguire.Operations.MgFailures;

/// <summary>
/// 查询目标运行时的失败任务目录
/// </summary>
/// <param name="gateway">运行时网关</param>
[Operation(Id, Stability = Stability.Preview, ReadOnly = true, Expose = Expose.Http, Permission = MaguirePermissions.FailuresRead)]
public sealed class ListMgFailures(MaguireRuntimeGateway gateway) : IOperation<MgFailuresListRequest, MgFailuresListResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-failures.list";

    /// <inheritdoc />
    public async ValueTask<Result<MgFailuresListResponse>> HandleAsync(MgFailuresListRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        // 仅转发运行时 /v1/failures 支持的筛选参数，不再转发不支持的 errorCategory
        var path = MaguireJsonHelpers.BuildPathWithQuery(
            "/v1/failures",
            ("mode", request.Mode),
            ("tenantId", request.TargetTenantId),
            ("runId", request.RunId),
            ("spiderId", request.SpiderId),
            ("businessKey", request.BusinessKey),
            ("eventKind", request.EventKind),
            ("cursor", request.Cursor),
            ("includeSummary", "true"),
            ("limit", Math.Clamp(request.Limit, 1, 200).ToString(CultureInfo.InvariantCulture)));
        var response = await gateway.QueryRuntimeAsync(request.RuntimeCode, path, context.CancellationToken, request.TargetTenantId, MaguireOwnership.OwnerOf(context)).ConfigureAwait(false);

        return new MgFailuresListResponse(
            response.RuntimeCode,
            response.Coverage,
            response.HttpStatus,
            response.SampledAtUtc,
            response.Payload,
            response.ErrorMessage);
    }
}

/// <summary>
/// 查询单个任务的全部执行尝试记录
/// </summary>
/// <param name="gateway">运行时网关</param>
[Operation(Id, Stability = Stability.Preview, ReadOnly = true, Expose = Expose.Http, Permission = MaguirePermissions.FailuresRead)]
public sealed class GetMgTaskAttempts(MaguireRuntimeGateway gateway) : IOperation<MgTaskAttemptsRequest, MgTaskAttemptsResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-failures.attempts";

    /// <inheritdoc />
    public async ValueTask<Result<MgTaskAttemptsResponse>> HandleAsync(MgTaskAttemptsRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var taskId = request.TaskId.Trim();

        var path = $"/v1/tasks/{Uri.EscapeDataString(taskId)}/attempts";
        var response = await gateway.QueryRuntimeAsync(request.RuntimeCode, path, context.CancellationToken, request.TargetTenantId, MaguireOwnership.OwnerOf(context)).ConfigureAwait(false);

        return new MgTaskAttemptsResponse(
            response.RuntimeCode,
            taskId,
            response.Coverage,
            response.HttpStatus,
            response.SampledAtUtc,
            response.Payload,
            response.ErrorMessage);
    }
}

/// <summary>
/// 干跑预览符合条件的待重放失败任务
/// </summary>
/// <param name="gateway">运行时网关</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.FailuresManage)]
public sealed class PreviewMgFailureReplay(MaguireRuntimeGateway gateway) : IOperation<PreviewMgReplayRequest, PreviewMgReplayResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-failures.preview-replay";

    /// <inheritdoc />
    public async ValueTask<Result<PreviewMgReplayResponse>> HandleAsync(PreviewMgReplayRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        // 仅转发运行时支持的筛选参数并显式请求 summary
        var path = MaguireJsonHelpers.BuildPathWithQuery(
            "/v1/failures",
            ("mode", request.Mode),
            ("tenantId", request.TargetTenantId),
            ("runId", request.RunId),
            ("spiderId", request.SpiderId),
            ("businessKey", request.BusinessKey),
            ("eventKind", request.EventKind),
            ("includeSummary", "true"),
            ("limit", Math.Clamp(request.MaxTasks, 1, 200).ToString(CultureInfo.InvariantCulture)));
        var response = await gateway.QueryRuntimeAsync(request.RuntimeCode, path, context.CancellationToken, request.TargetTenantId, MaguireOwnership.OwnerOf(context)).ConfigureAwait(false);

        var taskIds = ExtractTaskIds(response.Payload);
        var total = (int)(MaguireJsonHelpers.ReadNestedInt64(response.Payload, "summary", "totalCount")
            ?? MaguireJsonHelpers.ReadInt64(response.Payload, "total", "totalCount", "matchingCount")
            ?? taskIds.Count);

        return new PreviewMgReplayResponse(
            response.RuntimeCode,
            response.Coverage,
            response.SampledAtUtc,
            total,
            taskIds,
            response.Payload,
            response.ErrorMessage);
    }

    /// <summary>
    /// 从远端失败目录 JSON 提取任务标识列表
    /// </summary>
    /// <param name="payload">远端返回的 JSON 元素</param>
    /// <returns>去重后的任务标识列表</returns>
    private static List<string> ExtractTaskIds(JsonElement? payload)
    {
        var list = new List<string>();
        if (payload is not { } root)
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
                if (prop.Value.ValueKind == JsonValueKind.Array && prop.Name is "items" or "failures" or "tasks")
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

        foreach (var item in array.EnumerateArray())
        {
            if (MaguireJsonHelpers.ReadString(item, "taskId", "id") is { Length: > 0 } id)
            {
                list.Add(id);
            }
        }

        return list;
    }
}

/// <summary>
/// 对选中的失败任务逐项执行重放
/// </summary>
/// <param name="gateway">运行时网关</param>
/// <param name="clock">时间源</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.FailuresManage)]
public sealed class ExecuteMgFailureReplay(MaguireRuntimeGateway gateway, TimeProvider clock) : IOperation<ExecuteMgReplayRequest, ExecuteMgReplayResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-failures.execute-replay";

    /// <inheritdoc />
    public async ValueTask<Result<ExecuteMgReplayResponse>> HandleAsync(ExecuteMgReplayRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var ct = context.CancellationToken;

        var targetTaskIds = request.TaskIds
            .Where(static id => !string.IsNullOrWhiteSpace(id))
            .Select(static id => id.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (targetTaskIds.Count == 0)
        {
            return Error.Validation(MaguireErrors.ArgumentInvalid, MaguireMessages.ArgumentInvalid, MessageArguments.Of(("field", "taskIds")));
        }

        var resolved = await gateway.ResolveRuntimeForWriteAsync(request.RuntimeCode, ct, MaguireOwnership.OwnerOf(context)).ConfigureAwait(false);
        if (!resolved.TryGetValue(out var runtime))
        {
            return resolved.Error!;
        }

        var body = new JsonObject { ["reason"] = string.IsNullOrWhiteSpace(request.Reason) ? "operator_replay" : request.Reason.Trim() }.ToJsonString();
        var outcomes = new List<MgReplayTaskOutcome>(targetTaskIds.Count);
        var succeeded = 0;

        foreach (var taskId in targetTaskIds)
        {
            var path = $"/v1/tasks/{Uri.EscapeDataString(taskId)}/replay";
            var resp = await gateway.SendAsync(runtime, HttpMethod.Post, path, body, ct).ConfigureAwait(false);
            if (resp.IsSuccess)
            {
                succeeded++;
            }

            outcomes.Add(new MgReplayTaskOutcome(taskId, resp.IsSuccess, resp.HttpStatus, resp.ErrorMessage));
        }

        return new ExecuteMgReplayResponse(
            runtime.RuntimeCode,
            succeeded,
            outcomes.Count - succeeded,
            clock.GetUtcNow(),
            outcomes);
    }
}
