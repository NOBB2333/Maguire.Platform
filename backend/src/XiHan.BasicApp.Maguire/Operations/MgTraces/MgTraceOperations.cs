// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using System.Text.Json;
using XiHan.BasicApp.Maguire.Infrastructure;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Primitives;

namespace XiHan.BasicApp.Maguire.Operations.MgTraces;

/// <summary>
/// 按运行查询 HTTP 请求响应抓包列表
/// </summary>
/// <param name="gateway">运行时网关</param>
[Operation(Id, Stability = Stability.Preview, ReadOnly = true, Expose = Expose.Http, Permission = MaguirePermissions.TracesRead)]
public sealed class ListMgTracesByRun(MaguireRuntimeGateway gateway) : IOperation<MgTracesByRunRequest, MgHttpExchangeListResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-traces.by-run";

    /// <inheritdoc />
    public async ValueTask<Result<MgHttpExchangeListResponse>> HandleAsync(MgTracesByRunRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var runId = request.RunId.Trim();

        var path = MaguireJsonHelpers.BuildPathWithQuery(
            $"/v1/runs/{Uri.EscapeDataString(runId)}/requests",
            ("statusClass", request.StatusClass),
            ("method", request.Method),
            ("workerId", request.WorkerId),
            ("taskId", request.TaskId),
            ("q", request.Keyword),
            ("limit", Math.Clamp(request.Limit, 1, 500).ToString(CultureInfo.InvariantCulture)),
            ("offset", Math.Max(0, request.Offset).ToString(CultureInfo.InvariantCulture)));
        var resp = await gateway.QueryRuntimeAsync(request.RuntimeCode, path, context.CancellationToken, request.TargetTenantId, MaguireOwnership.OwnerOf(context)).ConfigureAwait(false);
        return MgTraceParser.ParseList(resp, runId);
    }
}

/// <summary>
/// 按任务查询关联的 HTTP 请求响应抓包列表
/// </summary>
/// <param name="gateway">运行时网关</param>
[Operation(Id, Stability = Stability.Preview, ReadOnly = true, Expose = Expose.Http, Permission = MaguirePermissions.TracesRead)]
public sealed class ListMgTracesByTask(MaguireRuntimeGateway gateway) : IOperation<MgTracesByTaskRequest, MgHttpExchangeListResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-traces.by-task";

    /// <inheritdoc />
    public async ValueTask<Result<MgHttpExchangeListResponse>> HandleAsync(MgTracesByTaskRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var taskId = request.TaskId.Trim();

        var path = $"/v1/tasks/{Uri.EscapeDataString(taskId)}/requests";
        var resp = await gateway.QueryRuntimeAsync(request.RuntimeCode, path, context.CancellationToken, request.TargetTenantId, MaguireOwnership.OwnerOf(context)).ConfigureAwait(false);
        return MgTraceParser.ParseList(resp, fallbackRunId: null);
    }
}

/// <summary>
/// 查询单条 HTTP 请求响应抓包详情
/// </summary>
/// <param name="gateway">运行时网关</param>
[Operation(Id, Stability = Stability.Preview, ReadOnly = true, Expose = Expose.Http, HttpRoute = "GET /mg-traces/{exchangeId}", Permission = MaguirePermissions.TracesRead)]
public sealed class GetMgTrace(MaguireRuntimeGateway gateway) : IOperation<MgTraceGetRequest, MgHttpExchangeDetailResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-traces.get";

    /// <inheritdoc />
    public async ValueTask<Result<MgHttpExchangeDetailResponse>> HandleAsync(MgTraceGetRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var exchangeId = request.ExchangeId.Trim();

        var path = $"/v1/requests/{Uri.EscapeDataString(exchangeId)}";
        var resp = await gateway.QueryRuntimeAsync(request.RuntimeCode, path, context.CancellationToken, request.TargetTenantId, MaguireOwnership.OwnerOf(context)).ConfigureAwait(false);
        return MgTraceParser.ParseDetail(resp, exchangeId);
    }
}

