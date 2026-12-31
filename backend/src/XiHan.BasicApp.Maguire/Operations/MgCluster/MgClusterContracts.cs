// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.ComponentModel.DataAnnotations;
using System.Text.Json;

namespace XiHan.BasicApp.Maguire.Operations.MgCluster;

/// <summary>
/// 集群工作节点查询请求
/// </summary>
/// <param name="RuntimeCode">可选运行时编码</param>
/// <param name="WorkerId">可选指定节点标识（填值时附带活动详情）</param>
public sealed record MgClusterWorkersRequest(
    [StringLength(64)] string? RuntimeCode = null,
    [StringLength(128)] string? WorkerId = null);

/// <summary>
/// 集群工作节点响应
/// </summary>
/// <param name="RuntimeCode">运行时编码</param>
/// <param name="Coverage">数据覆盖度</param>
/// <param name="HttpStatus">远端状态码</param>
/// <param name="SampledAtUtc">采样时间（UTC）</param>
/// <param name="Workers">工作节点列表 JSON</param>
/// <param name="Activity">可选单节点活动详情 JSON</param>
/// <param name="ErrorMessage">失败诊断信息</param>
public sealed record MgClusterWorkersResponse(
    string RuntimeCode,
    string Coverage,
    int HttpStatus,
    DateTimeOffset SampledAtUtc,
    JsonElement? Workers,
    JsonElement? Activity,
    string? ErrorMessage);

/// <summary>
/// 集群通用查询请求
/// </summary>
/// <param name="RuntimeCode">可选运行时编码</param>
public sealed record MgClusterQueryRequest([StringLength(64)] string? RuntimeCode = null);

/// <summary>
/// 集群分区归属响应
/// </summary>
/// <param name="RuntimeCode">运行时编码</param>
/// <param name="Coverage">数据覆盖度</param>
/// <param name="HttpStatus">远端状态码</param>
/// <param name="SampledAtUtc">采样时间（UTC）</param>
/// <param name="Partitions">分区归属列表 JSON</param>
/// <param name="ErrorMessage">失败诊断信息</param>
public sealed record MgClusterPartitionsResponse(
    string RuntimeCode,
    string Coverage,
    int HttpStatus,
    DateTimeOffset SampledAtUtc,
    JsonElement? Partitions,
    string? ErrorMessage);

/// <summary>
/// 集群拓扑聚合响应
/// </summary>
/// <param name="RuntimeCode">运行时编码</param>
/// <param name="Coverage">数据覆盖度</param>
/// <param name="SampledAtUtc">采样时间（UTC）</param>
/// <param name="WorkerCount">节点总数</param>
/// <param name="PartitionCount">分区总数</param>
/// <param name="Capabilities">运行时能力 JSON</param>
/// <param name="Workers">节点明细 JSON</param>
/// <param name="Partitions">分区明细 JSON</param>
/// <param name="ErrorMessage">失败诊断信息</param>
/// <param name="WorkerActivities">各节点活动与资源遥测映射 JSON</param>
public sealed record MgClusterTopologyResponse(
    string RuntimeCode,
    string Coverage,
    DateTimeOffset SampledAtUtc,
    int? WorkerCount,
    int? PartitionCount,
    JsonElement? Capabilities,
    JsonElement? Workers,
    JsonElement? Partitions,
    string? ErrorMessage,
    JsonElement? WorkerActivities = null);

/// <summary>
/// 节点排空请求（预览或执行）
/// </summary>
/// <param name="WorkerId">目标节点标识</param>
/// <param name="RuntimeCode">可选运行时编码</param>
/// <param name="Reason">排空原因说明</param>
public sealed record MgWorkerDrainRequest(
    [Required, StringLength(128, MinimumLength = 1)] string WorkerId,
    [StringLength(64)] string? RuntimeCode = null,
    [StringLength(256)] string? Reason = null);

/// <summary>
/// 节点排空影响预览响应
/// </summary>
/// <param name="RuntimeCode">运行时编码</param>
/// <param name="WorkerId">目标节点标识</param>
/// <param name="Coverage">数据覆盖度</param>
/// <param name="SampledAtUtc">采样时间（UTC）</param>
/// <param name="Activity">节点当前活动 JSON</param>
/// <param name="Partitions">当前集群分区 JSON</param>
/// <param name="ErrorMessage">失败诊断信息</param>
public sealed record MgWorkerDrainPreviewResponse(
    string RuntimeCode,
    string WorkerId,
    string Coverage,
    DateTimeOffset SampledAtUtc,
    JsonElement? Activity,
    JsonElement? Partitions,
    string? ErrorMessage);

/// <summary>
/// 节点排空执行响应
/// </summary>
/// <param name="RuntimeCode">运行时编码</param>
/// <param name="WorkerId">目标节点标识</param>
/// <param name="HttpStatus">远端状态码</param>
/// <param name="SampledAtUtc">执行时间（UTC）</param>
/// <param name="Data">远端返回 JSON</param>
public sealed record MgWorkerDrainResponse(
    string RuntimeCode,
    string WorkerId,
    int HttpStatus,
    DateTimeOffset SampledAtUtc,
    JsonElement? Data);

/// <summary>
/// 集群分区 HRW 重均衡请求
/// </summary>
/// <param name="RuntimeCode">目标运行时编码（必填）</param>
public sealed record MgClusterRebalanceRequest(
    [Required, StringLength(64, MinimumLength = 1)] string RuntimeCode);

/// <summary>
/// 集群分区 HRW 重均衡响应
/// </summary>
/// <param name="RuntimeCode">运行时编码</param>
/// <param name="HttpStatus">远端 HTTP 状态码</param>
/// <param name="SampledAtUtc">执行时间（UTC）</param>
/// <param name="Data">远端返回 JSON</param>
public sealed record MgClusterRebalanceResponse(
    string RuntimeCode,
    int HttpStatus,
    DateTimeOffset SampledAtUtc,
    JsonElement? Data);
