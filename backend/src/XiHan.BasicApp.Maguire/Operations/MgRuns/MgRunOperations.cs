// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using XiHan.BasicApp.Maguire.Infrastructure;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Primitives;

namespace XiHan.BasicApp.Maguire.Operations.MgRuns;

/// <summary>
/// 查询目标运行时的采集运行列表
/// </summary>
/// <param name="gateway">运行时网关</param>
[Operation(Id, Stability = Stability.Preview, ReadOnly = true, Expose = Expose.Http, Permission = MaguirePermissions.RunsRead)]
public sealed class ListMgRuns(MaguireRuntimeGateway gateway) : IOperation<MgRunsListRequest, MgRunsListResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-runs.list";

    /// <inheritdoc />
    public async ValueTask<Result<MgRunsListResponse>> HandleAsync(MgRunsListRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var path = MaguireJsonHelpers.BuildPathWithQuery(
            "/v1/runs",
            ("tenantId", request.TargetTenantId),
            ("spiderId", request.SpiderId),
            ("state", request.State),
            ("cursor", request.Cursor),
            ("limit", Math.Clamp(request.Limit, 1, 200).ToString(CultureInfo.InvariantCulture)));
        var response = await gateway.QueryRuntimeAsync(request.RuntimeCode, path, context.CancellationToken, request.TargetTenantId, MaguireOwnership.OwnerOf(context)).ConfigureAwait(false);

        return new MgRunsListResponse(
            response.RuntimeCode,
            response.Coverage,
            response.HttpStatus,
            response.SampledAtUtc,
            response.Payload,
            response.ErrorMessage);
    }
}

/// <summary>
/// 查询单次运行的详情、进度、任务与执行节点
/// </summary>
/// <param name="gateway">运行时网关</param>
[Operation(Id, Stability = Stability.Preview, ReadOnly = true, Expose = Expose.Http, HttpRoute = "GET /mg-runs/{runId}", Permission = MaguirePermissions.RunsRead)]
public sealed class GetMgRun(MaguireRuntimeGateway gateway) : IOperation<MgRunIdRequest, MgRunDetailResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-runs.get";

    /// <inheritdoc />
    public async ValueTask<Result<MgRunDetailResponse>> HandleAsync(MgRunIdRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var ct = context.CancellationToken;
        var runId = request.RunId.Trim();
        var encoded = Uri.EscapeDataString(runId);

        var resolved = await gateway.ResolveRuntimeAsync(request.RuntimeCode, ct, MaguireOwnership.OwnerOf(context)).ConfigureAwait(false);
        if (!resolved.TryGetValue(out var runtime))
        {
            return new MgRunDetailResponse(
                request.RuntimeCode?.Trim() ?? "none",
                runId,
                MaguireCoverage.Unreachable,
                DateTimeOffset.UtcNow,
                null,
                null,
                null,
                null,
                resolved.Error?.Code ?? MaguireErrors.RuntimeNotFound);
        }

        // 先解析一次运行时，后续并发纯 HTTP 请求避免 Npgsql 并发命令异常
        var runTask = gateway.GetAsync(runtime, $"/v1/runs/{encoded}", ct, request.TargetTenantId);
        var progressTask = gateway.GetAsync(runtime, $"/v1/runs/{encoded}/progress", ct, request.TargetTenantId);
        var tasksTask = gateway.GetAsync(runtime, $"/v1/runs/{encoded}/tasks", ct, request.TargetTenantId);
        var workersTask = gateway.GetAsync(runtime, $"/v1/runs/{encoded}/workers", ct, request.TargetTenantId);
        await Task.WhenAll(runTask, progressTask, tasksTask, workersTask).ConfigureAwait(false);

        var runResp = runTask.Result;
        var progressResp = progressTask.Result;
        var tasksResp = tasksTask.Result;
        var workersResp = workersTask.Result;

        var coverage = MaguireRuntimeGateway.CombineCoverage([runResp.Coverage, progressResp.Coverage, tasksResp.Coverage, workersResp.Coverage]);
        return new MgRunDetailResponse(
            runResp.RuntimeCode,
            runId,
            coverage,
            runResp.SampledAtUtc,
            runResp.Payload,
            progressResp.Payload,
            tasksResp.Payload,
            workersResp.Payload,
            runResp.ErrorMessage ?? progressResp.ErrorMessage);
    }
}

