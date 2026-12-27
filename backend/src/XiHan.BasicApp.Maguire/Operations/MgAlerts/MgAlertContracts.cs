// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.ComponentModel.DataAnnotations;
using XiHan.BasicApp.Maguire.Domain.Entities;

namespace XiHan.BasicApp.Maguire.Operations.MgAlerts;

/// <summary>
/// 告警规则响应
/// </summary>
/// <param name="Id">规则主键</param>
/// <param name="RuntimeCode">适用运行时编码</param>
/// <param name="Name">规则名称</param>
/// <param name="RuleKind">规则类型</param>
/// <param name="Severity">告警级别</param>
/// <param name="WindowMinutes">统计窗口分钟数</param>
/// <param name="Threshold">告警阈值</param>
/// <param name="NotificationChannel">通知渠道</param>
/// <param name="IsEnabled">是否启用</param>
/// <param name="ConcurrencyStamp">并发戳</param>
/// <param name="CreatedAt">创建时间</param>
/// <param name="ModifiedAt">修改时间</param>
public sealed record MgAlertRuleResponse(
    Guid Id,
    string RuntimeCode,
    string Name,
    string RuleKind,
    string Severity,
    int WindowMinutes,
    double Threshold,
    string? NotificationChannel,
    bool IsEnabled,
    string ConcurrencyStamp,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ModifiedAt)
{
    /// <summary>
    /// 从实体投影告警规则响应
    /// </summary>
    /// <param name="entity">告警规则实体</param>
    /// <returns>告警规则响应</returns>
    public static MgAlertRuleResponse From(MgAlertRule entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        return new MgAlertRuleResponse(
            entity.Id,
            entity.RuntimeCode,
            entity.Name,
            entity.RuleKind,
            entity.Severity,
            entity.WindowMinutes,
            entity.Threshold,
            entity.NotificationChannel,
            entity.IsEnabled,
            entity.ConcurrencyStamp,
            entity.CreatedAt,
            entity.ModifiedAt);
    }
}

/// <summary>
/// 新建告警规则请求
/// </summary>
/// <param name="RuntimeCode">运行时编码（* 表示全部）</param>
/// <param name="Name">规则名称</param>
/// <param name="RuleKind">规则类型</param>
/// <param name="Severity">告警级别（info、warning、critical）</param>
/// <param name="WindowMinutes">统计窗口分钟数（1–1440）</param>
/// <param name="Threshold">触发阈值</param>
/// <param name="NotificationChannel">通知渠道</param>
/// <param name="IsEnabled">是否启用</param>
public sealed record CreateMgAlertRuleRequest(
    [Required, StringLength(64, MinimumLength = 1)] string RuntimeCode,
    [Required, StringLength(128, MinimumLength = 1)] string Name,
    [Required, StringLength(64, MinimumLength = 1)] string RuleKind,
    [StringLength(32)] string Severity = "warning",
    [Range(1, 1440)] int WindowMinutes = 5,
    double Threshold = 0.1,
    [StringLength(128)] string? NotificationChannel = null,
    bool IsEnabled = true);

/// <summary>
/// 更新告警规则请求
/// </summary>
/// <param name="Id">规则主键</param>
/// <param name="Name">规则名称</param>
/// <param name="RuleKind">规则类型</param>
/// <param name="Severity">告警级别</param>
/// <param name="WindowMinutes">统计窗口分钟数（1–1440）</param>
/// <param name="Threshold">触发阈值</param>
/// <param name="NotificationChannel">通知渠道</param>
/// <param name="IsEnabled">是否启用</param>
public sealed record UpdateMgAlertRuleRequest(
    Guid Id,
    [Required, StringLength(128, MinimumLength = 1)] string Name,
    [Required, StringLength(64, MinimumLength = 1)] string RuleKind,
    [StringLength(32)] string Severity = "warning",
    [Range(1, 1440)] int WindowMinutes = 5,
    double Threshold = 0.1,
    [StringLength(128)] string? NotificationChannel = null,
    bool IsEnabled = true);

/// <summary>
/// 告警规则主键请求
/// </summary>
/// <param name="Id">规则主键</param>
public sealed record MgAlertRuleIdRequest(Guid Id);

/// <summary>
/// 告警规则删除响应
/// </summary>
/// <param name="Id">已删除规则主键</param>
/// <param name="Deleted">是否成功删除</param>
public sealed record MgAlertRuleDeleteResponse(Guid Id, bool Deleted);

/// <summary>
/// 告警事件响应
/// </summary>
/// <param name="Id">事件主键</param>
/// <param name="RuntimeCode">运行时编码</param>
/// <param name="RuleId">规则主键</param>
/// <param name="TargetKey">归并键</param>
/// <param name="Status">事件状态（open、acked、resolved）</param>
/// <param name="Severity">告警级别</param>
/// <param name="OccurrenceCount">累计触发次数</param>
/// <param name="AckedBy">确认人</param>
/// <param name="Note">处置备注</param>
/// <param name="PayloadJson">上下文载荷 JSON</param>
/// <param name="FirstOccurredAtUtc">首次触发时间</param>
/// <param name="LastOccurredAtUtc">最近触发时间</param>
/// <param name="ResolvedAtUtc">恢复时间</param>
public sealed record MgAlertIncidentResponse(
    Guid Id,
    string RuntimeCode,
    Guid RuleId,
    string TargetKey,
    string Status,
    string Severity,
    int OccurrenceCount,
    string? AckedBy,
    string? Note,
    string PayloadJson,
    DateTimeOffset FirstOccurredAtUtc,
    DateTimeOffset LastOccurredAtUtc,
    DateTimeOffset? ResolvedAtUtc)
{
    /// <summary>
    /// 从实体投影告警事件响应
    /// </summary>
    /// <param name="entity">告警事件实体</param>
    /// <returns>告警事件响应</returns>
    public static MgAlertIncidentResponse From(MgAlertIncident entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        return new MgAlertIncidentResponse(
            entity.Id,
            entity.RuntimeCode,
            entity.RuleId,
            entity.TargetKey,
            entity.Status,
            entity.Severity,
            entity.OccurrenceCount,
            entity.AckedBy,
            entity.Note,
            entity.PayloadJson,
            entity.FirstOccurredAtUtc,
            entity.LastOccurredAtUtc,
            entity.ResolvedAtUtc);
    }
}

/// <summary>
/// 告警事件确认或解决请求
/// </summary>
/// <param name="IncidentId">事件主键</param>
/// <param name="Note">处置备注说明</param>
public sealed record MgAlertIncidentActionRequest(
    Guid IncidentId,
    [StringLength(512)] string? Note = null);
