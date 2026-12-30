// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.ComponentModel.DataAnnotations;

namespace XiHan.BasicApp.Maguire.Operations.MgTraces;

/// <summary>
/// 按运行查询 HTTP 抓包列表请求
/// </summary>
/// <param name="RunId">目标运行标识</param>
/// <param name="RuntimeCode">可选运行时编码</param>
/// <param name="StatusClass">可选状态码分类（如 2xx、4xx、5xx、error）</param>
/// <param name="Method">可选 HTTP 方法过滤</param>
/// <param name="WorkerId">可选执行节点标识</param>
/// <param name="TaskId">可选任务标识过滤</param>
/// <param name="Keyword">可选关键字过滤</param>
/// <param name="Limit">单页条数（1–500）</param>
/// <param name="Offset">跳过条数</param>
/// <param name="TargetTenantId">可选目标租户</param>
public sealed record MgTracesByRunRequest(
    [Required, StringLength(128, MinimumLength = 1)] string RunId,
    [StringLength(64)] string? RuntimeCode = null,
    [StringLength(16)] string? StatusClass = null,
    [StringLength(16)] string? Method = null,
    [StringLength(128)] string? WorkerId = null,
    [StringLength(128)] string? TaskId = null,
    [StringLength(256)] string? Keyword = null,
    [Range(1, 500)] int Limit = 50,
    [Range(0, int.MaxValue)] int Offset = 0,
    [StringLength(64)] string? TargetTenantId = null);

/// <summary>
/// 按任务查询 HTTP 抓包列表请求
/// </summary>
/// <param name="TaskId">目标任务标识</param>
/// <param name="RuntimeCode">可选运行时编码</param>
/// <param name="TargetTenantId">可选目标租户</param>
public sealed record MgTracesByTaskRequest(
    [Required, StringLength(128, MinimumLength = 1)] string TaskId,
    [StringLength(64)] string? RuntimeCode = null,
    [StringLength(64)] string? TargetTenantId = null);

/// <summary>
/// 单条 HTTP 抓包详情查询请求
/// </summary>
/// <param name="ExchangeId">抓包交互唯一标识</param>
/// <param name="RuntimeCode">可选运行时编码</param>
/// <param name="TargetTenantId">可选目标租户</param>
public sealed record MgTraceGetRequest(
    [Required, StringLength(128, MinimumLength = 1)] string ExchangeId,
    [StringLength(64)] string? RuntimeCode = null,
    [StringLength(64)] string? TargetTenantId = null);

/// <summary>
/// HTTP 请求响应抓包摘要条目
/// </summary>
/// <param name="ExchangeId">交互唯一标识</param>
/// <param name="RunId">所属运行标识</param>
/// <param name="TaskId">所属任务标识</param>
/// <param name="AttemptEpoch">尝试代次</param>
/// <param name="HopIndex">重定向跳序号</param>
/// <param name="WorkerId">执行节点标识</param>
/// <param name="Scheme">协议方案</param>
/// <param name="Method">HTTP 方法</param>
/// <param name="Url">请求地址</param>
/// <param name="OriginHost">源主机名</param>
/// <param name="FinalUrl">重定向后的最终地址</param>
/// <param name="StatusCode">HTTP 响应状态码</param>
/// <param name="RequestContentType">请求内容类型</param>
/// <param name="RequestBytes">请求字节数</param>
/// <param name="ResponseContentType">响应内容类型</param>
/// <param name="ResponseBytes">响应字节数</param>
/// <param name="StartedAtUtc">开始时间（UTC）</param>
/// <param name="CompletedAtUtc">完成时间（UTC）</param>
/// <param name="AdmissionWaitMs">准入等待毫秒</param>
/// <param name="ConnectHeadersMs">连接与响应头耗时毫秒</param>
/// <param name="BodyReadMs">响应体读取耗时毫秒</param>
/// <param name="DurationMs">总耗时毫秒</param>
/// <param name="ErrorCategory">错误类别</param>
/// <param name="ErrorMessage">错误诊断信息</param>
public sealed record MgHttpExchangeSummaryDto(
    string ExchangeId,
    string? RunId,
    string? TaskId,
    int? AttemptEpoch,
    int? HopIndex,
    string? WorkerId,
    string? Scheme,
    string Method,
    string Url,
    string? OriginHost,
    string? FinalUrl,
    int? StatusCode,
    string? RequestContentType,
    long? RequestBytes,
    string? ResponseContentType,
    long? ResponseBytes,
    DateTimeOffset? StartedAtUtc,
    DateTimeOffset? CompletedAtUtc,
    long? AdmissionWaitMs,
    long? ConnectHeadersMs,
    long? BodyReadMs,
    long? DurationMs,
    string? ErrorCategory,
    string? ErrorMessage);

