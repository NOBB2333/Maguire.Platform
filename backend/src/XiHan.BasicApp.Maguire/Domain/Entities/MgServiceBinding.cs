// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using SqlSugar;
using XiHan.BasicApp.Contracts;
using XiHan.BasicApp.Contracts.Entities;
using XiHan.Framework.Persistence.Abstractions;

namespace XiHan.BasicApp.Maguire.Domain.Entities;

/// <summary>
/// 开放数据服务绑定定义
/// </summary>
[SugarTable(TableName = "mg_service_binding", TableDescription = "Maguire 开放数据服务绑定")]
[EntityIndex(nameof(EndpointCode), nameof(Version), IsUnique = true, Name = "ux_mg_service_binding_ep_ver")]
[SugarIndex("ix_mg_service_binding_runtime_code", nameof(RuntimeCode), OrderByType.Asc)]
public sealed class MgServiceBinding : AppAuditedEntity, IOwnedByTenant
{
    /// <inheritdoc />
    [SugarColumn(ColumnName = "owner_tenant_id", Length = 64, IsNullable = false, ColumnDescription = "属主租户 ID")]
    public string OwnerTenantId { get; set; } = TenantIds.Platform;

    /// <summary>
    /// 对外服务端点编码
    /// </summary>
    [SugarColumn(ColumnName = "endpoint_code", Length = 128, IsNullable = false, ColumnDescription = "服务端点编码")]
    public string EndpointCode { get; set; } = string.Empty;

    /// <summary>
    /// 服务版本号
    /// </summary>
    [SugarColumn(ColumnName = "version", Length = 32, IsNullable = false, ColumnDescription = "服务版本")]
    public string Version { get; set; } = "v1";

    /// <summary>
    /// 服务显示名称
    /// </summary>
    [SugarColumn(ColumnName = "display_name", Length = 128, IsNullable = false, ColumnDescription = "显示名称")]
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>
    /// 服务执行模式（StoredQuery、RealtimeInvoke、AsyncJob）
    /// </summary>
    [SugarColumn(ColumnName = "mode", Length = 32, IsNullable = false, ColumnDescription = "服务模式")]
    public string Mode { get; set; } = "RealtimeInvoke";

    /// <summary>
    /// 目标运行时编码
    /// </summary>
    [SugarColumn(ColumnName = "runtime_code", Length = 64, IsNullable = false, ColumnDescription = "目标运行时编码")]
    public string RuntimeCode { get; set; } = string.Empty;

    /// <summary>
    /// 绑定的爬虫标识
    /// </summary>
    [SugarColumn(ColumnName = "spider_id", Length = 128, IsNullable = false, ColumnDescription = "爬虫标识")]
    public string SpiderId { get; set; } = string.Empty;

    /// <summary>
    /// 指定的爬虫版本（为空取默认激活版）
    /// </summary>
    [SugarColumn(ColumnName = "spider_version", Length = 64, IsNullable = true, ColumnDescription = "爬虫版本")]
    public string? SpiderVersion { get; set; }

    /// <summary>
    /// 绑定的爬虫操作名
    /// </summary>
    [SugarColumn(ColumnName = "operation_name", Length = 128, IsNullable = false, ColumnDescription = "爬虫操作名")]
    public string OperationName { get; set; } = string.Empty;

    /// <summary>
    /// 关联数据源编码
    /// </summary>
    [SugarColumn(ColumnName = "data_source_code", Length = 64, IsNullable = true, ColumnDescription = "关联数据源编码")]
    public string? DataSourceCode { get; set; }

    /// <summary>
    /// 数据范围约束 JSON
    /// </summary>
    [SugarColumn(ColumnName = "data_scope_json", IsNullable = false, ColumnDescription = "数据范围 JSON")]
    [LongText]
    public string DataScopeJson { get; set; } = "{}";

    /// <summary>
    /// 字段裁剪与投影配置 JSON
    /// </summary>
    [SugarColumn(ColumnName = "field_projection_json", IsNullable = false, ColumnDescription = "字段投影 JSON")]
    [LongText]
    public string FieldProjectionJson { get; set; } = "[]";

    /// <summary>
    /// 输入参数映射模板 JSON
    /// </summary>
    [SugarColumn(ColumnName = "input_template_json", IsNullable = false, ColumnDescription = "输入模板 JSON")]
    [LongText]
    public string InputTemplateJson { get; set; } = "{}";

    /// <summary>
    /// 调用超时时间（毫秒）
    /// </summary>
    [SugarColumn(ColumnName = "timeout_ms", IsNullable = false, ColumnDescription = "超时毫秒数")]
    public int TimeoutMs { get; set; } = 15_000;

    /// <summary>
    /// 是否启用该服务绑定
    /// </summary>
    [SugarColumn(ColumnName = "is_enabled", IsNullable = false, ColumnDescription = "是否启用")]
    public bool IsEnabled { get; set; } = true;
}
