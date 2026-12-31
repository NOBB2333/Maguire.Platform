// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using System.Text.Json;
using XiHan.BasicApp.Maguire.Infrastructure;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Primitives;

namespace XiHan.BasicApp.Maguire.Operations.MgResults;

/// <summary>
/// 查询指定运行的已提交采集结果列表
/// </summary>
/// <param name="gateway">运行时网关</param>
[Operation(Id, Stability = Stability.Preview, ReadOnly = true, Expose = Expose.Http, Permission = MaguirePermissions.ResultsRead)]
public sealed class ListMgResults(MaguireRuntimeGateway gateway) : IOperation<MgResultsListRequest, MgResultsListResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-results.list";

    /// <inheritdoc />
    public async ValueTask<Result<MgResultsListResponse>> HandleAsync(MgResultsListRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var runId = request.RunId.Trim();

        // 仅转发运行时 /v1/runs/{id}/results 支持的参数，不再转发不支持的 itemType
        var path = MaguireJsonHelpers.BuildPathWithQuery(
            $"/v1/runs/{Uri.EscapeDataString(runId)}/results",
            ("businessKey", request.BusinessKey),
            ("cursor", request.Cursor),
            ("limit", Math.Clamp(request.Limit, 1, 200).ToString(CultureInfo.InvariantCulture)));
        var resp = await gateway.QueryRuntimeAsync(request.RuntimeCode, path, context.CancellationToken, request.TargetTenantId, MaguireOwnership.OwnerOf(context)).ConfigureAwait(false);

        return new MgResultsListResponse(
            resp.RuntimeCode,
            runId,
            resp.Coverage,
            resp.HttpStatus,
            resp.SampledAtUtc,
            resp.Payload,
            resp.ErrorMessage);
    }
}

/// <summary>
/// 查询指定运行产生的脱敏资产引用列表
/// </summary>
/// <param name="gateway">运行时网关</param>
[Operation(Id, Stability = Stability.Preview, ReadOnly = true, Expose = Expose.Http, Permission = MaguirePermissions.ResultsRead)]
public sealed class ListMgRunAssets(MaguireRuntimeGateway gateway) : IOperation<MgRunAssetsRequest, MgRunAssetsResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-results.assets";

    /// <inheritdoc />
    public async ValueTask<Result<MgRunAssetsResponse>> HandleAsync(MgRunAssetsRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var runId = request.RunId.Trim();

        var path = MaguireJsonHelpers.BuildPathWithQuery(
            $"/v1/runs/{Uri.EscapeDataString(runId)}/assets",
            ("cursor", request.Cursor),
            ("limit", Math.Clamp(request.Limit, 1, 200).ToString(CultureInfo.InvariantCulture)));
        var resp = await gateway.QueryRuntimeAsync(request.RuntimeCode, path, context.CancellationToken, request.TargetTenantId, MaguireOwnership.OwnerOf(context)).ConfigureAwait(false);

        return new MgRunAssetsResponse(
            resp.RuntimeCode,
            runId,
            resp.Coverage,
            resp.HttpStatus,
            resp.SampledAtUtc,
            resp.Payload,
            resp.ErrorMessage);
    }
}

/// <summary>
/// 查询目标运行时的采集数据集目录
/// </summary>
/// <param name="gateway">运行时网关</param>
[Operation(Id, Stability = Stability.Preview, ReadOnly = true, Expose = Expose.Http, Permission = MaguirePermissions.ResultsRead)]
public sealed class ListMgDatasets(MaguireRuntimeGateway gateway) : IOperation<MgDatasetsListRequest, MgDatasetsListResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-results.datasets";

    /// <inheritdoc />
    public async ValueTask<Result<MgDatasetsListResponse>> HandleAsync(MgDatasetsListRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var path = MaguireJsonHelpers.BuildPathWithQuery(
            "/v1/datasets",
            ("spiderId", request.SpiderId),
            ("packageId", request.PackageId));
        var resp = await gateway.QueryRuntimeAsync(request.RuntimeCode, path, context.CancellationToken, request.TargetTenantId, MaguireOwnership.OwnerOf(context)).ConfigureAwait(false);
        return MgDatasetParser.ParseDatasets(resp);
    }
}

