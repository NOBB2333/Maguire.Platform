// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using XiHan.BasicApp.Maguire.Infrastructure;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Primitives;

namespace XiHan.BasicApp.Maguire.Operations.MgPlans;

/// <summary>
/// 查询目标运行时的触发计划列表
/// </summary>
/// <param name="gateway">运行时网关</param>
[Operation(Id, Stability = Stability.Preview, ReadOnly = true, Expose = Expose.Http, Permission = MaguirePermissions.PlansRead)]
public sealed class ListMgPlans(MaguireRuntimeGateway gateway) : IOperation<MgPlansListRequest, MgPlansListResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-plans.list";

    /// <inheritdoc />
    public async ValueTask<Result<MgPlansListResponse>> HandleAsync(MgPlansListRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var path = MaguireJsonHelpers.BuildPathWithQuery(
            "/v1/plans",
            ("tenantId", request.TargetTenantId),
            ("spiderId", request.SpiderId),
            ("enabled", request.Enabled?.ToString().ToLowerInvariant()),
            ("cursor", request.Cursor),
            ("limit", Math.Clamp(request.Limit, 1, 200).ToString(CultureInfo.InvariantCulture)));
        var response = await gateway.QueryRuntimeAsync(request.RuntimeCode, path, context.CancellationToken, request.TargetTenantId, MaguireOwnership.OwnerOf(context)).ConfigureAwait(false);

        return new MgPlansListResponse(
            response.RuntimeCode,
            response.Coverage,
            response.HttpStatus,
            response.SampledAtUtc,
            response.Payload,
            response.ErrorMessage);
    }
}

