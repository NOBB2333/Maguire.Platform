// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.ComponentModel.DataAnnotations;
using System.Text.Json;

namespace XiHan.BasicApp.Maguire.Operations.MgResults;

/// <summary>
/// 采集结果列表查询请求
/// </summary>
/// <param name="RunId">目标运行标识</param>
/// <param name="RuntimeCode">可选运行时编码</param>
/// <param name="Cursor">游标分页令牌</param>
/// <param name="Limit">单页条数（1–200）</param>
/// <param name="TargetTenantId">可选目标租户</param>
/// <param name="BusinessKey">可选业务键过滤</param>
public sealed record MgResultsListRequest(
    [Required, StringLength(128, MinimumLength = 1)] string RunId,
    [StringLength(64)] string? RuntimeCode = null,
    [StringLength(256)] string? Cursor = null,
    [Range(1, 200)] int Limit = 50,
    [StringLength(64)] string? TargetTenantId = null,
    [StringLength(256)] string? BusinessKey = null);

/// <summary>
/// 采集结果列表响应
/// </summary>
/// <param name="RuntimeCode">运行时编码</param>
/// <param name="RunId">运行标识</param>
/// <param name="Coverage">数据覆盖度</param>
/// <param name="HttpStatus">远端状态码</param>
/// <param name="SampledAtUtc">采样时间（UTC）</param>
/// <param name="Data">结果记录 JSON</param>
/// <param name="ErrorMessage">失败诊断信息</param>
public sealed record MgResultsListResponse(
    string RuntimeCode,
    string RunId,
    string Coverage,
    int HttpStatus,
    DateTimeOffset SampledAtUtc,
    JsonElement? Data,
    string? ErrorMessage);

/// <summary>
/// 运行关联资产查询请求
/// </summary>
/// <param name="RunId">目标运行标识</param>
/// <param name="RuntimeCode">可选运行时编码</param>
/// <param name="Cursor">游标分页令牌</param>
/// <param name="Limit">单页条数（1–200）</param>
/// <param name="TargetTenantId">可选目标租户</param>
public sealed record MgRunAssetsRequest(
    [Required, StringLength(128, MinimumLength = 1)] string RunId,
    [StringLength(64)] string? RuntimeCode = null,
    [StringLength(256)] string? Cursor = null,
    [Range(1, 200)] int Limit = 50,
    [StringLength(64)] string? TargetTenantId = null);

/// <summary>
/// 运行关联资产响应
/// </summary>
/// <param name="RuntimeCode">运行时编码</param>
/// <param name="RunId">运行标识</param>
/// <param name="Coverage">数据覆盖度</param>
/// <param name="HttpStatus">远端状态码</param>
/// <param name="SampledAtUtc">采样时间（UTC）</param>
/// <param name="Data">脱敏后的资产引用列表 JSON</param>
/// <param name="ErrorMessage">失败诊断信息</param>
public sealed record MgRunAssetsResponse(
    string RuntimeCode,
    string RunId,
    string Coverage,
    int HttpStatus,
    DateTimeOffset SampledAtUtc,
    JsonElement? Data,
    string? ErrorMessage);

/// <summary>
/// 采集数据集目录查询请求
/// </summary>
/// <param name="RuntimeCode">可选运行时编码</param>
/// <param name="TargetTenantId">可选目标租户</param>
/// <param name="SpiderId">可选爬虫标识过滤</param>
/// <param name="PackageId">可选制品包标识过滤</param>
public sealed record MgDatasetsListRequest(
    [StringLength(64)] string? RuntimeCode = null,
    [StringLength(64)] string? TargetTenantId = null,
    [StringLength(128)] string? SpiderId = null,
    [StringLength(128)] string? PackageId = null);

/// <summary>
/// 数据集物理数据库概览与存储统计
/// </summary>
/// <param name="Engine">数据库引擎名称</param>
/// <param name="DatabaseName">数据库名称</param>
/// <param name="SchemaName">数据集 Schema 名称</param>
/// <param name="ServerVersion">可选服务端版本信息</param>
/// <param name="DatabaseSizeBytes">数据库总占用字节数</param>
/// <param name="DatasetsTotalSizeBytes">数据集表合计占用字节数</param>
/// <param name="TableCount">数据集物理表数量</param>
/// <param name="TotalRowCount">数据集表累计总行数</param>
public sealed record MgDatasetDatabaseInfoDto(
    string Engine,
    string DatabaseName,
    string SchemaName,
    string? ServerVersion,
    long DatabaseSizeBytes,
    long DatasetsTotalSizeBytes,
    int TableCount,
    long TotalRowCount);

