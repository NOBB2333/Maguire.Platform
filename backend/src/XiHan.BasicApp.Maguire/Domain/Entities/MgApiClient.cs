// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using SqlSugar;
using XiHan.BasicApp.Contracts;
using XiHan.BasicApp.Contracts.Entities;
using XiHan.Framework.Persistence.Abstractions;

namespace XiHan.BasicApp.Maguire.Domain.Entities;

/// <summary>
/// OpenAPI 外部客户实体
/// </summary>
[SugarTable(TableName = "mg_api_client", TableDescription = "Maguire 开放服务客户")]
[EntityIndex(nameof(ClientCode), IsUnique = true, Name = "ux_mg_api_client_client_code")]
public sealed class MgApiClient : AppAuditedEntity, IOwnedByTenant
{
    /// <inheritdoc />
    [SugarColumn(ColumnName = "owner_tenant_id", Length = 64, IsNullable = false, ColumnDescription = "属主租户 ID")]
    public string OwnerTenantId { get; set; } = TenantIds.Platform;

    /// <summary>
    /// 客户唯一编码
    /// </summary>
    [SugarColumn(ColumnName = "client_code", Length = 64, IsNullable = false, ColumnDescription = "客户编码")]
    public string ClientCode { get; set; } = string.Empty;

    /// <summary>
    /// 客户名称
    /// </summary>
    [SugarColumn(ColumnName = "name", Length = 128, IsNullable = false, ColumnDescription = "客户名称")]
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// 联系人邮箱
    /// </summary>
    [SugarColumn(ColumnName = "contact_email", Length = 256, IsNullable = true, ColumnDescription = "联系邮箱")]
    public string? ContactEmail { get; set; }

    /// <summary>
    /// 计费套餐方案
    /// </summary>
    [SugarColumn(ColumnName = "billing_plan", Length = 64, IsNullable = false, ColumnDescription = "计费套餐")]
    public string BillingPlan { get; set; } = "standard";

    /// <summary>
    /// 客户是否启用
    /// </summary>
    [SugarColumn(ColumnName = "is_active", IsNullable = false, ColumnDescription = "是否启用")]
    public bool IsActive { get; set; } = true;

    /// <summary>
    /// 客户备注
    /// </summary>
    [SugarColumn(ColumnName = "notes", Length = 512, IsNullable = true, ColumnDescription = "备注")]
    public string? Notes { get; set; }
}