/// <summary>
/// 在目标运行时创建新的调度计划
/// </summary>
/// <param name="gateway">运行时网关</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.PlansManage)]
public sealed class CreateMgPlan(MaguireRuntimeGateway gateway) : IOperation<CreateMgPlanRequest, MgPlanMutationResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-plans.create";

    /// <inheritdoc />
    public async ValueTask<Result<MgPlanMutationResponse>> HandleAsync(CreateMgPlanRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var json = MaguireJsonHelpers.EnsureValidJson(request.PayloadJson, "payloadJson", JsonValueKind.Object);
        if (!json.TryGetValue(out var rawPayload))
        {
            return json.Error!;
        }

        var normalized = NormalizeCreatePlanPayload(rawPayload, request.TargetTenantId);
        if (!normalized.TryGetValue(out var payloadTuple))
        {
            return normalized.Error!;
        }

        var resp = await gateway.MutateRuntimeAsync(request.RuntimeCode, HttpMethod.Post, "/v1/plans", payloadTuple.Body, context.CancellationToken, ownerTenantId: MaguireOwnership.OwnerOf(context)).ConfigureAwait(false);
        if (!resp.TryGetValue(out var data))
        {
            return resp.Error!;
        }

        var planId = MaguireJsonHelpers.ReadNestedString(data.Payload, "plan", "planId")
            ?? MaguireJsonHelpers.ReadString(data.Payload, "planId", "id")
            ?? payloadTuple.PlanId;
        return new MgPlanMutationResponse(data.RuntimeCode, planId, "create", data.HttpStatus, data.SampledAtUtc, data.Payload);
    }

    private static readonly Dictionary<string, string> _overlapPolicies = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Allow"] = "Allow",
        ["Queue"] = "Queue",
        ["Forbid"] = "Forbid",
        ["ReplaceCancelActive"] = "ReplaceCancelActive",
    };

    private static readonly Dictionary<string, string> _misfirePolicies = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Skip"] = "Skip",
        ["FireOnceCoalesced"] = "FireOnceCoalesced",
        ["CatchUpBounded"] = "CatchUpBounded",
    };

    /// <summary>
    /// 将创建计划请求体映射为运行时 CreateTriggerPlanHttpRequest 契约
    /// </summary>
    /// <param name="rawJson">原始 JSON 请求体</param>
    /// <param name="targetTenantId">可选目标租户</param>
    /// <returns>生成的计划标识与规范化 JSON 请求体</returns>
    private static Result<(string PlanId, string Body)> NormalizeCreatePlanPayload(string rawJson, string? targetTenantId)
    {
        if (JsonNode.Parse(rawJson) is not JsonObject source)
        {
            return Error.Validation(MaguireErrors.JsonInvalid, MaguireMessages.JsonInvalid, MessageArguments.Of(("field", "payloadJson")));
        }

        var spiderId = ReadNodeString(source, "spiderId")?.Trim();
        if (string.IsNullOrWhiteSpace(spiderId))
        {
            return Error.Validation(MaguireErrors.ArgumentInvalid, MaguireMessages.ArgumentInvalid, MessageArguments.Of(("field", "spiderId")));
        }

        var planId = ReadNodeString(source, "planId")?.Trim();
        if (string.IsNullOrWhiteSpace(planId))
        {
            var slug = string.Concat(spiderId.ToLowerInvariant().Select(static c => char.IsLetterOrDigit(c) ? c : '-')).Trim('-');
            if (slug.Length > 32)
            {
                slug = slug[..32].TrimEnd('-');
            }

            var generated = $"plan-{(string.IsNullOrEmpty(slug) ? "spider" : slug)}-{Guid.NewGuid():N}";
            planId = generated.Length <= 64 ? generated : generated[..64];
        }

        var body = new JsonObject
        {
            ["planId"] = planId,
            ["spiderId"] = spiderId,
        };

        var tenantId = ReadNodeString(source, "tenantId") ?? targetTenantId;
        if (!string.IsNullOrWhiteSpace(tenantId))
        {
            body["tenantId"] = tenantId.Trim();
        }

        CopyString(source, body, "solutionId");
        CopyString(source, body, "spiderVersion");
        CopyString(source, body, "cronExpression");
        CopyString(source, body, "oneShotAtUtc");
        CopyString(source, body, "idempotencyPrefix");
        body["timeZoneId"] = string.IsNullOrWhiteSpace(ReadNodeString(source, "timeZoneId"))
            ? "UTC"
            : ReadNodeString(source, "timeZoneId")!.Trim();

        // 支持 intervalMs 或 interval（毫秒数或 TimeSpan 字符串）
        if (TryReadIntervalMs(source, out var intervalMs, out var intervalInvalid))
        {
            body["intervalMs"] = intervalMs;
        }
        else if (intervalInvalid)
        {
            return Error.Validation(MaguireErrors.ArgumentInvalid, MaguireMessages.ArgumentInvalid, MessageArguments.Of(("field", "intervalMs")));
        }

        // 严格校验重叠与漏触发策略，不做静默兜底
        if (ReadNodeString(source, "overlapPolicy") is { } rawOverlap && !string.IsNullOrWhiteSpace(rawOverlap))
        {
            if (!_overlapPolicies.TryGetValue(rawOverlap.Trim(), out var canonicalOverlap))
            {
                return Error.Validation(MaguireErrors.ArgumentInvalid, MaguireMessages.ArgumentInvalid, MessageArguments.Of(("field", "overlapPolicy")));
            }

            body["overlapPolicy"] = canonicalOverlap;
        }

        if (ReadNodeString(source, "misfirePolicy") is { } rawMisfire && !string.IsNullOrWhiteSpace(rawMisfire))
        {
            if (!_misfirePolicies.TryGetValue(rawMisfire.Trim(), out var canonicalMisfire))
            {
                return Error.Validation(MaguireErrors.ArgumentInvalid, MaguireMessages.ArgumentInvalid, MessageArguments.Of(("field", "misfirePolicy")));
            }

            body["misfirePolicy"] = canonicalMisfire;
        }

        if (TryGetNode(source, "enabled", out var enabledNode) && enabledNode is JsonValue enabledVal && enabledVal.TryGetValue<bool>(out var enabled))
        {
            body["enabled"] = enabled;
        }

        if (TryGetNode(source, "maxCatchUpCount", out var catchUpNode) && catchUpNode is JsonValue catchUpVal && catchUpVal.TryGetValue<int>(out var maxCatchUp))
        {
            body["maxCatchUpCount"] = maxCatchUp;
        }

        if (TryGetNode(source, "sealInput", out var sealNode) && sealNode is JsonValue sealVal && sealVal.TryGetValue<bool>(out var sealInput))
        {
            body["sealInput"] = sealInput;
        }

        // 运行时当前仅支持单个 targetOperation + input 种子任务；收到 tasks 数组时无损映射首项，多项显式报错
        if (TryGetNode(source, "tasks", out var tasksNode) && tasksNode is not null)
        {
            if (tasksNode is not JsonArray tasksArray || tasksArray.Count > 1)
            {
                return Error.Validation(MaguireErrors.ArgumentInvalid, MaguireMessages.ArgumentInvalid, MessageArguments.Of(("field", "tasks")));
            }

            if (tasksArray.Count == 1)
            {
                if (tasksArray[0] is not JsonObject taskObj)
                {
                    return Error.Validation(MaguireErrors.ArgumentInvalid, MaguireMessages.ArgumentInvalid, MessageArguments.Of(("field", "tasks")));
                }

                var op = ReadNodeString(taskObj, "targetName") ?? ReadNodeString(taskObj, "operationName") ?? ReadNodeString(taskObj, "operation");
                if (!string.IsNullOrWhiteSpace(op))
                {
                    body["targetOperation"] = op.Trim();
                }

                if (TryGetNode(taskObj, "input", out var taskInput) && taskInput is not null)
                {
                    body["input"] = taskInput.DeepClone();
                }

                CopyString(taskObj, body, "sourceId");
                CopyString(taskObj, body, "authorizationScope");
            }
        }
        else
        {
            var targetOp = ReadNodeString(source, "targetOperation") ?? ReadNodeString(source, "operationName");
            if (!string.IsNullOrWhiteSpace(targetOp))
            {
                body["targetOperation"] = targetOp.Trim();
            }

            if (TryGetNode(source, "input", out var inputNode) && inputNode is not null)
            {
                body["input"] = inputNode.DeepClone();
            }

            CopyString(source, body, "sourceId");
            CopyString(source, body, "authorizationScope");
        }

        return (planId, body.ToJsonString());
    }

    /// <summary>
    /// 从计划 JSON 解析间隔毫秒数
    /// </summary>
    /// <param name="source">源 JSON 对象</param>
    /// <param name="intervalMs">解析成功的正毫秒值</param>
    /// <param name="invalid">字段存在但格式非法时为真</param>
    /// <returns>成功读取到间隔返回真</returns>
    private static bool TryReadIntervalMs(JsonObject source, out long intervalMs, out bool invalid)
    {
        intervalMs = 0;
        invalid = false;
        if (TryGetNode(source, "intervalMs", out var msNode) && msNode is not null)
        {
            if (msNode is JsonValue msVal && msVal.TryGetValue<long>(out var ms) && ms > 0)
            {
                intervalMs = ms;
                return true;
            }

            invalid = true;
            return false;
        }

        if (TryGetNode(source, "interval", out var intervalNode) && intervalNode is not null)
        {
            if (intervalNode is JsonValue val && val.TryGetValue<long>(out var ms) && ms > 0)
            {
                intervalMs = ms;
                return true;
            }

            if (intervalNode is JsonValue strVal && strVal.TryGetValue<string>(out var text)
                && TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out var span) && span.TotalMilliseconds > 0)
            {
                intervalMs = (long)span.TotalMilliseconds;
                return true;
            }

            invalid = true;
            return false;
        }

        return false;
    }

    /// <summary>
    /// 按不区分大小写读取 JSON 对象子节点
    /// </summary>
    /// <param name="obj">源对象</param>
    /// <param name="name">属性名</param>
    /// <param name="node">输出子节点</param>
    /// <returns>找到属性返回真</returns>
    private static bool TryGetNode(JsonObject obj, string name, out JsonNode? node)
    {
        foreach (var pair in obj)
        {
            if (string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase))
            {
                node = pair.Value;
                return true;
            }
        }

        node = null;
        return false;
    }

    /// <summary>
    /// 从 JSON 对象读取字符串属性
    /// </summary>
    /// <param name="obj">源对象</param>
    /// <param name="name">属性名</param>
    /// <returns>字符串值或空</returns>
    private static string? ReadNodeString(JsonObject obj, string name)
        => TryGetNode(obj, name, out var node) && node is JsonValue val && val.TryGetValue<string>(out var text) ? text : null;

    /// <summary>
    /// 若源对象存在非空字符串属性则复制到目标对象
    /// </summary>
    /// <param name="source">源对象</param>
    /// <param name="target">目标对象</param>
    /// <param name="name">属性名</param>
    private static void CopyString(JsonObject source, JsonObject target, string name)
    {
        if (ReadNodeString(source, name) is { } value && !string.IsNullOrWhiteSpace(value))
        {
            target[name] = value.Trim();
        }
    }
}