/// <summary>
/// HTTP 抓包 JSON 响应强类型解析器
/// </summary>
internal static class MgTraceParser
{
    /// <summary>
    /// 解析抓包列表响应为强类型列表
    /// </summary>
    /// <param name="resp">运行时网关响应</param>
    /// <param name="fallbackRunId">未包含 runId 时的回退值</param>
    /// <returns>强类型抓包列表响应</returns>
    public static MgHttpExchangeListResponse ParseList(RuntimeGatewayResponse resp, string? fallbackRunId)
    {
        if (!resp.IsSuccess || resp.Payload is not { } root)
        {
            return new MgHttpExchangeListResponse(
                resp.RuntimeCode,
                fallbackRunId,
                resp.Coverage,
                resp.SampledAtUtc,
                0,
                [],
                resp.ErrorMessage);
        }

        var itemsElement = FindItemsArray(root);
        var items = new List<MgHttpExchangeSummaryDto>();
        if (itemsElement is { ValueKind: JsonValueKind.Array } array)
        {
            foreach (var elem in array.EnumerateArray())
            {
                if (elem.ValueKind == JsonValueKind.Object)
                {
                    items.Add(ParseSummary(elem, fallbackRunId));
                }
            }
        }

        var total = MaguireJsonHelpers.ReadInt64(root, "totalCount", "total") ?? items.Count;
        var runId = MaguireJsonHelpers.ReadString(root, "runId") ?? fallbackRunId ?? items.FirstOrDefault()?.RunId;
        return new MgHttpExchangeListResponse(
            resp.RuntimeCode,
            runId,
            resp.Coverage,
            resp.SampledAtUtc,
            total,
            items,
            resp.ErrorMessage);
    }

    /// <summary>
    /// 解析单条抓包详情响应为强类型对象
    /// </summary>
    /// <param name="resp">运行时网关响应</param>
    /// <param name="fallbackExchangeId">未包含 exchangeId 时的回退值</param>
    /// <returns>强类型抓包详情响应</returns>
    public static MgHttpExchangeDetailResponse ParseDetail(RuntimeGatewayResponse resp, string fallbackExchangeId)
    {
        if (!resp.IsSuccess || resp.Payload is not { ValueKind: JsonValueKind.Object } root)
        {
            return new MgHttpExchangeDetailResponse(
                resp.RuntimeCode,
                resp.Coverage,
                resp.SampledAtUtc,
                fallbackExchangeId,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                string.Empty,
                string.Empty,
                null,
                null,
                null,
                null,
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
                null,
                null,
                null,
                false,
                null,
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
                null,
                null,
                null,
                false,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                resp.ErrorMessage);
        }

        return new MgHttpExchangeDetailResponse(
            resp.RuntimeCode,
            resp.Coverage,
            resp.SampledAtUtc,
            MaguireJsonHelpers.ReadString(root, "exchangeId", "id") ?? fallbackExchangeId,
            MaguireJsonHelpers.ReadString(root, "runId"),
            MaguireJsonHelpers.ReadString(root, "taskId"),
            ReadInt32(root, "attemptEpoch"),
            ReadInt32(root, "hopIndex"),
            MaguireJsonHelpers.ReadString(root, "workerId"),
            MaguireJsonHelpers.ReadString(root, "workerIncarnation"),
            MaguireJsonHelpers.ReadString(root, "workerHost"),
            MaguireJsonHelpers.ReadString(root, "workerIp"),
            ReadInt32(root, "partitionId"),
            MaguireJsonHelpers.ReadString(root, "scheme"),
            MaguireJsonHelpers.ReadString(root, "method") ?? string.Empty,
            MaguireJsonHelpers.ReadString(root, "url") ?? string.Empty,
            MaguireJsonHelpers.ReadString(root, "originHost", "host"),
            MaguireJsonHelpers.ReadString(root, "finalUrl"),
            MaguireJsonHelpers.ReadString(root, "remoteIp"),
            MaguireJsonHelpers.ReadString(root, "protocolVersion"),
            ReadHeaders(root, "requestHeaders"),
            MaguireJsonHelpers.ReadString(root, "requestContentType"),
            MaguireJsonHelpers.ReadInt64(root, "requestBytes"),
            MaguireJsonHelpers.ReadString(root, "requestBody"),
            MaguireJsonHelpers.ReadBool(root, "requestBodyTruncated") ?? false,
            ReadInt32(root, "statusCode"),
            ReadHeaders(root, "responseHeaders"),
            MaguireJsonHelpers.ReadString(root, "responseContentType"),
            MaguireJsonHelpers.ReadInt64(root, "responseBytes"),
            MaguireJsonHelpers.ReadString(root, "responseBody"),
            MaguireJsonHelpers.ReadBool(root, "responseBodyTruncated") ?? false,
            ReadTimestamp(root, "startedAtUtc"),
            ReadTimestamp(root, "completedAtUtc"),
            MaguireJsonHelpers.ReadInt64(root, "admissionWaitMs"),
            MaguireJsonHelpers.ReadInt64(root, "connectHeadersMs"),
            MaguireJsonHelpers.ReadInt64(root, "bodyReadMs"),
            MaguireJsonHelpers.ReadInt64(root, "durationMs"),
            MaguireJsonHelpers.ReadString(root, "errorCategory"),
            MaguireJsonHelpers.ReadString(root, "errorMessage") ?? resp.ErrorMessage);
    }

