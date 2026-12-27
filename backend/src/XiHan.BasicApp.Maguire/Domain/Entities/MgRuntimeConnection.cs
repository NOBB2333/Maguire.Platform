// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using SqlSugar;
using XiHan.BasicApp.Contracts;
using XiHan.BasicApp.Contracts.Entities;
using XiHan.Framework.Persistence.Abstractions;

namespace XiHan.BasicApp.Maguire.Domain.Entities;

/// <summary>
/// Maguire 运行时连接配置
/// </summary>
/// <remarks>
/// 记录接入控制平面的 Maguire.Host 实例地址、鉴权方式、加密凭据及最近探活结果
/// </remarks>
[SugarTable(TableName = "mg_runtime_connection", TableDescription = "Maguire 运行时连接")]
[EntityIndex(nameof(RuntimeCode), IsUnique = true, Name = "ux_mg_runtime_connection_runtime_code")]
public sealed class MgRuntimeConnection : AppAuditedEntity, IOwnedByTenant
{
    /// <inheritdoc />
    [SugarColumn(ColumnName = "owner_tenant_id", Length = 64, IsNullable = false, ColumnDescription = "属主租户 ID")]
    public string OwnerTenantId { get; set; } = TenantIds.Platform;

    /// <summary>
    /// 运行时唯一编码
    /// </summary>
    [SugarColumn(ColumnName = "runtime_code", Length = 64, IsNullable = false, ColumnDescription = "运行时唯一编码")]
    public string RuntimeCode { get; set; } = string.Empty;

    /// <summary>
    /// 显示名称
    /// </summary>
    [SugarColumn(ColumnName = "name", Length = 128, IsNullable = false, ColumnDescription = "显示名称")]
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// 运行时基础地址
    /// </summary>
    [SugarColumn(ColumnName = "base_url", Length = 512, IsNullable = false, ColumnDescription = "运行时基础地址")]
    public string BaseUrl { get; set; } = string.Empty;

    /// <summary>
    /// 鉴权方式（none、bearer、apikey）
    /// </summary>
    [SugarColumn(ColumnName = "auth_kind", Length = 32, IsNullable = false, ColumnDescription = "鉴权方式")]
    public string AuthKind { get; set; } = "none";

    /// <summary>
    /// AES-256-GCM 加密后的凭据密文
    /// </summary>
    [SugarColumn(ColumnName = "encrypted_credential", IsNullable = true, ColumnDescription = "加密凭据密文")]
    [LongText]
    public string? EncryptedCredential { get; set; }

    /// <summary>
    /// 是否启用该运行时连接
    /// </summary>
    [SugarColumn(ColumnName = "is_enabled", IsNullable = false, ColumnDescription = "是否启用")]
    public bool IsEnabled { get; set; } = true;

    /// <summary>
    /// 运行时底层数据库引擎
    /// </summary>
    [SugarColumn(ColumnName = "db_engine", Length = 64, IsNullable = true, ColumnDescription = "数据库引擎")]
    public string? DbEngine { get; set; }

    /// <summary>
    /// 运行时协议或架构版本
    /// </summary>
    [SugarColumn(ColumnName = "schema_version", Length = 64, IsNullable = true, ColumnDescription = "架构版本")]
    public string? SchemaVersion { get; set; }

    /// <summary>
    /// 最近健康状态
    /// </summary>
    [SugarColumn(ColumnName = "last_health_state", Length = 32, IsNullable = false, ColumnDescription = "最近健康状态")]
    public string LastHealthState { get; set; } = "unknown";

    /// <summary>
    /// 运行时能力声明 JSON
    /// </summary>
    [SugarColumn(ColumnName = "capabilities_json", IsNullable = true, ColumnDescription = "能力声明 JSON")]
    [LongText]
    public string? CapabilitiesJson { get; set; }

    /// <summary>
    /// 最近测试连接时间（UTC）
    /// </summary>
    [SugarColumn(ColumnName = "last_tested_at_utc", IsNullable = true, ColumnDescription = "最近测试时间")]
    public DateTimeOffset? LastTestedAtUtc { get; set; }
}