/// <summary>
/// 更新目标运行时中的调度计划
/// </summary>
/// <param name="gateway">运行时网关</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.PlansManage)]
public sealed class UpdateMgPlan(MaguireRuntimeGateway gateway) : IOperation<UpdateMgPlanRequest, MgPlanMutationResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-plans.update";

    /// <inheritdoc />
    public async ValueTask<Result<MgPlanMutationResponse>> HandleAsync(UpdateMgPlanRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var json = MaguireJsonHelpers.EnsureValidJson(request.PayloadJson, "payloadJson", JsonValueKind.Object);
        if (!json.TryGetValue(out var payload))
        {
            return json.Error!;
        }

        var planId = request.PlanId.Trim();
        var path = $"/v1/plans/{Uri.EscapeDataString(planId)}";
        var resp = await gateway.MutateRuntimeAsync(request.RuntimeCode, HttpMethod.Patch, path, payload, context.CancellationToken, request.TargetTenantId, MaguireOwnership.OwnerOf(context)).ConfigureAwait(false);
        if (!resp.TryGetValue(out var data))
        {
            return resp.Error!;
        }

        return new MgPlanMutationResponse(data.RuntimeCode, planId, "update", data.HttpStatus, data.SampledAtUtc, data.Payload);
    }
}

/// <summary>
/// 删除目标运行时中的调度计划
/// </summary>
/// <param name="gateway">运行时网关</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.PlansManage)]
public sealed class DeleteMgPlan(MaguireRuntimeGateway gateway) : IOperation<MgPlanIdRequest, MgPlanMutationResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-plans.delete";

    /// <inheritdoc />
    public async ValueTask<Result<MgPlanMutationResponse>> HandleAsync(MgPlanIdRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var planId = request.PlanId.Trim();
        var path = $"/v1/plans/{Uri.EscapeDataString(planId)}";

        var resp = await gateway.MutateRuntimeAsync(request.RuntimeCode, HttpMethod.Delete, path, null, context.CancellationToken, ownerTenantId: MaguireOwnership.OwnerOf(context)).ConfigureAwait(false);
        if (!resp.TryGetValue(out var data))
        {
            return resp.Error!;
        }

        return new MgPlanMutationResponse(data.RuntimeCode, planId, "delete", data.HttpStatus, data.SampledAtUtc, data.Payload);
    }
}