/// <summary>
/// 数据集业务列元数据
/// </summary>
/// <param name="Name">物理表列名</param>
/// <param name="SourceName">原始来源字段名</param>
/// <param name="DataType">物理列类型</param>
/// <param name="Label">可选显示标签（中文名等）</param>
/// <param name="Description">可选字段说明</param>
/// <param name="ValueMap">可选码值映射字典</param>
public sealed record MgDatasetColumnMeta(
    string Name,
    string SourceName,
    string DataType,
    string? Label = null,
    string? Description = null,
    IReadOnlyDictionary<string, string>? ValueMap = null);

/// <summary>
/// 采集数据集摘要信息
/// </summary>
/// <param name="SchemaId">数据集 Schema 标识</param>
/// <param name="TableName">物理表名</param>
/// <param name="SpiderId">所属爬虫标识</param>
/// <param name="DisplayName">显示名称</param>
/// <param name="Columns">字段列名列表</param>
/// <param name="RowCount">累计记录数</param>
/// <param name="LatestRunId">最近运行标识</param>
/// <param name="LatestCollectedAtUtc">最近采集时间（UTC）</param>
/// <param name="PackageId">所属制品包标识</param>
/// <param name="TotalSizeBytes">表与索引总占用字节数</param>
/// <param name="TableSizeBytes">数据表本体占用字节数</param>
/// <param name="IndexSizeBytes">索引占用字节数</param>
/// <param name="ColumnCount">物理表列数量</param>
/// <param name="Description">数据集表说明</param>
/// <param name="ColumnMetadata">富化后的业务列元数据列表</param>
public sealed record MgDatasetSummaryDto(
    string SchemaId,
    string TableName,
    string? SpiderId,
    string? DisplayName,
    IReadOnlyList<string> Columns,
    long RowCount,
    string? LatestRunId,
    DateTimeOffset? LatestCollectedAtUtc,
    string? PackageId = null,
    long TotalSizeBytes = 0,
    long TableSizeBytes = 0,
    long IndexSizeBytes = 0,
    int ColumnCount = 0,
    string? Description = null,
    IReadOnlyList<MgDatasetColumnMeta>? ColumnMetadata = null);

/// <summary>
/// 采集数据集目录响应
/// </summary>
/// <param name="RuntimeCode">运行时编码</param>
/// <param name="Coverage">数据覆盖度</param>
/// <param name="SampledAtUtc">采样时间（UTC）</param>
/// <param name="Items">数据集列表</param>
/// <param name="ErrorMessage">失败诊断信息</param>
/// <param name="Database">物理数据库概览与存储统计</param>
public sealed record MgDatasetsListResponse(
    string RuntimeCode,
    string Coverage,
    DateTimeOffset SampledAtUtc,
    IReadOnlyList<MgDatasetSummaryDto> Items,
    string? ErrorMessage,
    MgDatasetDatabaseInfoDto? Database = null);

/// <summary>
/// 数据集记录查询请求
/// </summary>
/// <param name="SchemaId">目标数据集 Schema 标识</param>
/// <param name="RuntimeCode">可选运行时编码</param>
/// <param name="RunId">可选运行标识过滤</param>
/// <param name="BusinessKey">可选业务键过滤</param>
/// <param name="LatestOnly">是否仅返回每个业务键的最新记录</param>
/// <param name="Keyword">可选关键字过滤</param>
/// <param name="Limit">单页条数（1–500）</param>
/// <param name="Offset">跳过条数</param>
/// <param name="TargetTenantId">可选目标租户</param>
public sealed record MgDatasetRecordsRequest(
    [Required, StringLength(128, MinimumLength = 1)] string SchemaId,
    [StringLength(64)] string? RuntimeCode = null,
    [StringLength(128)] string? RunId = null,
    [StringLength(256)] string? BusinessKey = null,
    bool LatestOnly = true,
    [StringLength(256)] string? Keyword = null,
    [Range(1, 500)] int Limit = 50,
    [Range(0, int.MaxValue)] int Offset = 0,
    [StringLength(64)] string? TargetTenantId = null);

/// <summary>
/// 数据集单条强类型记录
/// </summary>
/// <param name="ResultId">结果记录标识</param>
/// <param name="RunId">所属运行标识</param>
/// <param name="TaskId">所属任务标识</param>
/// <param name="AttemptEpoch">尝试代次</param>
/// <param name="ExchangeId">关联抓包标识</param>
/// <param name="BusinessKey">业务键</param>
/// <param name="CollectedAtUtc">采集时间（UTC）</param>
/// <param name="Fields">扁平化字段字典</param>
/// <param name="RawPayloadJson">原始载荷 JSON 文本</param>
public sealed record MgDatasetRecordItem(
    string ResultId,
    string? RunId,
    string? TaskId,
    int? AttemptEpoch,
    string? ExchangeId,
    string? BusinessKey,
    DateTimeOffset? CollectedAtUtc,
    Dictionary<string, string?> Fields,
    string RawPayloadJson);

