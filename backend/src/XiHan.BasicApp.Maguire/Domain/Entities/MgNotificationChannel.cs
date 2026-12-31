// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using SqlSugar;
using XiHan.BasicApp.Contracts;
using XiHan.BasicApp.Contracts.Entities;
using XiHan.Framework.Persistence.Abstractions;

namespace XiHan.BasicApp.Maguire.Domain.Entities;

/// <summary>
/// Maguire 通知发送通道
/// </summary>
[SugarTable(TableName = "mg_notification_channel", TableDescription = "Maguire 通知发送通道")]
[EntityIndex(nameof(OwnerTenantId), nameof(Name), IsUnique = true, Name = "ux_mg_notification_channel_tenant_name")]
public sealed class MgNotificationChannel : AppAuditedEntity, IOwnedByTenant
{
    /// <inheritdoc />
    [SugarColumn(ColumnName = "owner_tenant_id", Length = 64, IsNullable = false, ColumnDescription = "属主租户 ID")]
    public string OwnerTenantId { get; set; } = TenantIds.Platform;

    /// <summary>
    /// 通道名称
    /// </summary>
    [SugarColumn(ColumnName = "name", Length = 128, IsNullable = false, ColumnDescription = "通道名称")]
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// 通道类型
    /// </summary>
    /// <remarks>
    /// 允许取值：in_app、email、webhook
    /// </remarks>
    [SugarColumn(ColumnName = "channel_kind", Length = 32, IsNullable = false, ColumnDescription = "通道类型")]
    public string ChannelKind { get; set; } = "in_app";

    /// <summary>
    /// 通道目标地址
    /// </summary>
    /// <remarks>
    /// email 填逗号或分号分隔邮箱，webhook 填 http/https URL，in_app 可为空
    /// </remarks>
    [SugarColumn(ColumnName = "target", Length = 1024, IsNullable = true, ColumnDescription = "通道目标")]
    public string? Target { get; set; }

    /// <summary>
    /// 默认通知内容或卡片模板
    /// </summary>
    /// <remarks>
    /// 支持 {{var}} 占位符，规则未配置专属模板时回退此模板
    /// </remarks>
    [SugarColumn(ColumnName = "default_template", IsNullable = true, ColumnDescription = "默认模板")]
    [LongText]
    public string? DefaultTemplate { get; set; }

    /// <summary>
    /// 通道说明
    /// </summary>
    [SugarColumn(ColumnName = "description", Length = 512, IsNullable = true, ColumnDescription = "通道说明")]
    public string? Description { get; set; }

    /// <summary>
    /// 通道是否启用
    /// </summary>
    [SugarColumn(ColumnName = "is_enabled", IsNullable = false, ColumnDescription = "是否启用")]
    public bool IsEnabled { get; set; } = true;
}
