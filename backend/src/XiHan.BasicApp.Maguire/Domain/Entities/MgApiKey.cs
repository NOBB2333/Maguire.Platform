// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using SqlSugar;
using XiHan.BasicApp.Contracts;
using XiHan.BasicApp.Contracts.Entities;
using XiHan.Framework.Persistence.Abstractions;

namespace XiHan.BasicApp.Maguire.Domain.Entities;

/// <summary>
/// 客户应用 API 密钥凭据
/// </summary>
/// <remarks>
/// 明文仅在创建或轮换时返回一次，库内只保存前缀与 SHA-256 摘要
/// </remarks>
[SugarTable(TableName = "mg_api_key", TableDescription = "Maguire 客户应用 API 密钥")]
[EntityIndex(nameof(KeyHash), IsUnique = true, Name = "ux_mg_api_key_key_hash")]
[SugarIndex("ix_mg_api_key_app_id", nameof(AppId), OrderByType.Asc)]
public sealed class MgApiKey : AppAuditedEntity, IOwnedByTenant
{
    /// <inheritdoc />
    [SugarColumn(ColumnName = "owner_tenant_id", Length = 64, IsNullable = false, ColumnDescription = "属主租户 ID")]
    public string OwnerTenantId { get; set; } = TenantIds.Platform;

    /// <summary>
    /// 所属应用主键
    /// </summary>
    [SugarColumn(ColumnName = "app_id", IsNullable = false, ColumnDescription = "所属应用 ID")]
    public Guid AppId { get; set; }

    /// <summary>
    /// 密钥显示名称
    /// </summary>
    [SugarColumn(ColumnName = "name", Length = 128, IsNullable = false, ColumnDescription = "密钥名称")]
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// 密钥可见前缀
    /// </summary>
    [SugarColumn(ColumnName = "key_prefix", Length = 32, IsNullable = false, ColumnDescription = "密钥前缀")]
    public string KeyPrefix { get; set; } = string.Empty;

    /// <summary>
    /// 密钥 SHA-256 哈希值
    /// </summary>
    [SugarColumn(ColumnName = "key_hash", Length = 128, IsNullable = false, ColumnDescription = "密钥哈希")]
    public string KeyHash { get; set; } = string.Empty;

    /// <summary>
    /// 过期时间（UTC，为空表示永不过期）
    /// </summary>
    [SugarColumn(ColumnName = "expires_at_utc", IsNullable = true, ColumnDescription = "过期时间")]
    public DateTimeOffset? ExpiresAtUtc { get; set; }

    /// <summary>
    /// 吊销时间（UTC，为空表示未吊销）
    /// </summary>
    [SugarColumn(ColumnName = "revoked_at_utc", IsNullable = true, ColumnDescription = "吊销时间")]
    public DateTimeOffset? RevokedAtUtc { get; set; }

    /// <summary>
    /// 轮换来源密钥主键
    /// </summary>
    [SugarColumn(ColumnName = "rotated_from_key_id", IsNullable = true, ColumnDescription = "轮换前密钥 ID")]
    public Guid? RotatedFromKeyId { get; set; }

    /// <summary>
    /// 最近使用时间（UTC）
    /// </summary>
    [SugarColumn(ColumnName = "last_used_at_utc", IsNullable = true, ColumnDescription = "最近使用时间")]
    public DateTimeOffset? LastUsedAtUtc { get; set; }
}