/// <summary>
/// HTTP 抓包列表强类型响应
/// </summary>
/// <param name="RuntimeCode">运行时编码</param>
/// <param name="RunId">所属运行标识</param>
/// <param name="Coverage">数据覆盖度</param>
/// <param name="SampledAtUtc">采样时间（UTC）</param>
/// <param name="TotalCount">符合条件的总条数</param>
/// <param name="Items">抓包摘要列表</param>
/// <param name="ErrorMessage">失败诊断信息</param>
public sealed record MgHttpExchangeListResponse(
    string RuntimeCode,
    string? RunId,
    string Coverage,
    DateTimeOffset SampledAtUtc,
    long TotalCount,
    IReadOnlyList<MgHttpExchangeSummaryDto> Items,
    string? ErrorMessage);

/// <summary>
/// HTTP 抓包详情强类型响应
/// </summary>
/// <param name="RuntimeCode">运行时编码</param>
/// <param name="Coverage">数据覆盖度</param>
/// <param name="SampledAtUtc">采样时间（UTC）</param>
/// <param name="ExchangeId">交互唯一标识</param>
/// <param name="RunId">所属运行标识</param>
/// <param name="TaskId">所属任务标识</param>
/// <param name="AttemptEpoch">尝试代次</param>
/// <param name="HopIndex">重定向跳序号</param>
/// <param name="WorkerId">执行节点标识</param>
/// <param name="WorkerIncarnation">节点进程代次</param>
/// <param name="WorkerHost">节点主机名</param>
/// <param name="WorkerIp">节点 IP 地址</param>
/// <param name="PartitionId">分区编号</param>
/// <param name="Scheme">协议方案</param>
/// <param name="Method">HTTP 方法</param>
/// <param name="Url">请求地址</param>
/// <param name="OriginHost">源主机名</param>
/// <param name="FinalUrl">最终响应地址</param>
/// <param name="RemoteIp">远端服务端 IP</param>
/// <param name="ProtocolVersion">HTTP 协议版本</param>
/// <param name="RequestHeaders">请求头映射</param>
/// <param name="RequestContentType">请求内容类型</param>
/// <param name="RequestBytes">请求字节数</param>
/// <param name="RequestBody">请求体文本</param>
/// <param name="RequestBodyTruncated">请求体是否被截断</param>
/// <param name="StatusCode">HTTP 状态码</param>
/// <param name="ResponseHeaders">响应头映射</param>
/// <param name="ResponseContentType">响应内容类型</param>
/// <param name="ResponseBytes">响应字节数</param>
/// <param name="ResponseBody">响应体文本</param>
/// <param name="ResponseBodyTruncated">响应体是否被截断</param>
/// <param name="StartedAtUtc">开始时间（UTC）</param>
/// <param name="CompletedAtUtc">完成时间（UTC）</param>
/// <param name="AdmissionWaitMs">准入等待耗时毫秒</param>
/// <param name="ConnectHeadersMs">建连及收头耗时毫秒</param>
/// <param name="BodyReadMs">读体耗时毫秒</param>
/// <param name="DurationMs">总耗时毫秒</param>
/// <param name="ErrorCategory">错误类别</param>
/// <param name="ErrorMessage">远端错误消息或网关诊断</param>
public sealed record MgHttpExchangeDetailResponse(
    string RuntimeCode,
    string Coverage,
    DateTimeOffset SampledAtUtc,
    string ExchangeId,
    string? RunId,
    string? TaskId,
    int? AttemptEpoch,
    int? HopIndex,
    string? WorkerId,
    string? WorkerIncarnation,
    string? WorkerHost,
    string? WorkerIp,
    int? PartitionId,
    string? Scheme,
    string Method,
    string Url,
    string? OriginHost,
    string? FinalUrl,
    string? RemoteIp,
    string? ProtocolVersion,
    Dictionary<string, string> RequestHeaders,
    string? RequestContentType,
    long? RequestBytes,
    string? RequestBody,
    bool RequestBodyTruncated,
    int? StatusCode,
    Dictionary<string, string> ResponseHeaders,
    string? ResponseContentType,
    long? ResponseBytes,
    string? ResponseBody,
    bool ResponseBodyTruncated,
    DateTimeOffset? StartedAtUtc,
    DateTimeOffset? CompletedAtUtc,
    long? AdmissionWaitMs,
    long? ConnectHeadersMs,
    long? BodyReadMs,
    long? DurationMs,
    string? ErrorCategory,
    string? ErrorMessage);
