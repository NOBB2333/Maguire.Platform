// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using SqlSugar;
using XiHan.BasicApp.Contracts;
using XiHan.BasicApp.Contracts.Entities;
using XiHan.Framework.Persistence.Abstractions;

namespace XiHan.BasicApp.Maguire.Domain.Entities;

/// <summary>
/// 客户下属开放应用实体
/// </summary>
[SugarTable(TableName = "mg_api_application", TableDescription = "Maguire 客户应用")]
[EntityIndex(nameof(ClientId), nameof(AppCode), IsUnique = true, Name = "ux_mg_api_application_client_app")]
[SugarIndex("ix_mg_api_application_client_id", nameof(ClientId), OrderByType.Asc)]
public sealed class MgApiApplication : AppAuditedEntity, IOwnedByTenant
{
    /// <inheritdoc />
    [SugarColumn(ColumnName = "owner_tenant_id", Length = 64, IsNullable = false, ColumnDescription = "属主租户 ID")]
    public string OwnerTenantId { get; set; } = TenantIds.Platform;

    /// <summary>
    /// 所属客户主键
    /// </summary>
    [SugarColumn(ColumnName = "client_id", IsNullable = false, ColumnDescription = "所属客户 ID")]
    public Guid ClientId { get; set; }

    /// <summary>
    /// 应用编码（客户内唯一）
    /// </summary>
    [SugarColumn(ColumnName = "app_code", Length = 64, IsNullable = false, ColumnDescription = "应用编码")]
    public string AppCode { get; set; } = string.Empty;

    /// <summary>
    /// 应用名称
    /// </summary>
    [SugarColumn(ColumnName = "name", Length = 128, IsNullable = false, ColumnDescription = "应用名称")]
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// 默认绑定的运行时编码
    /// </summary>
    [SugarColumn(ColumnName = "runtime_code", Length = 64, IsNullable = false, ColumnDescription = "运行时编码")]
    public string RuntimeCode { get; set; } = string.Empty;

    /// <summary>
    /// 目标运行时租户标识
    /// </summary>
    [SugarColumn(ColumnName = "target_tenant_id", Length = 64, IsNullable = false, ColumnDescription = "目标租户标识")]
    public string TargetTenantId { get; set; } = "default";

    /// <summary>
    /// 异步任务回调 Webhook 地址
    /// </summary>
    [SugarColumn(ColumnName = "callback_webhook_url", Length = 512, IsNullable = true, ColumnDescription = "回调地址")]
    public string? CallbackWebhookUrl { get; set; }

    /// <summary>
    /// 应用是否启用
    /// </summary>
    [SugarColumn(ColumnName = "is_active", IsNullable = false, ColumnDescription = "是否启用")]
    public bool IsActive { get; set; } = true;
}