/// <summary>
/// 立即手动触发一次调度计划
/// </summary>
/// <param name="gateway">运行时网关</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.PlansManage)]
public sealed class TriggerMgPlan(MaguireRuntimeGateway gateway) : IOperation<MgPlanIdRequest, MgPlanMutationResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-plans.trigger";

    /// <inheritdoc />
    public async ValueTask<Result<MgPlanMutationResponse>> HandleAsync(MgPlanIdRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var planId = request.PlanId.Trim();
        var triggerPath = $"/v1/plans/{Uri.EscapeDataString(planId)}/trigger";

        var resp = await gateway.MutateRuntimeAsync(request.RuntimeCode, HttpMethod.Post, triggerPath, "{}", context.CancellationToken, ownerTenantId: MaguireOwnership.OwnerOf(context)).ConfigureAwait(false);
        if (!resp.TryGetValue(out var data))
        {
            return resp.Error!;
        }

        return new MgPlanMutationResponse(data.RuntimeCode, planId, "trigger", data.HttpStatus, data.SampledAtUtc, data.Payload);
    }
}

/// <summary>
/// 查询调度计划的历史执行决策记录
/// </summary>
/// <param name="gateway">运行时网关</param>
[Operation(Id, Stability = Stability.Preview, ReadOnly = true, Expose = Expose.Http, Permission = MaguirePermissions.PlansRead)]
public sealed class ListMgPlanExecutions(MaguireRuntimeGateway gateway) : IOperation<MgPlanExecutionsRequest, MgPlanExecutionsResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-plans.executions";

    /// <inheritdoc />
    public async ValueTask<Result<MgPlanExecutionsResponse>> HandleAsync(MgPlanExecutionsRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var planId = request.PlanId.Trim();

        var path = MaguireJsonHelpers.BuildPathWithQuery(
            $"/v1/plans/{Uri.EscapeDataString(planId)}/executions",
            ("cursor", request.Cursor),
            ("limit", Math.Clamp(request.Limit, 1, 200).ToString(CultureInfo.InvariantCulture)));
        var response = await gateway.QueryRuntimeAsync(request.RuntimeCode, path, context.CancellationToken, request.TargetTenantId, MaguireOwnership.OwnerOf(context)).ConfigureAwait(false);

        return new MgPlanExecutionsResponse(
            response.RuntimeCode,
            planId,
            response.Coverage,
            response.HttpStatus,
            response.SampledAtUtc,
            response.Payload,
            response.ErrorMessage);
    }
}
