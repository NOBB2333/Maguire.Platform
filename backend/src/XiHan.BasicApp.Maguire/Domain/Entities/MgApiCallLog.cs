// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using SqlSugar;
using XiHan.BasicApp.Contracts;
using XiHan.BasicApp.Contracts.Entities;
using XiHan.Framework.Persistence.Abstractions;

namespace XiHan.BasicApp.Maguire.Domain.Entities;

/// <summary>
/// OpenAPI 与沙盒调用审计日志
/// </summary>
[SugarTable(TableName = "mg_api_call_log", TableDescription = "Maguire 服务调用日志")]
[SugarIndex("ux_mg_api_call_log_request_id", nameof(RequestId), OrderByType.Asc, true)]
[SugarIndex("ix_mg_api_call_log_occurred", nameof(OccurredAtUtc), OrderByType.Desc)]
[SugarIndex("ix_mg_api_call_log_app_occurred", nameof(AppId), OrderByType.Asc, nameof(OccurredAtUtc), OrderByType.Desc)]
[SugarIndex("ix_mg_api_call_log_endpoint_time", nameof(EndpointCode), OrderByType.Asc, nameof(OccurredAtUtc), OrderByType.Desc)]
public sealed class MgApiCallLog : AppRecord, IOwnedByTenant
{
    /// <inheritdoc />
    [SugarColumn(ColumnName = "owner_tenant_id", Length = 64, IsNullable = false, ColumnDescription = "属主租户 ID")]
    public string OwnerTenantId { get; set; } = TenantIds.Platform;

    /// <summary>
    /// 幂等重放缓存的响应体 JSON
    /// </summary>
    [SugarColumn(ColumnName = "response_body_json", IsNullable = true, ColumnDescription = "幂等重放响应 JSON")]
    [LongText]
    public string? ResponseBodyJson { get; set; }

    /// <summary>
    /// 请求唯一标识
    /// </summary>
    [SugarColumn(ColumnName = "request_id", Length = 128, IsNullable = false, ColumnDescription = "请求标识")]
    public string RequestId { get; set; } = string.Empty;

    /// <summary>
    /// 客户主键（沙盒调用可为空）
    /// </summary>
    [SugarColumn(ColumnName = "client_id", IsNullable = true, ColumnDescription = "客户 ID")]
    public Guid? ClientId { get; set; }

    /// <summary>
    /// 应用主键（沙盒调用可为空）
    /// </summary>
    [SugarColumn(ColumnName = "app_id", IsNullable = true, ColumnDescription = "应用 ID")]
    public Guid? AppId { get; set; }

    /// <summary>
    /// 调用方密钥前缀
    /// </summary>
    [SugarColumn(ColumnName = "key_prefix", Length = 32, IsNullable = true, ColumnDescription = "密钥前缀")]
    public string? KeyPrefix { get; set; }

    /// <summary>
    /// 命中的服务绑定主键
    /// </summary>
    [SugarColumn(ColumnName = "service_binding_id", IsNullable = true, ColumnDescription = "服务绑定 ID")]
    public Guid? ServiceBindingId { get; set; }

    /// <summary>
    /// 调用的服务端点编码
    /// </summary>
    [SugarColumn(ColumnName = "endpoint_code", Length = 128, IsNullable = false, ColumnDescription = "服务端点编码")]
    public string EndpointCode { get; set; } = string.Empty;

    /// <summary>
    /// 最终 HTTP 状态码
    /// </summary>
    [SugarColumn(ColumnName = "http_status", IsNullable = false, ColumnDescription = "HTTP 状态码")]
    public int HttpStatus { get; set; }

    /// <summary>
    /// 业务状态（succeeded、failed、rejected、queued、running）
    /// </summary>
    [SugarColumn(ColumnName = "business_status", Length = 32, IsNullable = false, ColumnDescription = "业务状态")]
    public string BusinessStatus { get; set; } = "succeeded";

    /// <summary>
    /// 端到端总耗时（毫秒）
    /// </summary>
    [SugarColumn(ColumnName = "duration_ms", IsNullable = false, ColumnDescription = "耗时毫秒")]
    public long DurationMs { get; set; }

    /// <summary>
    /// 主关联的运行时 Run 标识
    /// </summary>
    [SugarColumn(ColumnName = "primary_run_id", Length = 128, IsNullable = true, ColumnDescription = "主运行 ID")]
    public string? PrimaryRunId { get; set; }

    /// <summary>
    /// 附加关联的运行时 Run 标识列表 JSON
    /// </summary>
    [SugarColumn(ColumnName = "secondary_run_ids_json", IsNullable = false, ColumnDescription = "次运行 ID 列表 JSON")]
    [LongText]
    public string SecondaryRunIdsJson { get; set; } = "[]";

    /// <summary>
    /// 是否为异步作业模式调用
    /// </summary>
    [SugarColumn(ColumnName = "is_async_job", IsNullable = false, ColumnDescription = "是否异步作业")]
    public bool IsAsyncJob { get; set; }

    /// <summary>
    /// 异步作业状态
    /// </summary>
    [SugarColumn(ColumnName = "job_state", Length = 32, IsNullable = true, ColumnDescription = "作业状态")]
    public string? JobState { get; set; }

    /// <summary>
    /// 六阶段履约耗时明细 JSON
    /// </summary>
    [SugarColumn(ColumnName = "stage_timings_json", IsNullable = false, ColumnDescription = "六阶段耗时 JSON")]
    [LongText]
    public string StageTimingsJson { get; set; } = "[]";

    /// <summary>
    /// 失败时的业务错误码
    /// </summary>
    [SugarColumn(ColumnName = "error_code", Length = 64, IsNullable = true, ColumnDescription = "错误码")]
    public string? ErrorCode { get; set; }

    /// <summary>
    /// 请求开始时间（UTC）
    /// </summary>
    [SugarColumn(ColumnName = "occurred_at_utc", IsNullable = false, ColumnDescription = "发生时间")]
    public DateTimeOffset OccurredAtUtc { get; set; }

    /// <summary>
    /// 请求完成时间（UTC）
    /// </summary>
    [SugarColumn(ColumnName = "completed_at_utc", IsNullable = true, ColumnDescription = "完成时间")]
    public DateTimeOffset? CompletedAtUtc { get; set; }
}
