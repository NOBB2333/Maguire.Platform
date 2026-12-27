// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.ComponentModel.DataAnnotations;
using System.Text.Json;

namespace XiHan.BasicApp.Maguire.Operations.MgResources;

/// <summary>
/// 运行时资源快照查询请求
/// </summary>
/// <param name="RuntimeCode">可选运行时编码</param>
/// <param name="RunId">可选运行标识过滤</param>
/// <param name="TargetTenantId">可选目标租户</param>
public sealed record MgResourcesSnapshotRequest(
    [StringLength(64)] string? RuntimeCode = null,
    [StringLength(128)] string? RunId = null,
    [StringLength(64)] string? TargetTenantId = null);

/// <summary>
/// 运行时资源快照响应
/// </summary>
/// <param name="RuntimeCode">运行时编码</param>
/// <param name="Coverage">数据覆盖度</param>
/// <param name="HttpStatus">远端状态码</param>
/// <param name="SampledAtUtc">采样时间（UTC）</param>
/// <param name="Snapshot">资源与浏览器池快照 JSON</param>
/// <param name="ErrorMessage">失败诊断信息</param>
public sealed record MgResourcesSnapshotResponse(
    string RuntimeCode,
    string Coverage,
    int HttpStatus,
    DateTimeOffset SampledAtUtc,
    JsonElement? Snapshot,
    string? ErrorMessage);

/// <summary>
/// 单个资源作用域的阻塞诊断条目
/// </summary>
/// <param name="Scope">作用域类型</param>
/// <param name="ScopeId">作用域标识</param>
/// <param name="EnforcementState">限流执行状态</param>
/// <param name="PrimaryWaitCondition">主等待原因</param>
/// <param name="CurrentWaiting">当前排队等待数</param>
/// <param name="TotalWaitCount">累计等待次数</param>
/// <param name="CumulativeWaitMs">累计等待毫秒数</param>
/// <param name="MaxConcurrency">最大并发上限</param>
/// <param name="InUseConcurrency">使用中并发数</param>
/// <param name="FrozenConcurrency">冻结中并发数</param>
/// <param name="AvailableConcurrency">可用并发数</param>
public sealed record MgResourceBlockingEntry(
    string Scope,
    string ScopeId,
    string EnforcementState,
    string PrimaryWaitCondition,
    long CurrentWaiting,
    long TotalWaitCount,
    double CumulativeWaitMs,
    int? MaxConcurrency,
    int? InUseConcurrency,
    int? FrozenConcurrency,
    int? AvailableConcurrency);

/// <summary>
/// 资源阻塞诊断响应
/// </summary>
/// <param name="RuntimeCode">运行时编码</param>
/// <param name="Coverage">数据覆盖度</param>
/// <param name="SampledAtUtc">采样时间（UTC）</param>
/// <param name="WaiterCount">排队等待者数</param>
/// <param name="BrowserActiveSessions">活跃浏览器会话数</param>
/// <param name="QueueWaitMs">最大队列等待时长（毫秒）</param>
/// <param name="RawSnapshot">原始快照 JSON</param>
/// <param name="ErrorMessage">失败诊断信息</param>
/// <param name="Entries">从 scopes 与 waiters 提取的结构化阻塞条目</param>
public sealed record MgResourcesBlockingResponse(
    string RuntimeCode,
    string Coverage,
    DateTimeOffset SampledAtUtc,
    long? WaiterCount,
    long? BrowserActiveSessions,
    double? QueueWaitMs,
    JsonElement? RawSnapshot,
    string? ErrorMessage,
    IReadOnlyList<MgResourceBlockingEntry>? Entries = null);

/// <summary>
/// 调整运行时资源策略请求
/// </summary>
/// <param name="Scope">策略作用域（如 global、tenant、spider、domain）</param>
/// <param name="ScopeId">策略作用域标识</param>
/// <param name="PolicyPatchJson">资源策略补丁 JSON</param>
/// <param name="RuntimeCode">可选运行时编码</param>
/// <param name="TargetTenantId">可选目标租户</param>
public sealed record PatchMgResourcePolicyRequest(
    [Required, StringLength(64, MinimumLength = 1)] string Scope,
    [Required, StringLength(128, MinimumLength = 1)] string ScopeId,
    [Required] string PolicyPatchJson,
    [StringLength(64)] string? RuntimeCode = null,
    [StringLength(64)] string? TargetTenantId = null);

/// <summary>
/// 资源策略变更响应
/// </summary>
/// <param name="RuntimeCode">运行时编码</param>
/// <param name="Scope">策略作用域</param>
/// <param name="ScopeId">作用域标识</param>
/// <param name="HttpStatus">远端状态码</param>
/// <param name="SampledAtUtc">执行时间（UTC）</param>
/// <param name="Data">远端返回 JSON</param>
public sealed record PatchMgResourcePolicyResponse(
    string RuntimeCode,
    string Scope,
    string ScopeId,
    int HttpStatus,
    DateTimeOffset SampledAtUtc,
    JsonElement? Data);
