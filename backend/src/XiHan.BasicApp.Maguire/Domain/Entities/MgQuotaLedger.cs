// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using SqlSugar;
using XiHan.BasicApp.Contracts;
using XiHan.BasicApp.Contracts.Entities;

namespace XiHan.BasicApp.Maguire.Domain.Entities;

/// <summary>
/// 配额计费与退款幂等流水台账
/// </summary>
/// <remarks>
/// 按 <c>(request_id, reason)</c> 建立唯一索引，保证单次请求的扣费与退款严格幂等
/// </remarks>
[SugarTable(TableName = "mg_quota_ledger", TableDescription = "Maguire 配额计费流水")]
[SugarIndex("ux_mg_quota_ledger_request_reason", nameof(RequestId), OrderByType.Asc, nameof(Reason), OrderByType.Asc, true)]
[SugarIndex("ix_mg_quota_ledger_grant_occurred", nameof(GrantId), OrderByType.Asc, nameof(OccurredAtUtc), OrderByType.Desc)]
public sealed class MgQuotaLedger : AppRecord, IOwnedByTenant
{
    /// <inheritdoc />
    [SugarColumn(ColumnName = "owner_tenant_id", Length = 64, IsNullable = false, ColumnDescription = "属主租户 ID")]
    public string OwnerTenantId { get; set; } = TenantIds.Platform;

    /// <summary>
    /// 调用请求唯一标识
    /// </summary>
    [SugarColumn(ColumnName = "request_id", Length = 128, IsNullable = false, ColumnDescription = "请求标识")]
    public string RequestId { get; set; } = string.Empty;

    /// <summary>
    /// 所属授权主键
    /// </summary>
    [SugarColumn(ColumnName = "grant_id", IsNullable = false, ColumnDescription = "授权 ID")]
    public Guid GrantId { get; set; }

    /// <summary>
    /// 配额变更量（正数扣费，负数退款）
    /// </summary>
    [SugarColumn(ColumnName = "delta", IsNullable = false, ColumnDescription = "配额增量")]
    public long Delta { get; set; }

    /// <summary>
    /// 记账原因（charge、refund、adjustment）
    /// </summary>
    [SugarColumn(ColumnName = "reason", Length = 32, IsNullable = false, ColumnDescription = "记账原因")]
    public string Reason { get; set; } = "charge";

    /// <summary>
    /// 流水发生时间（UTC）
    /// </summary>
    [SugarColumn(ColumnName = "occurred_at_utc", IsNullable = false, ColumnDescription = "发生时间")]
    public DateTimeOffset OccurredAtUtc { get; set; }
}