/// <summary>
/// 向目标运行时创建新的采集运行
/// </summary>
/// <param name="gateway">运行时网关</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.RunsManage)]
public sealed class CreateMgRun(MaguireRuntimeGateway gateway) : IOperation<CreateMgRunRequest, MgRunMutationResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-runs.create";

    /// <inheritdoc />
    public async ValueTask<Result<MgRunMutationResponse>> HandleAsync(CreateMgRunRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var json = MaguireJsonHelpers.EnsureValidJson(request.PayloadJson, "payloadJson", JsonValueKind.Object);
        if (!json.TryGetValue(out var rawPayload))
        {
            return json.Error!;
        }

        var normalized = NormalizeCreateRunPayload(rawPayload, request.TargetTenantId);
        if (!normalized.TryGetValue(out var payload))
        {
            return normalized.Error!;
        }

        var resp = await gateway.MutateRuntimeAsync(request.RuntimeCode, HttpMethod.Post, "/v1/runs", payload, context.CancellationToken, ownerTenantId: MaguireOwnership.OwnerOf(context)).ConfigureAwait(false);
        if (!resp.TryGetValue(out var data))
        {
            return resp.Error!;
        }

        var createdRunId = MaguireJsonHelpers.ReadString(data.Payload, "runId", "id");
        return BuildRunMutationResponse(data, createdRunId, "create");
    }

    /// <summary>
    /// 将创建运行请求体规范化为运行时精确契约
    /// </summary>
    /// <param name="rawJson">原始请求 JSON</param>
    /// <param name="targetTenantId">可选目标租户</param>
    /// <returns>规范化后的 JSON 字符串或校验错误</returns>
    internal static Result<string> NormalizeCreateRunPayload(string rawJson, string? targetTenantId)
    {
        if (JsonNode.Parse(rawJson) is not JsonObject source)
        {
            return Error.Validation(MaguireErrors.JsonInvalid, MaguireMessages.JsonInvalid, MessageArguments.Of(("field", "payloadJson")));
        }

        var spiderId = ReadNodeString(source, "spiderId");
        if (string.IsNullOrWhiteSpace(spiderId))
        {
            return Error.Validation(MaguireErrors.ArgumentInvalid, MaguireMessages.ArgumentInvalid, MessageArguments.Of(("field", "spiderId")));
        }

        var body = new JsonObject
        {
            ["spiderId"] = spiderId.Trim(),
        };

        CopyStringIfPresent(source, body, "solutionId");
        CopyStringIfPresent(source, body, "spiderVersion");
        CopyStringIfPresent(source, body, "initialState");
        CopyStringIfPresent(source, body, "idempotencyKey");
        CopyStringIfPresent(source, body, "sourceKind");
        CopyStringIfPresent(source, body, "planId");

        var tenantId = ReadNodeString(source, "tenantId") ?? targetTenantId;
        if (!string.IsNullOrWhiteSpace(tenantId))
        {
            body["tenantId"] = tenantId.Trim();
        }

        if ((ReadNodeBool(source, "sealInput") ?? ReadNodeBool(source, "seal")) is { } sealInput)
        {
            body["sealInput"] = sealInput;
        }

        // 原样透传分布式运行路由策略（strategy、targetZones、targetWorkerIds）
        if (TryGetNode(source, "routingPolicy", out var routingPolicyNode) && routingPolicyNode is not null)
        {
            body["routingPolicy"] = routingPolicyNode.DeepClone();
        }

        var tasksResult = BuildTasksArray(source, allowEmpty: true);
        if (!tasksResult.TryGetValue(out var tasks))
        {
            return tasksResult.Error!;
        }

        if (tasks.Count > 0)
        {
            body["tasks"] = tasks;
        }

        return body.ToJsonString();
    }

    /// <summary>
    /// 从任务数组或单任务便捷字段构建运行时任务列表
    /// </summary>
    /// <param name="source">源 JSON 对象</param>
    /// <param name="allowEmpty">是否允许为空数组</param>
    /// <returns>规范化任务数组或校验错误</returns>
    internal static Result<JsonArray> BuildTasksArray(JsonObject source, bool allowEmpty)
    {
        var tasks = new JsonArray();
        if (TryGetNode(source, "tasks", out var tasksNode) && tasksNode is not null)
        {
            if (tasksNode is not JsonArray rawArray)
            {
                return Error.Validation(MaguireErrors.JsonInvalid, MaguireMessages.JsonInvalid, MessageArguments.Of(("field", "tasks")));
            }

            foreach (var item in rawArray)
            {
                if (item is not JsonObject itemObj)
                {
                    return Error.Validation(MaguireErrors.JsonInvalid, MaguireMessages.JsonInvalid, MessageArguments.Of(("field", "tasks")));
                }

                var normalized = NormalizeTaskItem(itemObj);
                if (!normalized.TryGetValue(out var task))
                {
                    return normalized.Error!;
                }

                tasks.Add(task);
            }
        }
        else
        {
            var singleOp = ReadNodeString(source, "operationName")
                ?? ReadNodeString(source, "operation")
                ?? ReadNodeString(source, "targetName");
            var hasInput = TryGetNode(source, "input", out var inputNode) && inputNode is not null;
            if (!string.IsNullOrWhiteSpace(singleOp) || hasInput)
            {
                if (string.IsNullOrWhiteSpace(singleOp))
                {
                    return Error.Validation(MaguireErrors.ArgumentInvalid, MaguireMessages.ArgumentInvalid, MessageArguments.Of(("field", "operationName")));
                }

                var task = new JsonObject
                {
                    ["kind"] = "Operation",
                    ["targetName"] = singleOp.Trim(),
                };
                if (hasInput)
                {
                    task["input"] = inputNode!.DeepClone();
                }

                CopyStringIfPresent(source, task, "sourceId");
                CopyStringIfPresent(source, task, "authorizationScope");
                CopyStringIfPresent(source, task, "businessKey");
                tasks.Add(task);
            }
        }

        if (!allowEmpty && tasks.Count == 0)
        {
            return Error.Validation(MaguireErrors.ArgumentInvalid, MaguireMessages.ArgumentInvalid, MessageArguments.Of(("field", "tasks")));
        }

        return tasks;
    }

    /// <summary>
    /// 规范化单个任务提交项并保留输入载荷
    /// </summary>
    /// <param name="item">原始任务 JSON 对象</param>
    /// <returns>规范化任务节点或校验错误</returns>
    internal static Result<JsonObject> NormalizeTaskItem(JsonObject item)
    {
        var uri = ReadNodeString(item, "uri");
        var kind = ReadNodeString(item, "kind") ?? (string.IsNullOrWhiteSpace(uri) ? "Operation" : "Handler");
        var targetName = ReadNodeString(item, "targetName")
            ?? ReadNodeString(item, "operationName")
            ?? ReadNodeString(item, "operation");
        if (string.Equals(kind, "Operation", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(targetName))
        {
            return Error.Validation(MaguireErrors.ArgumentInvalid, MaguireMessages.ArgumentInvalid, MessageArguments.Of(("field", "targetName")));
        }

        var task = new JsonObject
        {
            ["kind"] = kind,
        };
        if (!string.IsNullOrWhiteSpace(targetName))
        {
            task["targetName"] = targetName.Trim();
        }

        if (TryGetNode(item, "input", out var inputNode) && inputNode is not null)
        {
            task["input"] = inputNode.DeepClone();
        }

        CopyStringIfPresent(item, task, "method");
        CopyStringIfPresent(item, task, "uri");
        CopyStringIfPresent(item, task, "businessKey");
        CopyStringIfPresent(item, task, "sourceId");
        CopyStringIfPresent(item, task, "authorizationScope");
        CopyStringIfPresent(item, task, "sessionAffinityKey");
        CopyStringIfPresent(item, task, "dedupScopeKind");
        CopyStringIfPresent(item, task, "schemaId");

        if (TryGetNode(item, "priority", out var prio) && prio is not null)
        {
            task["priority"] = prio.DeepClone();
        }

        if (TryGetNode(item, "dedupEnabled", out var dedup) && dedup is not null)
        {
            task["dedupEnabled"] = dedup.DeepClone();
        }

        if (TryGetNode(item, "maxAttempts", out var maxAttempts) && maxAttempts is not null)
        {
            task["maxAttempts"] = maxAttempts.DeepClone();
        }

        return task;
    }

    /// <summary>
    /// 从运行时写操作响应构建统一返回值
    /// </summary>
    /// <param name="data">网关响应</param>
    /// <param name="runId">运行标识</param>
    /// <param name="action">动作名称</param>
    /// <returns>携带真实状态与命令版本号的响应</returns>
    internal static MgRunMutationResponse BuildRunMutationResponse(RuntimeGatewayResponse data, string? runId, string action)
        => new(
            data.RuntimeCode,
            runId,
            action,
            data.HttpStatus,
            data.SampledAtUtc,
            data.Payload,
            MaguireJsonHelpers.ReadString(data.Payload, "state"),
            MaguireJsonHelpers.ReadString(data.Payload, "pauseMode", "mode"),
            MaguireJsonHelpers.ReadInt64(data.Payload, "commandRevision"),
            MaguireJsonHelpers.ReadBool(data.Payload, "isBarrierCompleted"));

    /// <summary>
    /// 按不区分大小写的方式读取 JSON 对象子节点
    /// </summary>
    /// <param name="obj">源 JSON 对象</param>
    /// <param name="name">属性名</param>
    /// <param name="value">输出节点</param>
    /// <returns>命中属性返回真</returns>
    private static bool TryGetNode(JsonObject obj, string name, out JsonNode? value)
    {
        foreach (var pair in obj)
        {
            if (string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase))
            {
                value = pair.Value;
                return true;
            }
        }

        value = null;
        return false;
    }

    /// <summary>
    /// 从 JSON 对象读取字符串属性
    /// </summary>
    /// <param name="obj">源 JSON 对象</param>
    /// <param name="name">属性名</param>
    /// <returns>非空字符串或空</returns>
    private static string? ReadNodeString(JsonObject obj, string name)
        => TryGetNode(obj, name, out var node) && node is JsonValue val && val.TryGetValue<string>(out var text) ? text : null;

    /// <summary>
    /// 从 JSON 对象读取布尔属性
    /// </summary>
    /// <param name="obj">源 JSON 对象</param>
    /// <param name="name">属性名</param>
    /// <returns>布尔值或空</returns>
    private static bool? ReadNodeBool(JsonObject obj, string name)
        => TryGetNode(obj, name, out var node) && node is JsonValue val && val.TryGetValue<bool>(out var flag) ? flag : null;

    /// <summary>
    /// 若源对象包含非空字符串属性则复制到目标对象
    /// </summary>
    /// <param name="source">源对象</param>
    /// <param name="target">目标对象</param>
    /// <param name="name">属性名</param>
    private static void CopyStringIfPresent(JsonObject source, JsonObject target, string name)
    {
        if (ReadNodeString(source, name) is { } value && !string.IsNullOrWhiteSpace(value))
        {
            target[name] = value.Trim();
        }
    }
}

