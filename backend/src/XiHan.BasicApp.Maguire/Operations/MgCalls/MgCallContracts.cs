// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.ComponentModel.DataAnnotations;
using XiHan.BasicApp.Maguire.Domain.Entities;
using XiHan.BasicApp.Maguire.Operations.MgServices;

namespace XiHan.BasicApp.Maguire.Operations.MgCalls;

/// <summary>
/// OpenAPI 调用日志响应
/// </summary>
/// <param name="Id">日志主键</param>
/// <param name="RequestId">请求唯一标识</param>
/// <param name="ClientId">客户主键</param>
/// <param name="AppId">应用主键</param>
/// <param name="KeyPrefix">密钥前缀</param>
/// <param name="ServiceBindingId">服务绑定主键</param>
/// <param name="EndpointCode">服务端点编码</param>
/// <param name="HttpStatus">HTTP 状态码</param>
/// <param name="BusinessStatus">业务状态</param>
/// <param name="DurationMs">耗时毫秒</param>
/// <param name="PrimaryRunId">主关联运行标识</param>
/// <param name="SecondaryRunIdsJson">次关联运行列表 JSON</param>
/// <param name="IsAsyncJob">是否异步作业</param>
/// <param name="JobState">异步作业状态</param>
/// <param name="StageTimingsJson">六阶段耗时 JSON</param>
/// <param name="ErrorCode">失败错误码</param>
/// <param name="OccurredAtUtc">发生时间</param>
/// <param name="CompletedAtUtc">完成时间</param>
/// <param name="ClientCode">客户编码</param>
/// <param name="ClientName">客户名称</param>
/// <param name="AppCode">应用编码</param>
/// <param name="AppName">应用名称</param>
/// <param name="DisplayName">服务显示名称</param>
/// <param name="ResponseBodyPreview">响应体预览（前 8 KiB）</param>
public sealed record MgApiCallLogResponse(
    Guid Id,
    string RequestId,
    Guid? ClientId,
    Guid? AppId,
    string? KeyPrefix,
    Guid? ServiceBindingId,
    string EndpointCode,
    int HttpStatus,
    string BusinessStatus,
    long DurationMs,
    string? PrimaryRunId,
    string SecondaryRunIdsJson,
    bool IsAsyncJob,
    string? JobState,
    string StageTimingsJson,
    string? ErrorCode,
    DateTimeOffset OccurredAtUtc,
    DateTimeOffset? CompletedAtUtc,
    string? ClientCode = null,
    string? ClientName = null,
    string? AppCode = null,
    string? AppName = null,
    string? DisplayName = null,
    string? ResponseBodyPreview = null)
{
    /// <summary>
    /// 响应体预览最大字符数（8 KiB）
    /// </summary>
    public const int MaxResponsePreviewLength = 8192;

    /// <summary>
    /// 从实体投影调用日志响应
    /// </summary>
    /// <param name="entity">调用日志实体</param>
    /// <param name="clientCode">客户编码</param>
    /// <param name="clientName">客户名称</param>
    /// <param name="appCode">应用编码</param>
    /// <param name="appName">应用名称</param>
    /// <param name="displayName">服务显示名称</param>
    /// <returns>调用日志响应</returns>
    public static MgApiCallLogResponse From(
        MgApiCallLog entity,
        string? clientCode = null,
        string? clientName = null,
        string? appCode = null,
        string? appName = null,
        string? displayName = null)
    {
        ArgumentNullException.ThrowIfNull(entity);
        var preview = string.IsNullOrEmpty(entity.ResponseBodyJson)
            ? null
            : entity.ResponseBodyJson.Length <= MaxResponsePreviewLength
                ? entity.ResponseBodyJson
                : entity.ResponseBodyJson[..MaxResponsePreviewLength];
        return new MgApiCallLogResponse(
            entity.Id,
            entity.RequestId,
            entity.ClientId,
            entity.AppId,
            entity.KeyPrefix,
            entity.ServiceBindingId,
            entity.EndpointCode,
            entity.HttpStatus,
            entity.BusinessStatus,
            entity.DurationMs,
            entity.PrimaryRunId,
            entity.SecondaryRunIdsJson,
            entity.IsAsyncJob,
            entity.JobState,
            entity.StageTimingsJson,
            entity.ErrorCode,
            entity.OccurredAtUtc,
            entity.CompletedAtUtc,
            clientCode,
            clientName,
            appCode,
            appName,
            displayName,
            preview);
    }
}

/// <summary>
/// 调用质量汇总查询请求
/// </summary>
/// <param name="EndpointCode">可选服务端点过滤</param>
/// <param name="AppId">可选应用主键过滤</param>
/// <param name="Hours">统计窗口小时数（1–720，缺省 24）</param>
public sealed record MgCallsSummaryRequest(
    [StringLength(128)] string? EndpointCode = null,
    Guid? AppId = null,
    [Range(1, 720)] int Hours = 24);

/// <summary>
/// 调用质量时间桶统计项
/// </summary>
/// <param name="BucketUtc">时间桶起点（UTC）</param>
/// <param name="TotalCalls">调用总数</param>
/// <param name="SucceededCalls">成功调用数</param>
/// <param name="FailedCalls">失败调用数</param>
/// <param name="RejectedCalls">拒绝调用数</param>
/// <param name="AvgDurationMs">平均耗时（毫秒）</param>
public sealed record MgCallsTrendBucket(
    DateTimeOffset BucketUtc,
    long TotalCalls,
    long SucceededCalls,
    long FailedCalls,
    long RejectedCalls,
    double AvgDurationMs);

