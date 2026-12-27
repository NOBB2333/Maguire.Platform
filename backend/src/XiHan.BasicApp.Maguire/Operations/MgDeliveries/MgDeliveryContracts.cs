// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.ComponentModel.DataAnnotations;
using System.Text.Json;

namespace XiHan.BasicApp.Maguire.Operations.MgDeliveries;

/// <summary>
/// 交付订阅列表查询请求
/// </summary>
/// <param name="RuntimeCode">可选运行时编码</param>
/// <param name="TargetTenantId">可选目标租户</param>
public sealed record MgSubscriptionsListRequest(
    [StringLength(64)] string? RuntimeCode = null,
    [StringLength(64)] string? TargetTenantId = null);

/// <summary>
/// 交付订阅列表响应
/// </summary>
/// <param name="RuntimeCode">运行时编码</param>
/// <param name="Coverage">数据覆盖度</param>
/// <param name="HttpStatus">远端状态码</param>
/// <param name="SampledAtUtc">采样时间（UTC）</param>
/// <param name="Data">订阅列表 JSON</param>
/// <param name="ErrorMessage">失败诊断信息</param>
public sealed record MgSubscriptionsListResponse(
    string RuntimeCode,
    string Coverage,
    int HttpStatus,
    DateTimeOffset SampledAtUtc,
    JsonElement? Data,
    string? ErrorMessage);

/// <summary>
/// 创建交付订阅请求
/// </summary>
/// <param name="PayloadJson">订阅配置 JSON</param>
/// <param name="RuntimeCode">可选运行时编码</param>
/// <param name="TargetTenantId">可选目标租户</param>
public sealed record CreateMgSubscriptionRequest(
    [Required] string PayloadJson,
    [StringLength(64)] string? RuntimeCode = null,
    [StringLength(64)] string? TargetTenantId = null);

/// <summary>
/// 删除交付订阅请求
/// </summary>
/// <param name="SubscriptionId">订阅唯一标识</param>
/// <param name="RuntimeCode">可选运行时编码</param>
/// <param name="TargetTenantId">可选目标租户</param>
public sealed record DeleteMgSubscriptionRequest(
    [Required, StringLength(128, MinimumLength = 1)] string SubscriptionId,
    [StringLength(64)] string? RuntimeCode = null,
    [StringLength(64)] string? TargetTenantId = null);

/// <summary>
/// 发件箱投递记录查询请求
/// </summary>
/// <param name="RuntimeCode">可选运行时编码</param>
/// <param name="SubscriptionId">可选订阅标识筛选</param>
/// <param name="State">可选状态过滤</param>
/// <param name="Limit">单页条数（1–200）</param>
/// <param name="TargetTenantId">可选目标租户</param>
public sealed record MgOutboxListRequest(
    [StringLength(64)] string? RuntimeCode = null,
    [StringLength(128)] string? SubscriptionId = null,
    [StringLength(32)] string? State = null,
    [Range(1, 200)] int Limit = 50,
    [StringLength(64)] string? TargetTenantId = null);

/// <summary>
/// 发件箱投递记录响应
/// </summary>
/// <param name="RuntimeCode">运行时编码</param>
/// <param name="Coverage">数据覆盖度</param>
/// <param name="HttpStatus">远端状态码</param>
/// <param name="SampledAtUtc">采样时间（UTC）</param>
/// <param name="Data">发件箱投递记录 JSON</param>
/// <param name="ErrorMessage">失败诊断信息</param>
public sealed record MgOutboxListResponse(
    string RuntimeCode,
    string Coverage,
    int HttpStatus,
    DateTimeOffset SampledAtUtc,
    JsonElement? Data,
    string? ErrorMessage);

/// <summary>
/// 重放发件箱投递请求
/// </summary>
/// <param name="PayloadJson">重放事件载荷 JSON（可包含 eventId）</param>
/// <param name="RuntimeCode">可选运行时编码</param>
/// <param name="TargetTenantId">可选目标租户</param>
/// <param name="EventId">待重放的发件箱事件标识</param>
public sealed record ReplayMgOutboxRequest(
    string PayloadJson = "{}",
    [StringLength(64)] string? RuntimeCode = null,
    [StringLength(64)] string? TargetTenantId = null,
    [StringLength(128)] string? EventId = null);

/// <summary>
/// 交付变更操作通用响应
/// </summary>
/// <param name="RuntimeCode">运行时编码</param>
/// <param name="Action">执行动作</param>
/// <param name="HttpStatus">远端状态码</param>
/// <param name="SampledAtUtc">执行时间（UTC）</param>
/// <param name="Data">远端返回 JSON</param>
public sealed record MgDeliveryMutationResponse(
    string RuntimeCode,
    string Action,
    int HttpStatus,
    DateTimeOffset SampledAtUtc,
    JsonElement? Data);
