// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using XiHan.BasicApp.Maguire.Infrastructure;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Primitives;

namespace XiHan.BasicApp.Maguire.Operations.MgDeliveries;

/// <summary>
/// 查询目标运行时的交付订阅列表
/// </summary>
/// <param name="gateway">运行时网关</param>
[Operation(Id, Stability = Stability.Preview, ReadOnly = true, Expose = Expose.Http, Permission = MaguirePermissions.DeliveriesRead)]
public sealed class ListMgSubscriptions(MaguireRuntimeGateway gateway) : IOperation<MgSubscriptionsListRequest, MgSubscriptionsListResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-deliveries.subscriptions";

    /// <inheritdoc />
    public async ValueTask<Result<MgSubscriptionsListResponse>> HandleAsync(MgSubscriptionsListRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var resp = await gateway.QueryRuntimeAsync(request.RuntimeCode, "/v1/subscriptions", context.CancellationToken, request.TargetTenantId, MaguireOwnership.OwnerOf(context)).ConfigureAwait(false);
        return new MgSubscriptionsListResponse(
            resp.RuntimeCode,
            resp.Coverage,
            resp.HttpStatus,
            resp.SampledAtUtc,
            resp.Payload,
            resp.ErrorMessage);
    }
}

/// <summary>
/// 在目标运行时创建数据交付订阅
/// </summary>
/// <param name="gateway">运行时网关</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.DeliveriesManage)]
public sealed class CreateMgSubscription(MaguireRuntimeGateway gateway) : IOperation<CreateMgSubscriptionRequest, MgDeliveryMutationResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-deliveries.create-subscription";

    /// <inheritdoc />
    public async ValueTask<Result<MgDeliveryMutationResponse>> HandleAsync(CreateMgSubscriptionRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var json = MaguireJsonHelpers.EnsureValidJson(request.PayloadJson, "payloadJson", JsonValueKind.Object);
        if (!json.TryGetValue(out var rawPayload))
        {
            return json.Error!;
        }

        var normalized = NormalizeCreateSubscriptionPayload(rawPayload, request.TargetTenantId);
        if (!normalized.TryGetValue(out var payload))
        {
            return normalized.Error!;
        }

        var resp = await gateway.MutateRuntimeAsync(request.RuntimeCode, HttpMethod.Post, "/v1/subscriptions", payload, context.CancellationToken, ownerTenantId: MaguireOwnership.OwnerOf(context)).ConfigureAwait(false);
        if (!resp.TryGetValue(out var data))
        {
            return resp.Error!;
        }

        return new MgDeliveryMutationResponse(data.RuntimeCode, "create-subscription", data.HttpStatus, data.SampledAtUtc, data.Payload);
    }

    /// <summary>
    /// 将创建订阅请求体映射为运行时 CreateSubscriptionHttpRequest 契约
    /// </summary>
    /// <param name="rawJson">原始订阅 JSON</param>
    /// <param name="targetTenantId">可选目标租户</param>
    /// <returns>规范化订阅 JSON 或校验错误</returns>
    private static Result<string> NormalizeCreateSubscriptionPayload(string rawJson, string? targetTenantId)
    {
        if (JsonNode.Parse(rawJson) is not JsonObject source)
        {
            return Error.Validation(MaguireErrors.JsonInvalid, MaguireMessages.JsonInvalid, MessageArguments.Of(("field", "payloadJson")));
        }

        var subscriptionId = ReadNodeString(source, "subscriptionId")?.Trim();
        var kind = ReadNodeString(source, "kind")?.Trim();
        var destination = ReadNodeString(source, "destination")?.Trim();
        if (string.IsNullOrWhiteSpace(subscriptionId))
        {
            return Error.Validation(MaguireErrors.ArgumentInvalid, MaguireMessages.ArgumentInvalid, MessageArguments.Of(("field", "subscriptionId")));
        }

        if (string.IsNullOrWhiteSpace(kind))
        {
            return Error.Validation(MaguireErrors.ArgumentInvalid, MaguireMessages.ArgumentInvalid, MessageArguments.Of(("field", "kind")));
        }

        if (string.IsNullOrWhiteSpace(destination))
        {
            return Error.Validation(MaguireErrors.ArgumentInvalid, MaguireMessages.ArgumentInvalid, MessageArguments.Of(("field", "destination")));
        }

        var body = new JsonObject
        {
            ["subscriptionId"] = subscriptionId,
            ["kind"] = kind,
            ["destination"] = destination,
        };

        var tenantId = ReadNodeString(source, "tenantId") ?? targetTenantId;
        if (!string.IsNullOrWhiteSpace(tenantId))
        {
            body["tenantId"] = tenantId.Trim();
        }

        if (ReadNodeString(source, "eventTypeFilter") is { } filter && !string.IsNullOrWhiteSpace(filter))
        {
            body["eventTypeFilter"] = filter.Trim();
        }

        if (ReadNodeString(source, "secretRef") is { } secretRef && !string.IsNullOrWhiteSpace(secretRef))
        {
            body["secretRef"] = secretRef.Trim();
        }

        foreach (var pair in source)
        {
            if (string.Equals(pair.Key, "isActive", StringComparison.OrdinalIgnoreCase) && pair.Value is JsonValue val && val.TryGetValue<bool>(out var active))
            {
                body["isActive"] = active;
                break;
            }
        }

        return body.ToJsonString();
    }

    /// <summary>
    /// 从 JSON 对象读取不区分大小写的字符串字段
    /// </summary>
    /// <param name="obj">源 JSON 对象</param>
    /// <param name="name">属性名</param>
    /// <returns>字符串值或空</returns>
    private static string? ReadNodeString(JsonObject obj, string name)
    {
        foreach (var pair in obj)
        {
            if (string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase) && pair.Value is JsonValue val && val.TryGetValue<string>(out var text))
            {
                return text;
            }
        }

        return null;
    }
}