/// <summary>
/// 向指定采集运行追加新任务
/// </summary>
/// <param name="gateway">运行时网关</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.RunsManage)]
public sealed class AppendMgRunTasks(MaguireRuntimeGateway gateway) : IOperation<AppendMgRunTasksRequest, MgRunMutationResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-runs.append";

    /// <inheritdoc />
    public async ValueTask<Result<MgRunMutationResponse>> HandleAsync(AppendMgRunTasksRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var json = MaguireJsonHelpers.EnsureValidJson(request.PayloadJson, "payloadJson");
        if (!json.TryGetValue(out var rawPayload))
        {
            return json.Error!;
        }

        JsonObject body;
        var parsed = JsonNode.Parse(rawPayload);
        if (parsed is JsonArray arrayNode)
        {
            var wrapper = new JsonObject { ["tasks"] = arrayNode.DeepClone() };
            var tasksResult = CreateMgRun.BuildTasksArray(wrapper, allowEmpty: false);
            if (!tasksResult.TryGetValue(out var tasks))
            {
                return tasksResult.Error!;
            }

            body = new JsonObject { ["tasks"] = tasks, ["seal"] = false };
        }
        else if (parsed is JsonObject sourceObj)
        {
            var tasksResult = CreateMgRun.BuildTasksArray(sourceObj, allowEmpty: false);
            if (!tasksResult.TryGetValue(out var tasks))
            {
                return tasksResult.Error!;
            }

            var seal = false;
            foreach (var pair in sourceObj)
            {
                if (pair.Key is "seal" or "sealInput" && pair.Value is JsonValue v && v.TryGetValue<bool>(out var flag))
                {
                    seal = flag;
                    break;
                }
            }

            body = new JsonObject { ["tasks"] = tasks, ["seal"] = seal };
        }
        else
        {
            return Error.Validation(MaguireErrors.JsonInvalid, MaguireMessages.JsonInvalid, MessageArguments.Of(("field", "payloadJson")));
        }

        var runId = request.RunId.Trim();
        var path = $"/v1/runs/{Uri.EscapeDataString(runId)}/tasks";
        var resp = await gateway.MutateRuntimeAsync(request.RuntimeCode, HttpMethod.Post, path, body.ToJsonString(), context.CancellationToken, ownerTenantId: MaguireOwnership.OwnerOf(context)).ConfigureAwait(false);
        if (!resp.TryGetValue(out var data))
        {
            return resp.Error!;
        }

        return CreateMgRun.BuildRunMutationResponse(data, runId, "append");
    }
}

