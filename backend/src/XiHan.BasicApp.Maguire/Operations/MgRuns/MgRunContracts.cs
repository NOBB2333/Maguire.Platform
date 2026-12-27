// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.ComponentModel.DataAnnotations;
using System.Text.Json;

namespace XiHan.BasicApp.Maguire.Operations.MgRuns;

/// <summary>
/// 运行列表查询请求
/// </summary>
/// <param name="RuntimeCode">可选运行时编码</param>
/// <param name="SpiderId">可选爬虫标识</param>
/// <param name="State">可选状态过滤</param>
/// <param name="TargetTenantId">可选租户标识</param>
/// <param name="Cursor">游标分页令牌</param>
/// <param name="Limit">单页条数（1–200）</param>
public sealed record MgRunsListRequest(
    [StringLength(64)] string? RuntimeCode = null,
    [StringLength(128)] string? SpiderId = null,
    [StringLength(32)] string? State = null,
    [StringLength(64)] string? TargetTenantId = null,
    [StringLength(256)] string? Cursor = null,
    [Range(1, 200)] int Limit = 50);

/// <summary>
/// 运行列表响应
/// </summary>
/// <param name="RuntimeCode">运行时编码</param>
/// <param name="Coverage">数据覆盖度</param>
/// <param name="HttpStatus">远端 HTTP 状态码</param>
/// <param name="SampledAtUtc">采样时间（UTC）</param>
/// <param name="Data">远端运行目录 JSON</param>
/// <param name="ErrorMessage">失败诊断信息</param>
public sealed record MgRunsListResponse(
    string RuntimeCode,
    string Coverage,
    int HttpStatus,
    DateTimeOffset SampledAtUtc,
    JsonElement? Data,
    string? ErrorMessage);

/// <summary>
/// 单次运行标识查询请求
/// </summary>
/// <param name="RunId">运行唯一标识</param>
/// <param name="RuntimeCode">可选运行时编码</param>
/// <param name="TargetTenantId">可选租户标识</param>
public sealed record MgRunIdRequest(
    [Required, StringLength(128, MinimumLength = 1)] string RunId,
    [StringLength(64)] string? RuntimeCode = null,
    [StringLength(64)] string? TargetTenantId = null);

/// <summary>
/// 运行详情聚合响应
/// </summary>
/// <param name="RuntimeCode">运行时编码</param>
/// <param name="RunId">运行标识</param>
/// <param name="Coverage">数据覆盖度</param>
/// <param name="SampledAtUtc">采样时间（UTC）</param>
/// <param name="Run">运行元数据 JSON</param>
/// <param name="Progress">运行进度 JSON</param>
/// <param name="Tasks">任务列表 JSON</param>
/// <param name="Workers">执行节点列表 JSON</param>
/// <param name="ErrorMessage">失败诊断信息</param>
public sealed record MgRunDetailResponse(
    string RuntimeCode,
    string RunId,
    string Coverage,
    DateTimeOffset SampledAtUtc,
    JsonElement? Run,
    JsonElement? Progress,
    JsonElement? Tasks,
    JsonElement? Workers,
    string? ErrorMessage);

/// <summary>
/// 创建采集运行请求
/// </summary>
/// <param name="RuntimeCode">可选运行时编码</param>
/// <param name="PayloadJson">透传至运行时 <c>POST /v1/runs</c> 的 JSON 请求体</param>
/// <param name="TargetTenantId">可选目标租户</param>
public sealed record CreateMgRunRequest(
    [StringLength(64)] string? RuntimeCode,
    [Required] string PayloadJson,
    [StringLength(64)] string? TargetTenantId = null);

/// <summary>
/// 向运行追加种子任务请求
/// </summary>
/// <param name="RunId">目标运行标识</param>
/// <param name="PayloadJson">任务列表 JSON 载荷</param>
/// <param name="RuntimeCode">可选运行时编码</param>
/// <param name="TargetTenantId">可选目标租户</param>
public sealed record AppendMgRunTasksRequest(
    [Required, StringLength(128, MinimumLength = 1)] string RunId,
    [Required] string PayloadJson,
    [StringLength(64)] string? RuntimeCode = null,
    [StringLength(64)] string? TargetTenantId = null);

/// <summary>
/// 运行控制指令请求（暂停、恢复、取消、重跑）
/// </summary>
/// <param name="RunId">目标运行标识</param>
/// <param name="RuntimeCode">可选运行时编码</param>
/// <param name="Reason">操作原因说明</param>
/// <param name="TargetTenantId">可选目标租户</param>
/// <param name="Mode">暂停模式（Drain 或 HardPause）</param>
/// <param name="ExpectedRevision">期望命令版本号</param>
/// <param name="IdempotencyKey">幂等键</param>
/// <param name="OperationId">控制操作标识</param>
public sealed record MgRunControlRequest(
    [Required, StringLength(128, MinimumLength = 1)] string RunId,
    [StringLength(64)] string? RuntimeCode = null,
    [StringLength(256)] string? Reason = null,
    [StringLength(64)] string? TargetTenantId = null,
    [StringLength(32)] string? Mode = null,
    long? ExpectedRevision = null,
    [StringLength(128)] string? IdempotencyKey = null,
    [StringLength(128)] string? OperationId = null);

/// <summary>
/// 运行写操作通用响应
/// </summary>
/// <param name="RuntimeCode">运行时编码</param>
/// <param name="RunId">关联运行标识</param>
/// <param name="Action">执行动作名</param>
/// <param name="HttpStatus">远端 HTTP 状态码</param>
/// <param name="SampledAtUtc">执行时间（UTC）</param>
/// <param name="Data">远端返回 JSON</param>
/// <param name="State">远端返回的真实运行状态</param>
/// <param name="PauseMode">远端返回的暂停模式</param>
/// <param name="CommandRevision">远端返回的命令版本号</param>
/// <param name="IsBarrierCompleted">远端控制屏障是否已完成</param>
public sealed record MgRunMutationResponse(
    string RuntimeCode,
    string? RunId,
    string Action,
    int HttpStatus,
    DateTimeOffset SampledAtUtc,
    JsonElement? Data,
    string? State = null,
    string? PauseMode = null,
    long? CommandRevision = null,
    bool? IsBarrierCompleted = null);

/// <summary>
/// 运行任务排队等待时长直方图响应
/// </summary>
/// <param name="RuntimeCode">运行时编码</param>
/// <param name="RunId">运行标识</param>
/// <param name="Coverage">数据覆盖度</param>
/// <param name="HttpStatus">远端 HTTP 状态码</param>
/// <param name="SampledAtUtc">采样时间（UTC）</param>
/// <param name="Histogram">直方图数据 JSON</param>
/// <param name="ErrorMessage">失败诊断信息</param>
public sealed record MgRunWaitAgeResponse(
    string RuntimeCode,
    string RunId,
    string Coverage,
    int HttpStatus,
    DateTimeOffset SampledAtUtc,
    JsonElement? Histogram,
    string? ErrorMessage);
