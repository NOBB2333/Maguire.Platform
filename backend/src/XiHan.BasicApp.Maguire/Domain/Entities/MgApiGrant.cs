// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using SqlSugar;
using XiHan.BasicApp.Contracts;
using XiHan.BasicApp.Contracts.Entities;
using XiHan.Framework.Persistence.Abstractions;

namespace XiHan.BasicApp.Maguire.Domain.Entities;

/// <summary>
/// 应用对数据服务的授权与配额策略
/// </summary>
[SugarTable(TableName = "mg_api_grant", TableDescription = "Maguire 应用服务授权与配额")]
[EntityIndex(nameof(AppId), nameof(ServiceBindingId), IsUnique = true, Name = "ux_mg_api_grant_app_binding")]
[SugarIndex("ix_mg_api_grant_app_id", nameof(AppId), OrderByType.Asc)]
public sealed class MgApiGrant : AppAuditedEntity, IOwnedByTenant
{
    /// <inheritdoc />
    [SugarColumn(ColumnName = "owner_tenant_id", Length = 64, IsNullable = false, ColumnDescription = "属主租户 ID")]
    public string OwnerTenantId { get; set; } = TenantIds.Platform;

    /// <summary>
    /// 所属应用主键
    /// </summary>
    [SugarColumn(ColumnName = "app_id", IsNullable = false, ColumnDescription = "应用 ID")]
    public Guid AppId { get; set; }

    /// <summary>
    /// 授权的数据服务绑定主键
    /// </summary>
    [SugarColumn(ColumnName = "service_binding_id", IsNullable = false, ColumnDescription = "服务绑定 ID")]
    public Guid ServiceBindingId { get; set; }

    /// <summary>
    /// 每分钟最大请求数限制
    /// </summary>
    [SugarColumn(ColumnName = "rpm_limit", IsNullable = false, ColumnDescription = "每分钟请求上限")]
    public int RpmLimit { get; set; } = 60;

    /// <summary>
    /// 每日调用配额上限
    /// </summary>
    [SugarColumn(ColumnName = "daily_quota", IsNullable = false, ColumnDescription = "日配额上限")]
    public long DailyQuota { get; set; } = 10_000;

    /// <summary>
    /// 每月调用配额上限
    /// </summary>
    [SugarColumn(ColumnName = "monthly_quota", IsNullable = false, ColumnDescription = "月配额上限")]
    public long MonthlyQuota { get; set; } = 200_000;

    /// <summary>
    /// 配额结算时区标识
    /// </summary>
    [SugarColumn(ColumnName = "quota_time_zone", Length = 64, IsNullable = false, ColumnDescription = "配额时区")]
    public string QuotaTimeZone { get; set; } = "UTC";

    /// <summary>
    /// 失败调用是否计入配额扣减
    /// </summary>
    [SugarColumn(ColumnName = "bill_on_failure", IsNullable = false, ColumnDescription = "失败是否计费")]
    public bool BillOnFailure { get; set; }

    /// <summary>
    /// 允许访问的目标租户白名单 JSON 数组
    /// </summary>
    [SugarColumn(ColumnName = "allowed_tenants_json", IsNullable = false, ColumnDescription = "允许租户 JSON")]
    [LongText]
    public string AllowedTenantsJson { get; set; } = "[]";

    /// <summary>
    /// 授权是否启用
    /// </summary>
    [SugarColumn(ColumnName = "is_enabled", IsNullable = false, ColumnDescription = "是否启用")]
    public bool IsEnabled { get; set; } = true;
}
