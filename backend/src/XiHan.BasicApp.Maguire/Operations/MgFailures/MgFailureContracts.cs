// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.ComponentModel.DataAnnotations;
using System.Text.Json;

namespace XiHan.BasicApp.Maguire.Operations.MgFailures;

/// <summary>
/// 失败任务列表查询请求
/// </summary>
/// <param name="RuntimeCode">可选运行时编码</param>
/// <param name="RunId">可选运行标识过滤</param>
/// <param name="ErrorCategory">保留字段（运行时不支持按错误分类服务端筛选）</param>
/// <param name="Cursor">游标分页令牌</param>
/// <param name="Limit">单页条数（1–200）</param>
/// <param name="TargetTenantId">可选目标租户</param>
/// <param name="Mode">查询模式（current 或 history）</param>
/// <param name="SpiderId">可选爬虫标识过滤</param>
/// <param name="BusinessKey">可选业务键过滤</param>
/// <param name="EventKind">可选事件类型过滤</param>
public sealed record MgFailuresListRequest(
    [StringLength(64)] string? RuntimeCode = null,
    [StringLength(128)] string? RunId = null,
    [StringLength(64)] string? ErrorCategory = null,
    [StringLength(256)] string? Cursor = null,
    [Range(1, 200)] int Limit = 50,
    [StringLength(64)] string? TargetTenantId = null,
    [StringLength(16)] string? Mode = null,
    [StringLength(128)] string? SpiderId = null,
    [StringLength(256)] string? BusinessKey = null,
    [StringLength(64)] string? EventKind = null);

/// <summary>
/// 失败任务列表响应
/// </summary>
/// <param name="RuntimeCode">运行时编码</param>
/// <param name="Coverage">数据覆盖度</param>
/// <param name="HttpStatus">远端状态码</param>
/// <param name="SampledAtUtc">采样时间（UTC）</param>
/// <param name="Data">失败任务目录 JSON</param>
/// <param name="ErrorMessage">失败诊断信息</param>
public sealed record MgFailuresListResponse(
    string RuntimeCode,
    string Coverage,
    int HttpStatus,
    DateTimeOffset SampledAtUtc,
    JsonElement? Data,
    string? ErrorMessage);

/// <summary>
/// 任务尝试历史查询请求
/// </summary>
/// <param name="TaskId">任务唯一标识</param>
/// <param name="RuntimeCode">可选运行时编码</param>
/// <param name="TargetTenantId">可选目标租户</param>
public sealed record MgTaskAttemptsRequest(
    [Required, StringLength(128, MinimumLength = 1)] string TaskId,
    [StringLength(64)] string? RuntimeCode = null,
    [StringLength(64)] string? TargetTenantId = null);

/// <summary>
/// 任务尝试历史响应
/// </summary>
/// <param name="RuntimeCode">运行时编码</param>
/// <param name="TaskId">任务标识</param>
/// <param name="Coverage">数据覆盖度</param>
/// <param name="HttpStatus">远端状态码</param>
/// <param name="SampledAtUtc">采样时间（UTC）</param>
/// <param name="Data">尝试历史列表 JSON</param>
/// <param name="ErrorMessage">失败诊断信息</param>
public sealed record MgTaskAttemptsResponse(
    string RuntimeCode,
    string TaskId,
    string Coverage,
    int HttpStatus,
    DateTimeOffset SampledAtUtc,
    JsonElement? Data,
    string? ErrorMessage);

/// <summary>
/// 失败任务重放预览请求
/// </summary>
/// <param name="RuntimeCode">可选运行时编码</param>
/// <param name="RunId">可选运行标识过滤</param>
/// <param name="ErrorCategory">保留字段（运行时不支持按错误分类服务端筛选）</param>
/// <param name="MaxTasks">预览上限（1–200）</param>
/// <param name="TargetTenantId">可选目标租户</param>
/// <param name="Mode">查询模式（current 或 history）</param>
/// <param name="SpiderId">可选爬虫标识过滤</param>
/// <param name="BusinessKey">可选业务键过滤</param>
/// <param name="EventKind">可选事件类型过滤</param>
public sealed record PreviewMgReplayRequest(
    [StringLength(64)] string? RuntimeCode = null,
    [StringLength(128)] string? RunId = null,
    [StringLength(64)] string? ErrorCategory = null,
    [Range(1, 200)] int MaxTasks = 50,
    [StringLength(64)] string? TargetTenantId = null,
    [StringLength(16)] string? Mode = null,
    [StringLength(128)] string? SpiderId = null,
    [StringLength(256)] string? BusinessKey = null,
    [StringLength(64)] string? EventKind = null);

/// <summary>
/// 失败任务重放预览响应
/// </summary>
/// <param name="RuntimeCode">运行时编码</param>
/// <param name="Coverage">数据覆盖度</param>
/// <param name="SampledAtUtc">采样时间（UTC）</param>
/// <param name="EstimatedCount">预计重放任务数</param>
/// <param name="SampleTaskIds">样本任务标识列表</param>
/// <param name="RawSummary">远端原始筛选结果 JSON</param>
/// <param name="ErrorMessage">失败诊断信息</param>
public sealed record PreviewMgReplayResponse(
    string RuntimeCode,
    string Coverage,
    DateTimeOffset SampledAtUtc,
    int EstimatedCount,
    IReadOnlyList<string> SampleTaskIds,
    JsonElement? RawSummary,
    string? ErrorMessage);

/// <summary>
/// 执行批量失败任务重放请求
/// </summary>
/// <param name="TaskIds">待重放的任务标识集合（1–100）</param>
/// <param name="RuntimeCode">可选运行时编码</param>
/// <param name="Reason">重放原因</param>
/// <param name="TargetTenantId">可选目标租户</param>
public sealed record ExecuteMgReplayRequest(
    [Required, MinLength(1), MaxLength(100)] IReadOnlyList<string> TaskIds,
    [StringLength(64)] string? RuntimeCode = null,
    [StringLength(256)] string? Reason = null,
    [StringLength(64)] string? TargetTenantId = null);

/// <summary>
/// 单个任务重放结果项
/// </summary>
/// <param name="TaskId">任务标识</param>
/// <param name="Succeeded">是否重放成功</param>
/// <param name="HttpStatus">远端状态码</param>
/// <param name="ErrorMessage">失败原因</param>
public sealed record MgReplayTaskOutcome(
    string TaskId,
    bool Succeeded,
    int HttpStatus,
    string? ErrorMessage);

/// <summary>
/// 执行失败任务重放响应
/// </summary>
/// <param name="RuntimeCode">运行时编码</param>
/// <param name="SucceededCount">成功重放数</param>
/// <param name="FailedCount">失败数</param>
/// <param name="ExecutedAtUtc">执行时间（UTC）</param>
/// <param name="Items">逐项重放明细</param>
public sealed record ExecuteMgReplayResponse(
    string RuntimeCode,
    int SucceededCount,
    int FailedCount,
    DateTimeOffset ExecutedAtUtc,
    IReadOnlyList<MgReplayTaskOutcome> Items);