/// <summary>
/// 数据集记录查询响应
/// </summary>
/// <param name="RuntimeCode">运行时编码</param>
/// <param name="SchemaId">数据集 Schema 标识</param>
/// <param name="TableName">物理表名</param>
/// <param name="SpiderId">所属爬虫标识</param>
/// <param name="Coverage">数据覆盖度</param>
/// <param name="SampledAtUtc">采样时间（UTC）</param>
/// <param name="Columns">列清单</param>
/// <param name="TotalCount">记录总数</param>
/// <param name="Items">记录明细列表</param>
/// <param name="ErrorMessage">失败诊断信息</param>
/// <param name="DisplayName">数据集显示名称</param>
/// <param name="Description">数据集表说明</param>
/// <param name="ColumnMetadata">富化后的业务列元数据列表</param>
public sealed record MgDatasetRecordsResponse(
    string RuntimeCode,
    string SchemaId,
    string? TableName,
    string? SpiderId,
    string Coverage,
    DateTimeOffset SampledAtUtc,
    IReadOnlyList<string> Columns,
    long TotalCount,
    IReadOnlyList<MgDatasetRecordItem> Items,
    string? ErrorMessage,
    string? DisplayName = null,
    string? Description = null,
    IReadOnlyList<MgDatasetColumnMeta>? ColumnMetadata = null);

/// <summary>
/// 数据集导出请求
/// </summary>
/// <param name="SchemaId">目标数据集 Schema 标识</param>
/// <param name="Format">导出格式（csv 或 jsonl）</param>
/// <param name="RuntimeCode">可选运行时编码</param>
/// <param name="RunId">可选运行标识过滤</param>
/// <param name="LatestOnly">是否仅导出最新记录</param>
/// <param name="Keyword">可选关键字过滤</param>
/// <param name="TargetTenantId">可选目标租户</param>
public sealed record MgDatasetExportRequest(
    [Required, StringLength(128, MinimumLength = 1)] string SchemaId,
    [StringLength(16)] string Format = "csv",
    [StringLength(64)] string? RuntimeCode = null,
    [StringLength(128)] string? RunId = null,
    bool LatestOnly = true,
    [StringLength(256)] string? Keyword = null,
    [StringLength(64)] string? TargetTenantId = null);

/// <summary>
/// 数据集导出响应
/// </summary>
/// <param name="RuntimeCode">运行时编码</param>
/// <param name="SchemaId">数据集 Schema 标识</param>
/// <param name="Coverage">数据覆盖度</param>
/// <param name="FileName">建议导出文件名</param>
/// <param name="ContentType">文件 MIME 类型</param>
/// <param name="Content">导出的文本内容</param>
/// <param name="ErrorMessage">失败诊断信息</param>
public sealed record MgDatasetExportResponse(
    string RuntimeCode,
    string SchemaId,
    string Coverage,
    string FileName,
    string ContentType,
    string Content,
    string? ErrorMessage);

/// <summary>
/// 数据集物理数据字典导出请求
/// </summary>
/// <param name="RuntimeCode">可选运行时编码</param>
/// <param name="TargetTenantId">可选目标租户</param>
/// <param name="SpiderId">可选爬虫标识过滤</param>
/// <param name="PackageId">可选制品包标识过滤</param>
/// <param name="SchemaId">可选数据集 Schema 标识过滤</param>
/// <param name="Format">导出格式（markdown、csv 或 json）</param>
public sealed record MgDatasetDictionaryRequest(
    [StringLength(64)] string? RuntimeCode = null,
    [StringLength(64)] string? TargetTenantId = null,
    [StringLength(128)] string? SpiderId = null,
    [StringLength(128)] string? PackageId = null,
    [StringLength(128)] string? SchemaId = null,
    [StringLength(16)] string Format = "markdown");

/// <summary>
/// 数据集物理数据字典导出响应
/// </summary>
/// <param name="RuntimeCode">运行时编码</param>
/// <param name="Coverage">数据覆盖度</param>
/// <param name="Format">导出格式（markdown、csv 或 json）</param>
/// <param name="ContentType">文件 MIME 类型</param>
/// <param name="FileName">建议导出文件名</param>
/// <param name="Content">导出的字典文本内容</param>
/// <param name="ErrorMessage">失败诊断信息</param>
public sealed record MgDatasetDictionaryResponse(
    string RuntimeCode,
    string Coverage,
    string Format,
    string ContentType,
    string FileName,
    string Content,
    string? ErrorMessage = null);