/// <summary>
/// 按数据集查询强类型采集记录
/// </summary>
/// <param name="gateway">运行时网关</param>
[Operation(Id, Stability = Stability.Preview, ReadOnly = true, Expose = Expose.Http, Permission = MaguirePermissions.ResultsRead)]
public sealed class ListMgDatasetRecords(MaguireRuntimeGateway gateway) : IOperation<MgDatasetRecordsRequest, MgDatasetRecordsResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-results.dataset-records";

    /// <inheritdoc />
    public async ValueTask<Result<MgDatasetRecordsResponse>> HandleAsync(MgDatasetRecordsRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var schemaId = request.SchemaId.Trim();

        var path = MaguireJsonHelpers.BuildPathWithQuery(
            $"/v1/datasets/{Uri.EscapeDataString(schemaId)}/records",
            ("runId", request.RunId),
            ("businessKey", request.BusinessKey),
            ("latestOnly", request.LatestOnly ? "true" : "false"),
            ("q", request.Keyword),
            ("limit", Math.Clamp(request.Limit, 1, 500).ToString(CultureInfo.InvariantCulture)),
            ("offset", Math.Max(0, request.Offset).ToString(CultureInfo.InvariantCulture)));
        var resp = await gateway.QueryRuntimeAsync(request.RuntimeCode, path, context.CancellationToken, request.TargetTenantId, MaguireOwnership.OwnerOf(context)).ConfigureAwait(false);
        return MgDatasetParser.ParseRecords(resp, schemaId);
    }
}

/// <summary>
/// 导出指定数据集为 CSV 或 JSONL 文本
/// </summary>
/// <param name="gateway">运行时网关</param>
[Operation(Id, Stability = Stability.Preview, ReadOnly = true, Expose = Expose.Http, Permission = MaguirePermissions.ResultsRead)]
public sealed class ExportMgDataset(MaguireRuntimeGateway gateway) : IOperation<MgDatasetExportRequest, MgDatasetExportResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-results.dataset-export";

    /// <inheritdoc />
    public async ValueTask<Result<MgDatasetExportResponse>> HandleAsync(MgDatasetExportRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var schemaId = request.SchemaId.Trim();
        var format = string.IsNullOrWhiteSpace(request.Format) ? "csv" : request.Format.Trim().ToLowerInvariant();
        if (format is not ("csv" or "jsonl"))
        {
            return Error.Validation(MaguireErrors.ArgumentInvalid, MaguireMessages.ArgumentInvalid, MessageArguments.Of(("field", "format")));
        }

        var path = MaguireJsonHelpers.BuildPathWithQuery(
            $"/v1/datasets/{Uri.EscapeDataString(schemaId)}/export",
            ("format", format),
            ("runId", request.RunId),
            ("latestOnly", request.LatestOnly ? "true" : "false"),
            ("q", request.Keyword));
        var accept = format == "csv" ? "text/csv" : "application/x-ndjson";
        var resp = await gateway.GetTextAsync(request.RuntimeCode, path, accept, context.CancellationToken, request.TargetTenantId, MaguireOwnership.OwnerOf(context)).ConfigureAwait(false);
        var fileName = !string.IsNullOrWhiteSpace(resp.FileName)
            ? resp.FileName
            : $"{MgDatasetParser.SanitizeFileName(schemaId)}.{format}";
        var contentType = !string.IsNullOrWhiteSpace(resp.ContentType) && resp.IsSuccess
            ? resp.ContentType
            : format == "csv" ? "text/csv" : "application/x-ndjson";

        return new MgDatasetExportResponse(
            resp.RuntimeCode,
            schemaId,
            resp.Coverage,
            fileName,
            contentType,
            resp.Content,
            resp.ErrorMessage);
    }
}