/// <summary>
/// 暂停正在执行的采集运行
/// </summary>
/// <param name="gateway">运行时网关</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.RunsManage)]
public sealed class PauseMgRun(MaguireRuntimeGateway gateway) : IOperation<MgRunControlRequest, MgRunMutationResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-runs.pause";

    /// <inheritdoc />
    public ValueTask<Result<MgRunMutationResponse>> HandleAsync(MgRunControlRequest request, InvocationContext context)
        => SendRunControlAsync(gateway, request, "pause", context);

    /// <summary>
    /// 发送暂停、恢复或取消运行指令
    /// </summary>
    /// <param name="gateway">运行时网关</param>
    /// <param name="request">控制指令请求</param>
    /// <param name="action">动作名称</param>
    /// <param name="context">调用上下文</param>
    /// <returns>控制操作结果</returns>
    internal static async ValueTask<Result<MgRunMutationResponse>> SendRunControlAsync(
        MaguireRuntimeGateway gateway,
        MgRunControlRequest request,
        string action,
        InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var runId = request.RunId.Trim();
        var body = new JsonObject();

        // 按运行时 RunControlHttpRequest 精确字段转发控制参数
        if (!string.IsNullOrWhiteSpace(request.Mode))
        {
            var rawMode = request.Mode.Trim();
            string? canonicalMode = rawMode.ToLowerInvariant() switch
            {
                "drain" => "Drain",
                "hardpause" => "HardPause",
                _ => null,
            };
            if (canonicalMode is null)
            {
                return Error.Validation(MaguireErrors.ArgumentInvalid, MaguireMessages.ArgumentInvalid, MessageArguments.Of(("field", "mode")));
            }

            body["mode"] = canonicalMode;
        }

        if (request.ExpectedRevision is { } expectedRev && expectedRev > 0)
        {
            body["expectedRevision"] = expectedRev;
        }

        if (!string.IsNullOrWhiteSpace(request.IdempotencyKey))
        {
            body["idempotencyKey"] = request.IdempotencyKey.Trim();
        }

        if (!string.IsNullOrWhiteSpace(request.OperationId))
        {
            body["operationId"] = request.OperationId.Trim();
        }

        var path = $"/v1/runs/{Uri.EscapeDataString(runId)}/{action}";
        var resp = await gateway.MutateRuntimeAsync(request.RuntimeCode, HttpMethod.Post, path, body.ToJsonString(), context.CancellationToken, ownerTenantId: MaguireOwnership.OwnerOf(context)).ConfigureAwait(false);
        if (!resp.TryGetValue(out var data))
        {
            return resp.Error!;
        }

        return CreateMgRun.BuildRunMutationResponse(data, runId, action);
    }
}