/// <summary>
/// 删除目标运行时中的交付订阅
/// </summary>
/// <param name="gateway">运行时网关</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.DeliveriesManage)]
public sealed class DeleteMgSubscription(MaguireRuntimeGateway gateway) : IOperation<DeleteMgSubscriptionRequest, MgDeliveryMutationResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-deliveries.delete-subscription";

    /// <inheritdoc />
    public async ValueTask<Result<MgDeliveryMutationResponse>> HandleAsync(DeleteMgSubscriptionRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var path = $"/v1/subscriptions/{Uri.EscapeDataString(request.SubscriptionId.Trim())}";

        var resp = await gateway.MutateRuntimeAsync(request.RuntimeCode, HttpMethod.Delete, path, null, context.CancellationToken, request.TargetTenantId, MaguireOwnership.OwnerOf(context)).ConfigureAwait(false);
        if (!resp.TryGetValue(out var data))
        {
            return resp.Error!;
        }

        return new MgDeliveryMutationResponse(data.RuntimeCode, "delete-subscription", data.HttpStatus, data.SampledAtUtc, data.Payload);
    }
}

/// <summary>
/// 查询发件箱投递队列
/// </summary>
/// <param name="gateway">运行时网关</param>
[Operation(Id, Stability = Stability.Preview, ReadOnly = true, Expose = Expose.Http, Permission = MaguirePermissions.DeliveriesRead)]
public sealed class ListMgOutbox(MaguireRuntimeGateway gateway) : IOperation<MgOutboxListRequest, MgOutboxListResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-deliveries.outbox";

    /// <inheritdoc />
    public async ValueTask<Result<MgOutboxListResponse>> HandleAsync(MgOutboxListRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var path = MaguireJsonHelpers.BuildPathWithQuery(
            "/v1/outbox",
            ("tenantId", request.TargetTenantId),
            ("state", request.State),
            ("subscriptionId", request.SubscriptionId),
            ("limit", Math.Clamp(request.Limit, 1, 200).ToString(CultureInfo.InvariantCulture)));
        var resp = await gateway.QueryRuntimeAsync(request.RuntimeCode, path, context.CancellationToken, request.TargetTenantId, MaguireOwnership.OwnerOf(context)).ConfigureAwait(false);

        return new MgOutboxListResponse(
            resp.RuntimeCode,
            resp.Coverage,
            resp.HttpStatus,
            resp.SampledAtUtc,
            resp.Payload,
            resp.ErrorMessage);
    }
}

/// <summary>
/// 重放失败或积压的发件箱投递条目
/// </summary>
/// <param name="gateway">运行时网关</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.DeliveriesManage)]
public sealed class ReplayMgOutbox(MaguireRuntimeGateway gateway) : IOperation<ReplayMgOutboxRequest, MgDeliveryMutationResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-deliveries.replay-outbox";

    /// <inheritdoc />
    public async ValueTask<Result<MgDeliveryMutationResponse>> HandleAsync(ReplayMgOutboxRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var eventId = request.EventId?.Trim();
        if (string.IsNullOrWhiteSpace(eventId))
        {
            var json = MaguireJsonHelpers.EnsureValidJson(request.PayloadJson, "payloadJson", JsonValueKind.Object);
            if (!json.TryGetValue(out var payload))
            {
                return json.Error!;
            }

            using var doc = JsonDocument.Parse(payload);
            if (MaguireJsonHelpers.ReadString(doc.RootElement, "eventId") is { Length: > 0 } strId)
            {
                eventId = strId.Trim();
            }
            else if (MaguireJsonHelpers.ReadInt64(doc.RootElement, "eventId") is { } numId)
            {
                eventId = numId.ToString(CultureInfo.InvariantCulture);
            }
        }

        if (string.IsNullOrWhiteSpace(eventId))
        {
            return Error.Validation(MaguireErrors.ArgumentInvalid, MaguireMessages.ArgumentInvalid, MessageArguments.Of(("field", "eventId")));
        }

        var path = $"/v1/outbox/{Uri.EscapeDataString(eventId)}/replay";
        var resp = await gateway.MutateRuntimeAsync(request.RuntimeCode, HttpMethod.Post, path, null, context.CancellationToken, ownerTenantId: MaguireOwnership.OwnerOf(context)).ConfigureAwait(false);
        if (!resp.TryGetValue(out var data))
        {
            return resp.Error!;
        }

        return new MgDeliveryMutationResponse(data.RuntimeCode, "replay-outbox", data.HttpStatus, data.SampledAtUtc, data.Payload);
    }
}
