// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using SqlSugar;
using XiHan.BasicApp.Contracts;
using XiHan.BasicApp.Contracts.Entities;

namespace XiHan.BasicApp.Maguire.Domain.Entities;

/// <summary>
/// 运行时分钟级指标聚合桶
/// </summary>
[SugarTable(TableName = "mg_metric_bucket", TableDescription = "Maguire 指标时间桶")]
[SugarIndex("ix_mg_metric_bucket_rt_metric_time", nameof(RuntimeCode), OrderByType.Asc, nameof(MetricName), OrderByType.Asc, nameof(BucketUtc), OrderByType.Desc)]
[SugarIndex("ix_mg_metric_bucket_rt_tenant_time", nameof(RuntimeCode), OrderByType.Asc, nameof(TargetTenantId), OrderByType.Asc, nameof(BucketUtc), OrderByType.Desc)]
public sealed class MgMetricBucket : AppEntity, IOwnedByTenant
{
    /// <inheritdoc />
    [SugarColumn(ColumnName = "owner_tenant_id", Length = 64, IsNullable = false, ColumnDescription = "属主租户 ID")]
    public string OwnerTenantId { get; set; } = TenantIds.Platform;

    /// <summary>
    /// 所属运行时编码
    /// </summary>
    [SugarColumn(ColumnName = "runtime_code", Length = 64, IsNullable = false, ColumnDescription = "运行时编码")]
    public string RuntimeCode { get; set; } = string.Empty;

    /// <summary>
    /// 目标运行时租户标识
    /// </summary>
    [SugarColumn(ColumnName = "target_tenant_id", Length = 64, IsNullable = false, ColumnDescription = "目标租户标识")]
    public string TargetTenantId { get; set; } = "default";

    /// <summary>
    /// 指标名称
    /// </summary>
    [SugarColumn(ColumnName = "metric_name", Length = 64, IsNullable = false, ColumnDescription = "指标名")]
    public string MetricName { get; set; } = string.Empty;

    /// <summary>
    /// 指标维度键
    /// </summary>
    [SugarColumn(ColumnName = "dimension_key", Length = 128, IsNullable = false, ColumnDescription = "维度键")]
    public string DimensionKey { get; set; } = "all";

    /// <summary>
    /// 指标时间桶起点（UTC，按分钟对齐）
    /// </summary>
    [SugarColumn(ColumnName = "bucket_utc", IsNullable = false, ColumnDescription = "时间桶起点")]
    public DateTimeOffset BucketUtc { get; set; }

    /// <summary>
    /// 采样次数
    /// </summary>
    [SugarColumn(ColumnName = "sample_count", IsNullable = false, ColumnDescription = "采样次数")]
    public int SampleCount { get; set; } = 1;

    /// <summary>
    /// 最新采样值
    /// </summary>
    [SugarColumn(ColumnName = "latest_value", IsNullable = false, ColumnDescription = "最新值")]
    public double LatestValue { get; set; }

    /// <summary>
    /// 桶内最小值
    /// </summary>
    [SugarColumn(ColumnName = "min_value", IsNullable = false, ColumnDescription = "最小值")]
    public double MinValue { get; set; }

    /// <summary>
    /// 桶内最大值
    /// </summary>
    [SugarColumn(ColumnName = "max_value", IsNullable = false, ColumnDescription = "最大值")]
    public double MaxValue { get; set; }

    /// <summary>
    /// 较上一次采样的增量值
    /// </summary>
    [SugarColumn(ColumnName = "delta_value", IsNullable = false, ColumnDescription = "增量值")]
    public double DeltaValue { get; set; }
}
