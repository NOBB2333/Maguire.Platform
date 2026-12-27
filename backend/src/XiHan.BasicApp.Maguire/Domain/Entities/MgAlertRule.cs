// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using SqlSugar;
using XiHan.BasicApp.Contracts;
using XiHan.BasicApp.Contracts.Entities;
using XiHan.Framework.Persistence.Abstractions;

namespace XiHan.BasicApp.Maguire.Domain.Entities;

/// <summary>
/// 采集与服务告警规则
/// </summary>
[SugarTable(TableName = "mg_alert_rule", TableDescription = "Maguire 告警规则")]
[EntityIndex(nameof(RuntimeCode), nameof(Name), IsUnique = true, Name = "ux_mg_alert_rule_rt_name")]
[SugarIndex("ix_mg_alert_rule_runtime_code", nameof(RuntimeCode), OrderByType.Asc)]
public sealed class MgAlertRule : AppAuditedEntity, IOwnedByTenant
{
    /// <inheritdoc />
    [SugarColumn(ColumnName = "owner_tenant_id", Length = 64, IsNullable = false, ColumnDescription = "属主租户 ID")]
    public string OwnerTenantId { get; set; } = TenantIds.Platform;

    /// <summary>
    /// 适用运行时编码（支持 * 表示全局）
    /// </summary>
    [SugarColumn(ColumnName = "runtime_code", Length = 64, IsNullable = false, ColumnDescription = "运行时编码")]
    public string RuntimeCode { get; set; } = "*";

    /// <summary>
    /// 规则名称
    /// </summary>
    [SugarColumn(ColumnName = "name", Length = 128, IsNullable = false, ColumnDescription = "规则名称")]
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// 告警规则类型
    /// </summary>
    /// <remarks>
    /// 取值如 failure_rate、queue_wait、worker_offline、quota_exhaustion、runtime_unreachable
    /// </remarks>
    [SugarColumn(ColumnName = "rule_kind", Length = 64, IsNullable = false, ColumnDescription = "规则类型")]
    public string RuleKind { get; set; } = "failure_rate";

    /// <summary>
    /// 告警级别（info、warning、critical）
    /// </summary>
    [SugarColumn(ColumnName = "severity", Length = 32, IsNullable = false, ColumnDescription = "告警级别")]
    public string Severity { get; set; } = "warning";

    /// <summary>
    /// 统计窗口分钟数
    /// </summary>
    [SugarColumn(ColumnName = "window_minutes", IsNullable = false, ColumnDescription = "窗口分钟数")]
    public int WindowMinutes { get; set; } = 5;

    /// <summary>
    /// 触发告警的阈值
    /// </summary>
    [SugarColumn(ColumnName = "threshold", IsNullable = false, ColumnDescription = "告警阈值")]
    public double Threshold { get; set; }

    /// <summary>
    /// 通知渠道标识
    /// </summary>
    [SugarColumn(ColumnName = "notification_channel", Length = 128, IsNullable = true, ColumnDescription = "通知渠道")]
    public string? NotificationChannel { get; set; }

    /// <summary>
    /// 规则是否启用
    /// </summary>
    [SugarColumn(ColumnName = "is_enabled", IsNullable = false, ColumnDescription = "是否启用")]
    public bool IsEnabled { get; set; } = true;
}