/// <summary>
/// 恢复已暂停的采集运行
/// </summary>
/// <param name="gateway">运行时网关</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.RunsManage)]
public sealed class ResumeMgRun(MaguireRuntimeGateway gateway) : IOperation<MgRunControlRequest, MgRunMutationResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-runs.resume";

    /// <inheritdoc />
    public ValueTask<Result<MgRunMutationResponse>> HandleAsync(MgRunControlRequest request, InvocationContext context)
        => PauseMgRun.SendRunControlAsync(gateway, request, "resume", context);
}

/// <summary>
/// 取消采集运行
/// </summary>
/// <param name="gateway">运行时网关</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.RunsManage)]
public sealed class CancelMgRun(MaguireRuntimeGateway gateway) : IOperation<MgRunControlRequest, MgRunMutationResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-runs.cancel";

    /// <inheritdoc />
    public ValueTask<Result<MgRunMutationResponse>> HandleAsync(MgRunControlRequest request, InvocationContext context)
        => PauseMgRun.SendRunControlAsync(gateway, request, "cancel", context);
}

/// <summary>
/// 基于原运行配置克隆并发起重跑
/// </summary>
/// <param name="gateway">运行时网关</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.RunsManage)]
public sealed class RerunMgRun(MaguireRuntimeGateway gateway) : IOperation<MgRunControlRequest, MgRunMutationResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-runs.rerun";

    /// <inheritdoc />
    public async ValueTask<Result<MgRunMutationResponse>> HandleAsync(MgRunControlRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var ct = context.CancellationToken;
        var runId = request.RunId.Trim();

        var resolved = await gateway.ResolveRuntimeForWriteAsync(request.RuntimeCode, ct, MaguireOwnership.OwnerOf(context)).ConfigureAwait(false);
        if (!resolved.TryGetValue(out var runtime))
        {
            return resolved.Error!;
        }

        // 先读取原运行快照，若远端未提供原始输入快照则明确失败而不创建空运行
        var original = await gateway.GetAsync(runtime, $"/v1/runs/{Uri.EscapeDataString(runId)}", ct, request.TargetTenantId).ConfigureAwait(false);
        if (!original.IsSuccess || original.Payload is not { } payload)
        {
            return Error.Unavailable(
                MaguireErrors.RuntimeRequestFailed,
                MaguireMessages.RuntimeRequestFailed,
                MessageArguments.Of(("code", runtime.RuntimeCode), ("status", original.HttpStatus)));
        }

        var spiderId = MaguireJsonHelpers.ReadString(payload, "spiderId", "spiderName");
        var hasTasks = MaguireJsonHelpers.ReadArrayLength(payload, "tasks") is > 0;
        if (string.IsNullOrWhiteSpace(spiderId) || !hasTasks)
        {
            return Error.Validation(
                MaguireErrors.ArgumentInvalid,
                MaguireMessages.ArgumentInvalid,
                MessageArguments.Of(("field", "inputSnapshot")));
        }

        var rawObject = JsonNode.Parse(payload.GetRawText()) as JsonObject ?? new JsonObject();
        rawObject["spiderId"] = spiderId;
        var normalized = CreateMgRun.NormalizeCreateRunPayload(rawObject.ToJsonString(), request.TargetTenantId);
        if (!normalized.TryGetValue(out var rerunBody))
        {
            return normalized.Error!;
        }

        var resp = await gateway.MutateRuntimeAsync(request.RuntimeCode, HttpMethod.Post, "/v1/runs", rerunBody, ct, ownerTenantId: MaguireOwnership.OwnerOf(context)).ConfigureAwait(false);
        if (!resp.TryGetValue(out var data))
        {
            return resp.Error!;
        }

        var newRunId = MaguireJsonHelpers.ReadString(data.Payload, "runId", "id") ?? runId;
        return CreateMgRun.BuildRunMutationResponse(data, newRunId, "rerun");
    }
}