/// <summary>
/// 调用质量汇总响应
/// </summary>
/// <param name="WindowHours">统计窗口小时数</param>
/// <param name="TotalCalls">调用总数</param>
/// <param name="SucceededCalls">成功调用数</param>
/// <param name="FailedCalls">失败调用数</param>
/// <param name="RejectedCalls">校验拒绝调用数</param>
/// <param name="AsyncJobs">异步作业数</param>
/// <param name="SuccessRate">成功率（百分比）</param>
/// <param name="AvgDurationMs">平均耗时（毫秒）</param>
/// <param name="P95DurationMs">P95 耗时（毫秒）</param>
/// <param name="SampledAtUtc">统计时间（UTC）</param>
/// <param name="Buckets">服务端聚合的窗口时间序列桶</param>
public sealed record MgCallsSummaryResponse(
    int WindowHours,
    long TotalCalls,
    long SucceededCalls,
    long FailedCalls,
    long RejectedCalls,
    long AsyncJobs,
    double SuccessRate,
    double AvgDurationMs,
    long P95DurationMs,
    DateTimeOffset SampledAtUtc,
    IReadOnlyList<MgCallsTrendBucket>? Buckets = null);

/// <summary>
/// 单次调用六阶段时间轴查询请求
/// </summary>
/// <param name="RequestId">请求唯一标识</param>
public sealed record MgCallTimelineRequest([Required, StringLength(128, MinimumLength = 1)] string RequestId);

/// <summary>
/// 配额台账流水条目
/// </summary>
/// <param name="Id">流水主键</param>
/// <param name="GrantId">授权主键</param>
/// <param name="Delta">配额增量</param>
/// <param name="Reason">记账原因</param>
/// <param name="OccurredAtUtc">记账时间</param>
public sealed record MgQuotaLedgerEntryResponse(
    Guid Id,
    Guid GrantId,
    long Delta,
    string Reason,
    DateTimeOffset OccurredAtUtc);

/// <summary>
/// 单次调用六阶段履约时间轴响应
/// </summary>
/// <param name="Call">调用日志主记录</param>
/// <param name="Stages">解析后的六阶段明细</param>
/// <param name="LedgerEntries">关联的配额扣费与退款流水</param>
public sealed record MgCallTimelineResponse(
    MgApiCallLogResponse Call,
    IReadOnlyList<MgCallStageTiming> Stages,
    IReadOnlyList<MgQuotaLedgerEntryResponse> LedgerEntries);

/// <summary>
/// 配额对账查询请求
/// </summary>
/// <param name="GrantId">可选授权主键过滤</param>
/// <param name="PeriodKind">周期类型（daily 或 monthly）</param>
/// <param name="PeriodKey">可选周期键过滤</param>
public sealed record MgQuotaReconciliationRequest(
    Guid? GrantId = null,
    [StringLength(16)] string? PeriodKind = null,
    [StringLength(32)] string? PeriodKey = null);

/// <summary>
/// 单个授权的配额对账项
/// </summary>
/// <param name="GrantId">授权主键</param>
/// <param name="AppId">应用主键</param>
/// <param name="ServiceBindingId">服务绑定主键</param>
/// <param name="DailyQuota">日配额上限</param>
/// <param name="MonthlyQuota">月配额上限</param>
/// <param name="UsageTotal">用量表合计</param>
/// <param name="LedgerNetTotal">流水表净计费合计</param>
/// <param name="TotalCharged">累计扣费</param>
/// <param name="TotalRefunded">累计退款</param>
/// <param name="Discrepancy">差异量（UsageTotal - LedgerNetTotal）</param>
/// <param name="IsBalanced">是否账实相符</param>
/// <param name="ClientCode">客户编码</param>
/// <param name="ClientName">客户名称</param>
/// <param name="AppCode">应用编码</param>
/// <param name="AppName">应用名称</param>
/// <param name="EndpointCode">服务端点编码</param>
/// <param name="ServiceDisplayName">服务显示名称</param>
public sealed record MgQuotaReconciliationItem(
    Guid GrantId,
    Guid AppId,
    Guid ServiceBindingId,
    long DailyQuota,
    long MonthlyQuota,
    long UsageTotal,
    long LedgerNetTotal,
    long TotalCharged,
    long TotalRefunded,
    long Discrepancy,
    bool IsBalanced,
    string? ClientCode = null,
    string? ClientName = null,
    string? AppCode = null,
    string? AppName = null,
    string? EndpointCode = null,
    string? ServiceDisplayName = null);

/// <summary>
/// 原子配额用量与流水对账响应
/// </summary>
/// <param name="ReconciledAtUtc">对账时间（UTC）</param>
/// <param name="TotalGrants">符合条件的授权总数</param>
/// <param name="UnbalancedGrants">存在差异的授权数</param>
/// <param name="Items">逐授权对账明细</param>
/// <param name="Truncated">明细是否因上限被截断</param>
public sealed record MgQuotaReconciliationResponse(
    DateTimeOffset ReconciledAtUtc,
    int TotalGrants,
    int UnbalancedGrants,
    IReadOnlyList<MgQuotaReconciliationItem> Items,
    bool Truncated = false);
