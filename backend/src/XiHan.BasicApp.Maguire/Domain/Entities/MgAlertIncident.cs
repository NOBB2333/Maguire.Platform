// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using SqlSugar;
using XiHan.BasicApp.Contracts;
using XiHan.BasicApp.Contracts.Entities;
using XiHan.Framework.Persistence.Abstractions;

namespace XiHan.BasicApp.Maguire.Domain.Entities;

/// <summary>
/// 告警触发事件记录
/// </summary>
[SugarTable(TableName = "mg_alert_incident", TableDescription = "Maguire 告警事件")]
[SugarIndex("ix_mg_alert_incident_rt_status", nameof(RuntimeCode), OrderByType.Asc, nameof(Status), OrderByType.Asc)]
[SugarIndex("ix_mg_alert_incident_rule_target", nameof(RuleId), OrderByType.Asc, nameof(TargetKey), OrderByType.Asc)]
public sealed class MgAlertIncident : AppAuditedEntity, IOwnedByTenant
{
    /// <inheritdoc />
    [SugarColumn(ColumnName = "owner_tenant_id", Length = 64, IsNullable = false, ColumnDescription = "属主租户 ID")]
    public string OwnerTenantId { get; set; } = TenantIds.Platform;

    /// <summary>
    /// 所属运行时编码
    /// </summary>
    [SugarColumn(ColumnName = "runtime_code", Length = 64, IsNullable = false, ColumnDescription = "运行时编码")]
    public string RuntimeCode { get; set; } = string.Empty;

    /// <summary>
    /// 触发规则主键
    /// </summary>
    [SugarColumn(ColumnName = "rule_id", IsNullable = false, ColumnDescription = "规则 ID")]
    public Guid RuleId { get; set; }

    /// <summary>
    /// 告警对象归并键
    /// </summary>
    [SugarColumn(ColumnName = "target_key", Length = 128, IsNullable = false, ColumnDescription = "对象归并键")]
    public string TargetKey { get; set; } = string.Empty;

    /// <summary>
    /// 事件状态（open、acked、resolved）
    /// </summary>
    [SugarColumn(ColumnName = "status", Length = 32, IsNullable = false, ColumnDescription = "事件状态")]
    public string Status { get; set; } = "open";

    /// <summary>
    /// 告警级别（info、warning、critical）
    /// </summary>
    [SugarColumn(ColumnName = "severity", Length = 32, IsNullable = false, ColumnDescription = "告警级别")]
    public string Severity { get; set; } = "warning";

    /// <summary>
    /// 累计触发次数
    /// </summary>
    [SugarColumn(ColumnName = "occurrence_count", IsNullable = false, ColumnDescription = "触发次数")]
    public int OccurrenceCount { get; set; } = 1;

    /// <summary>
    /// 确认人标识
    /// </summary>
    [SugarColumn(ColumnName = "acked_by", Length = 128, IsNullable = true, ColumnDescription = "确认人")]
    public string? AckedBy { get; set; }

    /// <summary>
    /// 处置备注
    /// </summary>
    [SugarColumn(ColumnName = "note", Length = 512, IsNullable = true, ColumnDescription = "处置备注")]
    public string? Note { get; set; }

    /// <summary>
    /// 事件上下文载荷 JSON
    /// </summary>
    [SugarColumn(ColumnName = "payload_json", IsNullable = false, ColumnDescription = "上下文载荷 JSON")]
    [LongText]
    public string PayloadJson { get; set; } = "{}";

    /// <summary>
    /// 首次触发时间（UTC）
    /// </summary>
    [SugarColumn(ColumnName = "first_occurred_at_utc", IsNullable = false, ColumnDescription = "首次触发时间")]
    public DateTimeOffset FirstOccurredAtUtc { get; set; }

    /// <summary>
    /// 最近触发时间（UTC）
    /// </summary>
    [SugarColumn(ColumnName = "last_occurred_at_utc", IsNullable = false, ColumnDescription = "最近触发时间")]
    public DateTimeOffset LastOccurredAtUtc { get; set; }

    /// <summary>
    /// 恢复或关闭时间（UTC）
    /// </summary>
    [SugarColumn(ColumnName = "resolved_at_utc", IsNullable = true, ColumnDescription = "恢复时间")]
    public DateTimeOffset? ResolvedAtUtc { get; set; }
}