/// <summary>
/// 导出实时物理数据字典（Markdown、CSV 或 JSON）
/// </summary>
/// <param name="gateway">运行时网关</param>
[Operation(Id, Stability = Stability.Preview, ReadOnly = true, Expose = Expose.Http, Permission = MaguirePermissions.ResultsRead)]
public sealed class ExportMgDatasetDictionaryDoc(MaguireRuntimeGateway gateway) : IOperation<MgDatasetDictionaryRequest, MgDatasetDictionaryResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-results.dataset-dictionary";

    /// <inheritdoc />
    public async ValueTask<Result<MgDatasetDictionaryResponse>> HandleAsync(MgDatasetDictionaryRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var format = string.IsNullOrWhiteSpace(request.Format) ? "markdown" : request.Format.Trim().ToLowerInvariant();
        if (format == "md")
        {
            format = "markdown";
        }

        if (format is not ("markdown" or "csv" or "json"))
        {
            return Error.Validation(MaguireErrors.ArgumentInvalid, MaguireMessages.ArgumentInvalid, MessageArguments.Of(("field", "format")));
        }

        var path = MaguireJsonHelpers.BuildPathWithQuery(
            "/v1/datasets/dictionary",
            ("spiderId", request.SpiderId),
            ("packageId", request.PackageId),
            ("schemaId", request.SchemaId),
            ("format", format));
        var (accept, defaultContentType, extension) = format switch
        {
            "csv" => ("text/csv", "text/csv; charset=utf-8", "csv"),
            "json" => ("application/json", "application/json; charset=utf-8", "json"),
            _ => ("text/markdown", "text/markdown; charset=utf-8", "md"),
        };

        var resp = await gateway.GetTextAsync(request.RuntimeCode, path, accept, context.CancellationToken, request.TargetTenantId, MaguireOwnership.OwnerOf(context)).ConfigureAwait(false);
        var scopeRaw = !string.IsNullOrWhiteSpace(request.SchemaId)
            ? request.SchemaId.Trim()
            : !string.IsNullOrWhiteSpace(request.SpiderId)
                ? request.SpiderId.Trim()
                : !string.IsNullOrWhiteSpace(request.PackageId)
                    ? request.PackageId.Trim()
                    : "all";
        var fileName = !string.IsNullOrWhiteSpace(resp.FileName)
            ? resp.FileName
            : $"maguire-dictionary-{MgDatasetParser.SanitizeFileName(scopeRaw)}.{extension}";
        var contentType = !string.IsNullOrWhiteSpace(resp.ContentType) && resp.IsSuccess
            ? resp.ContentType
            : defaultContentType;

        return new MgDatasetDictionaryResponse(
            resp.RuntimeCode,
            resp.Coverage,
            format,
            contentType,
            fileName,
            resp.Content,
            resp.ErrorMessage);
    }
}

