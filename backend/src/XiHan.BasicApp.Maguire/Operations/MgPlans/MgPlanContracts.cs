// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.ComponentModel.DataAnnotations;
using System.Text.Json;

namespace XiHan.BasicApp.Maguire.Operations.MgPlans;

/// <summary>
/// 调度计划列表查询请求
/// </summary>
/// <param name="RuntimeCode">可选运行时编码</param>
/// <param name="Enabled">可选启停状态过滤</param>
/// <param name="Cursor">游标分页令牌</param>
/// <param name="Limit">单页条数（1–200）</param>
/// <param name="TargetTenantId">可选目标租户</param>
/// <param name="SpiderId">可选爬虫标识过滤</param>
public sealed record MgPlansListRequest(
    [StringLength(64)] string? RuntimeCode = null,
    bool? Enabled = null,
    [StringLength(256)] string? Cursor = null,
    [Range(1, 200)] int Limit = 50,
    [StringLength(64)] string? TargetTenantId = null,
    [StringLength(128)] string? SpiderId = null);

/// <summary>
/// 调度计划列表响应
/// </summary>
/// <param name="RuntimeCode">运行时编码</param>
/// <param name="Coverage">数据覆盖度</param>
/// <param name="HttpStatus">远端 HTTP 状态码</param>
/// <param name="SampledAtUtc">采样时间（UTC）</param>
/// <param name="Data">远端计划目录 JSON</param>
/// <param name="ErrorMessage">失败诊断信息</param>
public sealed record MgPlansListResponse(
    string RuntimeCode,
    string Coverage,
    int HttpStatus,
    DateTimeOffset SampledAtUtc,
    JsonElement? Data,
    string? ErrorMessage);

/// <summary>
/// 创建调度计划请求
/// </summary>
/// <param name="RuntimeCode">可选运行时编码</param>
/// <param name="PayloadJson">计划定义 JSON</param>
/// <param name="TargetTenantId">可选目标租户</param>
public sealed record CreateMgPlanRequest(
    [StringLength(64)] string? RuntimeCode,
    [Required] string PayloadJson,
    [StringLength(64)] string? TargetTenantId = null);

/// <summary>
/// 更新调度计划请求
/// </summary>
/// <param name="PlanId">计划唯一标识</param>
/// <param name="PayloadJson">增量补丁 JSON</param>
/// <param name="RuntimeCode">可选运行时编码</param>
/// <param name="TargetTenantId">可选目标租户</param>
public sealed record UpdateMgPlanRequest(
    [Required, StringLength(128, MinimumLength = 1)] string PlanId,
    [Required] string PayloadJson,
    [StringLength(64)] string? RuntimeCode = null,
    [StringLength(64)] string? TargetTenantId = null);

/// <summary>
/// 调度计划标识请求
/// </summary>
/// <param name="PlanId">计划唯一标识</param>
/// <param name="RuntimeCode">可选运行时编码</param>
/// <param name="TargetTenantId">可选目标租户</param>
public sealed record MgPlanIdRequest(
    [Required, StringLength(128, MinimumLength = 1)] string PlanId,
    [StringLength(64)] string? RuntimeCode = null,
    [StringLength(64)] string? TargetTenantId = null);

/// <summary>
/// 调度计划执行历史查询请求
/// </summary>
/// <param name="PlanId">计划唯一标识</param>
/// <param name="RuntimeCode">可选运行时编码</param>
/// <param name="Cursor">游标分页令牌</param>
/// <param name="Limit">单页条数（1–200）</param>
/// <param name="TargetTenantId">可选目标租户</param>
public sealed record MgPlanExecutionsRequest(
    [Required, StringLength(128, MinimumLength = 1)] string PlanId,
    [StringLength(64)] string? RuntimeCode = null,
    [StringLength(256)] string? Cursor = null,
    [Range(1, 200)] int Limit = 50,
    [StringLength(64)] string? TargetTenantId = null);

/// <summary>
/// 调度计划变更响应
/// </summary>
/// <param name="RuntimeCode">运行时编码</param>
/// <param name="PlanId">计划标识</param>
/// <param name="Action">执行动作</param>
/// <param name="HttpStatus">远端状态码</param>
/// <param name="SampledAtUtc">执行时间（UTC）</param>
/// <param name="Data">远端返回 JSON</param>
public sealed record MgPlanMutationResponse(
    string RuntimeCode,
    string? PlanId,
    string Action,
    int HttpStatus,
    DateTimeOffset SampledAtUtc,
    JsonElement? Data);

/// <summary>
/// 调度计划执行历史响应
/// </summary>
/// <param name="RuntimeCode">运行时编码</param>
/// <param name="PlanId">计划标识</param>
/// <param name="Coverage">数据覆盖度</param>
/// <param name="HttpStatus">远端状态码</param>
/// <param name="SampledAtUtc">采样时间（UTC）</param>
/// <param name="Data">执行记录列表 JSON</param>
/// <param name="ErrorMessage">失败诊断信息</param>
public sealed record MgPlanExecutionsResponse(
    string RuntimeCode,
    string PlanId,
    string Coverage,
    int HttpStatus,
    DateTimeOffset SampledAtUtc,
    JsonElement? Data,
    string? ErrorMessage);
