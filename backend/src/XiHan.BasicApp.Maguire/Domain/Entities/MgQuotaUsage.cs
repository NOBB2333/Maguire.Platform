// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using SqlSugar;
using XiHan.BasicApp.Contracts;
using XiHan.BasicApp.Contracts.Entities;

namespace XiHan.BasicApp.Maguire.Domain.Entities;

/// <summary>
/// 授权周期配额用量汇总
/// </summary>
[SugarTable(TableName = "mg_quota_usage", TableDescription = "Maguire 配额周期用量")]
[SugarIndex("ux_mg_quota_usage_grant_period", nameof(GrantId), OrderByType.Asc, nameof(PeriodKind), OrderByType.Asc, nameof(PeriodKey), OrderByType.Asc, true)]
public sealed class MgQuotaUsage : AppEntity, IOwnedByTenant
{
    /// <inheritdoc />
    [SugarColumn(ColumnName = "owner_tenant_id", Length = 64, IsNullable = false, ColumnDescription = "属主租户 ID")]
    public string OwnerTenantId { get; set; } = TenantIds.Platform;

    /// <summary>
    /// 所属授权主键
    /// </summary>
    [SugarColumn(ColumnName = "grant_id", IsNullable = false, ColumnDescription = "授权 ID")]
    public Guid GrantId { get; set; }

    /// <summary>
    /// 周期类型（daily、monthly、rpm）
    /// </summary>
    [SugarColumn(ColumnName = "period_kind", Length = 16, IsNullable = false, ColumnDescription = "周期类型")]
    public string PeriodKind { get; set; } = "daily";

    /// <summary>
    /// 周期键（如 2026-12-27 或 2026-12）
    /// </summary>
    [SugarColumn(ColumnName = "period_key", Length = 32, IsNullable = false, ColumnDescription = "周期键")]
    public string PeriodKey { get; set; } = string.Empty;

    /// <summary>
    /// 已使用配额计数
    /// </summary>
    [SugarColumn(ColumnName = "used_count", IsNullable = false, ColumnDescription = "已用次数")]
    public long UsedCount { get; set; }
}
