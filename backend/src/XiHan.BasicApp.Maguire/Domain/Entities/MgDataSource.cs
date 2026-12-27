// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using SqlSugar;
using XiHan.BasicApp.Contracts;
using XiHan.BasicApp.Contracts.Entities;
using XiHan.Framework.Persistence.Abstractions;

namespace XiHan.BasicApp.Maguire.Domain.Entities;

/// <summary>
/// 采集数据源与白名单策略
/// </summary>
[SugarTable(TableName = "mg_data_source", TableDescription = "Maguire 数据源与策略")]
[EntityIndex(nameof(RuntimeCode), nameof(SourceCode), IsUnique = true, Name = "ux_mg_data_source_runtime_source")]
[SugarIndex("ix_mg_data_source_runtime_code", nameof(RuntimeCode), OrderByType.Asc)]
public sealed class MgDataSource : AppAuditedEntity, IOwnedByTenant
{
    /// <inheritdoc />
    [SugarColumn(ColumnName = "owner_tenant_id", Length = 64, IsNullable = false, ColumnDescription = "属主租户 ID")]
    public string OwnerTenantId { get; set; } = TenantIds.Platform;

    /// <summary>
    /// 所属运行时编码
    /// </summary>
    [SugarColumn(ColumnName = "runtime_code", Length = 64, IsNullable = false, ColumnDescription = "所属运行时编码")]
    public string RuntimeCode { get; set; } = string.Empty;

    /// <summary>
    /// 数据源唯一编码
    /// </summary>
    [SugarColumn(ColumnName = "source_code", Length = 64, IsNullable = false, ColumnDescription = "数据源编码")]
    public string SourceCode { get; set; } = string.Empty;

    /// <summary>
    /// 数据源名称
    /// </summary>
    [SugarColumn(ColumnName = "name", Length = 128, IsNullable = false, ColumnDescription = "数据源名称")]
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// 允许访问的域名白名单 JSON 数组
    /// </summary>
    [SugarColumn(ColumnName = "allowed_domains_json", IsNullable = false, ColumnDescription = "域名白名单 JSON")]
    [LongText]
    public string AllowedDomainsJson { get; set; } = "[]";

    /// <summary>
    /// 运行时密钥引用名
    /// </summary>
    [SugarColumn(ColumnName = "secret_ref", Length = 128, IsNullable = true, ColumnDescription = "密钥引用")]
    public string? SecretRef { get; set; }

    /// <summary>
    /// 最大并发采集度
    /// </summary>
    [SugarColumn(ColumnName = "max_concurrency", IsNullable = false, ColumnDescription = "最大并发度")]
    public int MaxConcurrency { get; set; } = 8;

    /// <summary>
    /// 策略修订版本号
    /// </summary>
    [SugarColumn(ColumnName = "policy_revision", IsNullable = false, ColumnDescription = "策略修订版")]
    public int PolicyRevision { get; set; } = 1;

    /// <summary>
    /// 是否处于启用状态
    /// </summary>
    [SugarColumn(ColumnName = "is_active", IsNullable = false, ColumnDescription = "是否启用")]
    public bool IsActive { get; set; } = true;
}