/// <summary>
/// 数据集目录与记录 JSON 强类型解析器
/// </summary>
internal static class MgDatasetParser
{
    /// <summary>
    /// 解析数据集目录响应
    /// </summary>
    /// <param name="resp">运行时网关响应</param>
    /// <returns>强类型数据集目录响应</returns>
    public static MgDatasetsListResponse ParseDatasets(RuntimeGatewayResponse resp)
    {
        if (!resp.IsSuccess || resp.Payload is not { } root)
        {
            return new MgDatasetsListResponse(resp.RuntimeCode, resp.Coverage, resp.SampledAtUtc, [], resp.ErrorMessage);
        }

        var array = FindArray(root, "items", "datasets", "data");
        var items = new List<MgDatasetSummaryDto>();
        if (array is { ValueKind: JsonValueKind.Array } list)
        {
            foreach (var elem in list.EnumerateArray())
            {
                if (elem.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var schemaId = MaguireJsonHelpers.ReadString(elem, "schemaId", "id") ?? string.Empty;
                var tableName = MaguireJsonHelpers.ReadString(elem, "tableName", "table") ?? schemaId;
                var (columns, columnMetadata) = ReadColumns(elem, "columns");
                var columnCount = (int)Math.Clamp(MaguireJsonHelpers.ReadInt64(elem, "columnCount") ?? columns.Count, 0, int.MaxValue);
                items.Add(new MgDatasetSummaryDto(
                    schemaId,
                    tableName,
                    MaguireJsonHelpers.ReadString(elem, "spiderId"),
                    MaguireJsonHelpers.ReadString(elem, "displayName", "name"),
                    columns,
                    MaguireJsonHelpers.ReadInt64(elem, "rowCount", "totalCount", "count") ?? 0,
                    MaguireJsonHelpers.ReadString(elem, "latestRunId"),
                    ReadTimestamp(elem, "latestCollectedAtUtc", "updatedAtUtc"),
                    MaguireJsonHelpers.ReadString(elem, "packageId"),
                    MaguireJsonHelpers.ReadInt64(elem, "totalSizeBytes") ?? 0,
                    MaguireJsonHelpers.ReadInt64(elem, "tableSizeBytes") ?? 0,
                    MaguireJsonHelpers.ReadInt64(elem, "indexSizeBytes") ?? 0,
                    columnCount,
                    MaguireJsonHelpers.ReadString(elem, "description"),
                    columnMetadata));
            }
        }

        MgDatasetDatabaseInfoDto? database = null;
        if (MaguireJsonHelpers.ReadObject(root, "database") is { } dbObj)
        {
            database = new MgDatasetDatabaseInfoDto(
                MaguireJsonHelpers.ReadString(dbObj, "engine") ?? string.Empty,
                MaguireJsonHelpers.ReadString(dbObj, "databaseName") ?? string.Empty,
                MaguireJsonHelpers.ReadString(dbObj, "schemaName") ?? string.Empty,
                MaguireJsonHelpers.ReadString(dbObj, "serverVersion"),
                MaguireJsonHelpers.ReadInt64(dbObj, "databaseSizeBytes") ?? 0,
                MaguireJsonHelpers.ReadInt64(dbObj, "datasetsTotalSizeBytes") ?? 0,
                (int)Math.Clamp(MaguireJsonHelpers.ReadInt64(dbObj, "tableCount") ?? items.Count, 0, int.MaxValue),
                MaguireJsonHelpers.ReadInt64(dbObj, "totalRowCount") ?? 0);
        }

        return new MgDatasetsListResponse(resp.RuntimeCode, resp.Coverage, resp.SampledAtUtc, items, resp.ErrorMessage, database);
    }

    /// <summary>
    /// 过滤下载文件名中的非法字符
    /// </summary>
    /// <param name="raw">原始标识</param>
    /// <returns>安全文件名</returns>
    public static string SanitizeFileName(string raw)
    {
        var invalid = Path.GetInvalidFileNameChars().ToHashSet();
        return new string(raw.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
    }

    /// <summary>
    /// 解析数据集记录查询响应
    /// </summary>
    /// <param name="resp">运行时网关响应</param>
    /// <param name="schemaId">目标 Schema 标识</param>
    /// <returns>强类型数据集记录响应</returns>
    public static MgDatasetRecordsResponse ParseRecords(RuntimeGatewayResponse resp, string schemaId)
    {
        if (!resp.IsSuccess || resp.Payload is not { } root)
        {
            return new MgDatasetRecordsResponse(resp.RuntimeCode, schemaId, null, null, resp.Coverage, resp.SampledAtUtc, [], 0, [], resp.ErrorMessage);
        }

        var (columns, columnMetadata) = ReadColumns(root, "columns");
        var columnSet = new HashSet<string>(columns, StringComparer.OrdinalIgnoreCase);
        var array = FindArray(root, "items", "records", "rows", "data");
        var items = new List<MgDatasetRecordItem>();
        if (array is { ValueKind: JsonValueKind.Array } list)
        {
            foreach (var elem in list.EnumerateArray())
            {
                if (elem.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var fields = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
                var payloadObj = MaguireJsonHelpers.ReadObject(elem, "fields")
                    ?? MaguireJsonHelpers.ReadObject(elem, "payload");
                var rawPayloadObj = MaguireJsonHelpers.ReadObject(elem, "rawPayload") ?? payloadObj;
                var rawPayload = rawPayloadObj is { } pObj ? pObj.GetRawText() : elem.GetRawText();
                if (payloadObj is { ValueKind: JsonValueKind.Object } source)
                {
                    foreach (var prop in source.EnumerateObject())
                    {
                        fields[prop.Name] = FormatJsonValue(prop.Value);
                        if (columnSet.Add(prop.Name))
                        {
                            columns.Add(prop.Name);
                            columnMetadata.Add(new MgDatasetColumnMeta(prop.Name, prop.Name, "TEXT"));
                        }
                    }
                }

                var attemptVal = MaguireJsonHelpers.ReadInt64(elem, "attemptEpoch");
                items.Add(new MgDatasetRecordItem(
                    MaguireJsonHelpers.ReadString(elem, "resultId", "id") ?? string.Empty,
                    MaguireJsonHelpers.ReadString(elem, "runId"),
                    MaguireJsonHelpers.ReadString(elem, "taskId"),
                    attemptVal is null ? null : (int)Math.Clamp(attemptVal.Value, int.MinValue, int.MaxValue),
                    MaguireJsonHelpers.ReadString(elem, "exchangeId"),
                    MaguireJsonHelpers.ReadString(elem, "businessKey"),
                    ReadTimestamp(elem, "collectedAtUtc", "createdAtUtc"),
                    fields,
                    rawPayload));
            }
        }

        var total = MaguireJsonHelpers.ReadInt64(root, "totalCount", "total") ?? items.Count;
        return new MgDatasetRecordsResponse(
            resp.RuntimeCode,
            MaguireJsonHelpers.ReadString(root, "schemaId") ?? schemaId,
            MaguireJsonHelpers.ReadString(root, "tableName", "table"),
            MaguireJsonHelpers.ReadString(root, "spiderId"),
            resp.Coverage,
            resp.SampledAtUtc,
            columns,
            total,
            items,
            resp.ErrorMessage,
            MaguireJsonHelpers.ReadString(root, "displayName", "name"),
            MaguireJsonHelpers.ReadString(root, "description"),
            columnMetadata);
    }

    /// <summary>
    /// 在 JSON 响应中查找指定候选名称的数组
    /// </summary>
    /// <param name="root">根元素</param>
    /// <param name="names">候选数组属性名</param>
    /// <returns>匹配的数组元素或空</returns>
    private static JsonElement? FindArray(JsonElement root, params string[] names)
    {
        if (root.ValueKind == JsonValueKind.Array)
        {
            return root;
        }

        if (root.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (var name in names)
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
    /// 读取列名及富化列元数据数组属性
    /// </summary>
    /// <param name="element">源 JSON 对象</param>
    /// <param name="propertyName">属性名</param>
    /// <returns>列名列表与列元数据列表</returns>
    private static (List<string> Names, List<MgDatasetColumnMeta> Metadata) ReadColumns(JsonElement element, string propertyName)
    {
        var names = new List<string>();
        var metadata = new List<MgDatasetColumnMeta>();
        if (element.ValueKind != JsonValueKind.Object)
        {
            return (names, metadata);
        }

        foreach (var prop in element.EnumerateObject())
        {
            if (!string.Equals(prop.Name, propertyName, StringComparison.OrdinalIgnoreCase) || prop.Value.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var item in prop.Value.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } str)
                {
                    names.Add(str);
                    metadata.Add(new MgDatasetColumnMeta(str, str, "TEXT"));
                }
                else if (item.ValueKind == JsonValueKind.Object
                    && MaguireJsonHelpers.ReadString(item, "name", "sourceName") is { Length: > 0 } colName)
                {
                    names.Add(colName);
                    var sourceName = MaguireJsonHelpers.ReadString(item, "sourceName", "name") ?? colName;
                    var dataType = MaguireJsonHelpers.ReadString(item, "dataType", "type") ?? "TEXT";
                    var label = MaguireJsonHelpers.ReadString(item, "label");
                    var description = MaguireJsonHelpers.ReadString(item, "description");
                    var valueMap = ReadStringDictionary(item, "valueMap");
                    metadata.Add(new MgDatasetColumnMeta(colName, sourceName, dataType, label, description, valueMap));
                }
            }

            break;
        }

        return (names, metadata);
    }

    /// <summary>
    /// 读取字符串键值字典属性（如码值映射 valueMap）
    /// </summary>
    /// <param name="element">源 JSON 对象</param>
    /// <param name="propertyName">属性名</param>
    /// <returns>非空字典或空</returns>
    private static Dictionary<string, string>? ReadStringDictionary(JsonElement element, string propertyName)
    {
        if (MaguireJsonHelpers.ReadObject(element, propertyName) is not { } obj)
        {
            return null;
        }

        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var prop in obj.EnumerateObject())
        {
            var value = FormatJsonValue(prop.Value);
            if (value is not null)
            {
                map[prop.Name] = value;
            }
        }

        return map.Count == 0 ? null : map;
    }

    /// <summary>
    /// 读取可选 UTC 时间戳属性
    /// </summary>
    /// <param name="element">源 JSON 对象</param>
    /// <param name="propertyNames">候选属性名</param>
    /// <returns>解析后的时间或空</returns>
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
    /// 将任意 JSON 标量或复合值格式化为展示字符串
    /// </summary>
    /// <param name="value">JSON 值</param>
    /// <returns>格式化后的字符串或空</returns>
    private static string? FormatJsonValue(JsonElement value)
        => value.ValueKind switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            JsonValueKind.String => value.GetString(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.Number => value.GetRawText(),
            _ => value.GetRawText(),
        };
}