    /// <summary>
    /// 解析单条抓包摘要对象
    /// </summary>
    /// <param name="elem">JSON 元素</param>
    /// <param name="fallbackRunId">默认运行标识</param>
    /// <returns>摘要 DTO</returns>
    private static MgHttpExchangeSummaryDto ParseSummary(JsonElement elem, string? fallbackRunId)
        => new(
            MaguireJsonHelpers.ReadString(elem, "exchangeId", "id") ?? string.Empty,
            MaguireJsonHelpers.ReadString(elem, "runId") ?? fallbackRunId,
            MaguireJsonHelpers.ReadString(elem, "taskId"),
            ReadInt32(elem, "attemptEpoch"),
            ReadInt32(elem, "hopIndex"),
            MaguireJsonHelpers.ReadString(elem, "workerId"),
            MaguireJsonHelpers.ReadString(elem, "scheme"),
            MaguireJsonHelpers.ReadString(elem, "method") ?? string.Empty,
            MaguireJsonHelpers.ReadString(elem, "url") ?? string.Empty,
            MaguireJsonHelpers.ReadString(elem, "originHost", "host"),
            MaguireJsonHelpers.ReadString(elem, "finalUrl"),
            ReadInt32(elem, "statusCode"),
            MaguireJsonHelpers.ReadString(elem, "requestContentType"),
            MaguireJsonHelpers.ReadInt64(elem, "requestBytes"),
            MaguireJsonHelpers.ReadString(elem, "responseContentType"),
            MaguireJsonHelpers.ReadInt64(elem, "responseBytes"),
            ReadTimestamp(elem, "startedAtUtc"),
            ReadTimestamp(elem, "completedAtUtc"),
            MaguireJsonHelpers.ReadInt64(elem, "admissionWaitMs"),
            MaguireJsonHelpers.ReadInt64(elem, "connectHeadersMs"),
            MaguireJsonHelpers.ReadInt64(elem, "bodyReadMs"),
            MaguireJsonHelpers.ReadInt64(elem, "durationMs"),
            MaguireJsonHelpers.ReadString(elem, "errorCategory"),
            MaguireJsonHelpers.ReadString(elem, "errorMessage"));

    /// <summary>
    /// 查找响应中的数组节点
    /// </summary>
    /// <param name="root">根 JSON 元素</param>
    /// <returns>匹配的数组元素或空</returns>
    private static JsonElement? FindItemsArray(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Array)
        {
            return root;
        }

        if (root.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (var name in new[] { "items", "requests", "exchanges", "data" })
        {
            foreach (var prop in root.EnumerateObject())
            {
                if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase) && prop.Value.ValueKind == JsonValueKind.Array)
                {
                    return prop.Value;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// 读取可选 32 位整数属性
    /// </summary>
    /// <param name="element">源 JSON 对象</param>
    /// <param name="propertyNames">候选属性名</param>
    /// <returns>解析到的整数或空</returns>
    private static int? ReadInt32(JsonElement element, params string[] propertyNames)
    {
        var value = MaguireJsonHelpers.ReadInt64(element, propertyNames);
        return value is null ? null : (int)Math.Clamp(value.Value, int.MinValue, int.MaxValue);
    }

    /// <summary>
    /// 读取 ISO 8601 时间戳属性
    /// </summary>
    /// <param name="element">源 JSON 对象</param>
    /// <param name="propertyNames">候选属性名</param>
    /// <returns>解析到的 UTC 时间或空</returns>
    private static DateTimeOffset? ReadTimestamp(JsonElement element, params string[] propertyNames)
    {
        var text = MaguireJsonHelpers.ReadString(element, propertyNames);
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed)
            ? parsed
            : null;
    }

    /// <summary>
    /// 读取 HTTP 头部键值对对象（兼容数组值）
    /// </summary>
    /// <param name="element">源 JSON 对象</param>
    /// <param name="propertyName">头部属性名</param>
    /// <returns>头部字典</returns>
    private static Dictionary<string, string> ReadHeaders(JsonElement element, string propertyName)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var obj = MaguireJsonHelpers.ReadObject(element, propertyName);
        if (obj is null)
        {
            return headers;
        }

        foreach (var prop in obj.Value.EnumerateObject())
        {
            headers[prop.Name] = prop.Value.ValueKind switch
            {
                JsonValueKind.String => prop.Value.GetString() ?? string.Empty,
                JsonValueKind.Array => string.Join(", ", prop.Value.EnumerateArray().Select(static v => v.ValueKind == JsonValueKind.String ? v.GetString() : v.GetRawText())),
                JsonValueKind.Null => string.Empty,
                _ => prop.Value.GetRawText(),
            };
        }

        return headers;
    }
}
