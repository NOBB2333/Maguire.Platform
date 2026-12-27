// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using SqlSugar;
using XiHan.BasicApp.Contracts;
using XiHan.BasicApp.Contracts.Entities;
using XiHan.Framework.Persistence.Abstractions;

namespace XiHan.BasicApp.Maguire.Domain.Entities;

/// <summary>
/// 爬虫包版本台账
/// </summary>
[SugarTable(TableName = "mg_spider_package", TableDescription = "Maguire 爬虫包版本")]
[EntityIndex(nameof(RuntimeCode), nameof(PackageCode), nameof(Version), IsUnique = true, Name = "ux_mg_spider_package_rt_pkg_ver")]
[SugarIndex("ix_mg_spider_package_runtime_code", nameof(RuntimeCode), OrderByType.Asc)]
public sealed class MgSpiderPackage : AppAuditedEntity, IOwnedByTenant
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
    /// 爬虫包编码
    /// </summary>
    [SugarColumn(ColumnName = "package_code", Length = 128, IsNullable = false, ColumnDescription = "爬虫包编码")]
    public string PackageCode { get; set; } = string.Empty;

    /// <summary>
    /// 爬虫包版本号
    /// </summary>
    [SugarColumn(ColumnName = "version", Length = 64, IsNullable = false, ColumnDescription = "版本号")]
    public string Version { get; set; } = string.Empty;

    /// <summary>
    /// 包内容摘要哈希
    /// </summary>
    [SugarColumn(ColumnName = "content_hash", Length = 128, IsNullable = false, ColumnDescription = "内容摘要哈希")]
    public string ContentHash { get; set; } = string.Empty;

    /// <summary>
    /// 包内包含的爬虫标识 JSON 数组
    /// </summary>
    [SugarColumn(ColumnName = "spider_ids_json", IsNullable = false, ColumnDescription = "爬虫标识列表 JSON")]
    [LongText]
    public string SpiderIdsJson { get; set; } = "[]";

    /// <summary>
    /// 入口程序集名称
    /// </summary>
    [SugarColumn(ColumnName = "entry_assembly", Length = 256, IsNullable = false, ColumnDescription = "入口程序集")]
    public string EntryAssembly { get; set; } = string.Empty;

    /// <summary>
    /// 目标 SDK 版本
    /// </summary>
    [SugarColumn(ColumnName = "sdk_version", Length = 64, IsNullable = false, ColumnDescription = "SDK 版本")]
    public string SdkVersion { get; set; } = string.Empty;

    /// <summary>
    /// 生命周期状态（registered、active、draining、unloaded）
    /// </summary>
    [SugarColumn(ColumnName = "lifecycle_state", Length = 32, IsNullable = false, ColumnDescription = "生命周期状态")]
    public string LifecycleState { get; set; } = "registered";

    /// <summary>
    /// 是否为默认激活版本
    /// </summary>
    [SugarColumn(ColumnName = "is_default_active", IsNullable = false, ColumnDescription = "是否默认激活")]
    public bool IsDefaultActive { get; set; }

    /// <summary>
    /// 包制品存储路径
    /// </summary>
    [SugarColumn(ColumnName = "artifact_path", Length = 512, IsNullable = true, ColumnDescription = "制品存储路径")]
    public string? ArtifactPath { get; set; }
}