/// <summary>
/// 分页查询单次运行的任务列表
/// </summary>
/// <param name="gateway">运行时网关</param>
[Operation(Id, Stability = Stability.Preview, ReadOnly = true, Expose = Expose.Http, Permission = MaguirePermissions.RunsRead)]
public sealed class ListMgRunTasks(MaguireRuntimeGateway gateway) : IOperation<MgRunTasksRequest, MgRunTasksResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-runs.tasks";

    /// <inheritdoc />
    public async ValueTask<Result<MgRunTasksResponse>> HandleAsync(MgRunTasksRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var ct = context.CancellationToken;
        var runId = request.RunId.Trim();

        var resolved = await gateway.ResolveRuntimeAsync(request.RuntimeCode, ct, MaguireOwnership.OwnerOf(context)).ConfigureAwait(false);
        if (!resolved.TryGetValue(out var runtime))
        {
            return new MgRunTasksResponse(
                request.RuntimeCode?.Trim() ?? "none",
                runId,
                MaguireCoverage.Unreachable,
                DateTimeOffset.UtcNow,
                null,
                resolved.Error?.Code ?? MaguireErrors.RuntimeNotFound);
        }

        var encoded = Uri.EscapeDataString(runId);
        var clampedLimit = Math.Clamp(request.Limit, 1, 200);
        var path = MaguireJsonHelpers.BuildPathWithQuery(
            $"/v1/runs/{encoded}/tasks",
            ("limit", clampedLimit.ToString(CultureInfo.InvariantCulture)),
            ("cursor", request.Cursor),
            ("state", request.State),
            ("businessKey", request.BusinessKey));
        var response = await gateway.GetAsync(runtime, path, ct, request.TargetTenantId).ConfigureAwait(false);

        return new MgRunTasksResponse(
            response.RuntimeCode,
            runId,
            response.Coverage,
            response.SampledAtUtc,
            response.Payload,
            response.ErrorMessage);
    }
}

/// <summary>
/// 查询采集运行任务等待时长分布直方图
/// </summary>
/// <param name="gateway">运行时网关</param>
[Operation(Id, Stability = Stability.Preview, ReadOnly = true, Expose = Expose.Http, Permission = MaguirePermissions.RunsRead)]
public sealed class GetMgRunWaitAge(MaguireRuntimeGateway gateway) : IOperation<MgRunIdRequest, MgRunWaitAgeResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-runs.wait-age";

    /// <inheritdoc />
    public async ValueTask<Result<MgRunWaitAgeResponse>> HandleAsync(MgRunIdRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var runId = request.RunId.Trim();
        var path = $"/v1/runs/{Uri.EscapeDataString(runId)}/wait-age-histogram";
        var response = await gateway.QueryRuntimeAsync(request.RuntimeCode, path, context.CancellationToken, request.TargetTenantId, MaguireOwnership.OwnerOf(context)).ConfigureAwait(false);

        return new MgRunWaitAgeResponse(
            response.RuntimeCode,
            runId,
            response.Coverage,
            response.HttpStatus,
            response.SampledAtUtc,
            response.Payload,
            response.ErrorMessage);
    }
}

/// <summary>
/// 实时热调整运行分布式路由策略
/// </summary>
/// <param name="gateway">运行时网关</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.RunsManage)]
public sealed class UpdateMgRunRouting(MaguireRuntimeGateway gateway) : IOperation<UpdateMgRunRoutingRequest, MgRunMutationResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-runs.update-routing";

    /// <inheritdoc />
    public async ValueTask<Result<MgRunMutationResponse>> HandleAsync(UpdateMgRunRoutingRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        // 规范化路由策略名称并按策略类型校验必填目标集合
        var canonicalStrategy = request.Strategy.Trim().ToLowerInvariant() switch
        {
            "autobalanced" => "AutoBalanced",
            "zone" => "Zone",
            "pinnedworkers" => "PinnedWorkers",
            _ => null,
        };
        if (canonicalStrategy is null)
        {
            return Error.Validation(
                MaguireErrors.ArgumentInvalid,
                MaguireMessages.ArgumentInvalid,
                MessageArguments.Of(("field", "strategy")));
        }

        var body = new JsonObject
        {
            ["strategy"] = canonicalStrategy,
        };

        if (canonicalStrategy == "Zone")
        {
            var zones = NormalizeTargets(request.TargetZones, StringComparer.OrdinalIgnoreCase);
            if (zones.Length == 0)
            {
                return Error.Validation(
                    MaguireErrors.ArgumentInvalid,
                    MaguireMessages.ArgumentInvalid,
                    MessageArguments.Of(("field", "targetZones")));
            }

            var zonesArray = new JsonArray();
            foreach (var zone in zones)
            {
                zonesArray.Add(zone);
            }

            body["targetZones"] = zonesArray;
        }
        else if (canonicalStrategy == "PinnedWorkers")
        {
            var workers = NormalizeTargets(request.TargetWorkerIds, StringComparer.Ordinal);
            if (workers.Length == 0)
            {
                return Error.Validation(
                    MaguireErrors.ArgumentInvalid,
                    MaguireMessages.ArgumentInvalid,
                    MessageArguments.Of(("field", "targetWorkerIds")));
            }

            var workersArray = new JsonArray();
            foreach (var worker in workers)
            {
                workersArray.Add(worker);
            }

            body["targetWorkerIds"] = workersArray;
        }

        // 调用运行时热更新接口并返回含新策略与重分配计数的载荷
        var runId = request.RunId.Trim();
        var path = $"/v1/runs/{Uri.EscapeDataString(runId)}/routing";
        var resp = await gateway.MutateRuntimeAsync(
            request.RuntimeCode,
            HttpMethod.Patch,
            path,
            body.ToJsonString(),
            context.CancellationToken,
            ownerTenantId: MaguireOwnership.OwnerOf(context)).ConfigureAwait(false);
        if (!resp.TryGetValue(out var data))
        {
            return resp.Error!;
        }

        return CreateMgRun.BuildRunMutationResponse(data, runId, "update-routing");
    }

    /// <summary>
    /// 清洗并按指定比较器去重路由目标列表
    /// </summary>
    /// <param name="values">原始目标列表</param>
    /// <param name="comparer">去重比较器</param>
    /// <returns>去除空白并去重后的目标数组</returns>
    private static string[] NormalizeTargets(IReadOnlyList<string>? values, StringComparer comparer)
    {
        if (values is null || values.Count == 0)
        {
            return [];
        }

        return values
            .Where(static item => !string.IsNullOrWhiteSpace(item))
            .Select(static item => item.Trim())
            .Distinct(comparer)
            .ToArray();
    }
}
