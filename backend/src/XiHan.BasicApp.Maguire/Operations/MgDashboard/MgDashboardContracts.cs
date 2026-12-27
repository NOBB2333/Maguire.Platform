// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.ComponentModel.DataAnnotations;
using System.Text.Json;

namespace XiHan.BasicApp.Maguire.Operations.MgDashboard;

/// <summary>
/// 仪表盘公共查询请求
/// </summary>
/// <param name="RuntimeCode">可选运行时编码过滤</param>
/// <param name="TargetTenantId">可选目标租户过滤</param>
public sealed record MgDashboardQueryRequest(
    [StringLength(64)] string? RuntimeCode = null,
    [StringLength(64)] string? TargetTenantId = null);

/// <summary>
/// 仪表盘总览响应
/// </summary>
/// <param name="Coverage">数据覆盖度（complete、partial、unreachable）</param>
/// <param name="SampledAtUtc">采样时间（UTC）</param>
/// <param name="ConfiguredRuntimes">已配置运行时数</param>
/// <param name="ReachableRuntimes">当前可达运行时数</param>
/// <param name="ActiveRuns">活跃运行数（不可达时为空）</param>
/// <param name="OnlineWorkers">在线工作节点数（不可达时为空）</param>
/// <param name="RecentFailures">最近失败数（不可达时为空）</param>
/// <param name="BrowserActiveSessions">活跃浏览器会话数（不可达时为空）</param>
/// <param name="OpenIncidents">未关闭告警事件数</param>
/// <param name="ApiCalls24h">近 24 小时 OpenAPI 调用总数</param>
/// <param name="ApiSuccessRate24h">近 24 小时 OpenAPI 成功率（百分比）</param>
/// <param name="Runtimes">各运行时明细快照</param>
public sealed record MgDashboardOverviewResponse(
    string Coverage,
    DateTimeOffset SampledAtUtc,
    int ConfiguredRuntimes,
    int ReachableRuntimes,
    long? ActiveRuns,
    int? OnlineWorkers,
    long? RecentFailures,
    long? BrowserActiveSessions,
    int OpenIncidents,
    long ApiCalls24h,
    double ApiSuccessRate24h,
    IReadOnlyList<MgRuntimeOverviewItem> Runtimes);

/// <summary>
/// 单个运行时的总览快照项
/// </summary>
/// <param name="RuntimeCode">运行时编码</param>
/// <param name="Name">运行时名称</param>
/// <param name="Coverage">覆盖度</param>
/// <param name="LastHealthState">健康状态</param>
/// <param name="ActiveRuns">活跃运行数</param>
/// <param name="OnlineWorkers">在线节点数</param>
/// <param name="RecentFailures">失败计数</param>
/// <param name="ErrorMessage">不可达原因</param>
public sealed record MgRuntimeOverviewItem(
    string RuntimeCode,
    string Name,
    string Coverage,
    string LastHealthState,
    long? ActiveRuns,
    int? OnlineWorkers,
    long? RecentFailures,
    string? ErrorMessage);

/// <summary>
/// 仪表盘趋势查询请求
/// </summary>
/// <param name="RuntimeCode">可选运行时编码</param>
/// <param name="TargetTenantId">可选租户标识</param>
/// <param name="MetricName">可选指标名称</param>
/// <param name="Hours">时间窗口小时数（1–168，缺省 24）</param>
public sealed record MgDashboardTrendsRequest(
    [StringLength(64)] string? RuntimeCode = null,
    [StringLength(64)] string? TargetTenantId = null,
    [StringLength(64)] string? MetricName = null,
    [Range(1, 168)] int Hours = 24);

/// <summary>
/// 仪表盘趋势点位
/// </summary>
/// <param name="RuntimeCode">运行时编码</param>
/// <param name="TargetTenantId">租户标识</param>
/// <param name="MetricName">指标名称</param>
/// <param name="DimensionKey">维度键</param>
/// <param name="BucketUtc">时间桶起点（UTC）</param>
/// <param name="SampleCount">采样次数</param>
/// <param name="LatestValue">最新值</param>
/// <param name="MinValue">最小值</param>
/// <param name="MaxValue">最大值</param>
/// <param name="DeltaValue">增量值</param>
public sealed record MgMetricPointResponse(
    string RuntimeCode,
    string TargetTenantId,
    string MetricName,
    string DimensionKey,
    DateTimeOffset BucketUtc,
    int SampleCount,
    double LatestValue,
    double MinValue,
    double MaxValue,
    double DeltaValue);

/// <summary>
/// 仪表盘趋势响应
/// </summary>
/// <param name="Coverage">数据覆盖度</param>
/// <param name="SampledAtUtc">查询时间（UTC）</param>
/// <param name="Points">时间序列点位列表</param>
public sealed record MgDashboardTrendsResponse(
    string Coverage,
    DateTimeOffset SampledAtUtc,
    IReadOnlyList<MgMetricPointResponse> Points);

/// <summary>
/// 产出统计查询请求
/// </summary>
/// <param name="RuntimeCode">可选运行时编码</param>
/// <param name="RunId">可选指定 Run 标识</param>
/// <param name="TargetTenantId">可选目标租户</param>
public sealed record MgDashboardOutputStatsRequest(
    [StringLength(64)] string? RuntimeCode = null,
    [StringLength(128)] string? RunId = null,
    [StringLength(64)] string? TargetTenantId = null);

/// <summary>
/// 产出统计响应
/// </summary>
/// <param name="RuntimeCode">目标运行时编码</param>
/// <param name="Coverage">数据覆盖度</param>
/// <param name="SampledAtUtc">采样时间（UTC）</param>
/// <param name="Summary">运行时产出统计 JSON 载荷</param>
/// <param name="ErrorMessage">失败或不可达诊断</param>
public sealed record MgDashboardOutputStatsResponse(
    string RuntimeCode,
    string Coverage,
    DateTimeOffset SampledAtUtc,
    JsonElement? Summary,
    string? ErrorMessage);

/// <summary>
/// 运行时覆盖度单项详情
/// </summary>
/// <param name="RuntimeCode">运行时编码</param>
/// <param name="Name">显示名称</param>
/// <param name="BaseUrl">基础地址</param>
/// <param name="IsEnabled">是否启用</param>
/// <param name="Coverage">覆盖度</param>
/// <param name="LastHealthState">健康状态</param>
/// <param name="DbEngine">数据库引擎</param>
/// <param name="SchemaVersion">架构版本</param>
/// <param name="LatencyMs">本次探测耗时</param>
/// <param name="LastTestedAtUtc">最近测试时间</param>
/// <param name="ErrorMessage">失败原因</param>
public sealed record MgRuntimeCoverageItem(
    string RuntimeCode,
    string Name,
    string BaseUrl,
    bool IsEnabled,
    string Coverage,
    string LastHealthState,
    string? DbEngine,
    string? SchemaVersion,
    long LatencyMs,
    DateTimeOffset? LastTestedAtUtc,
    string? ErrorMessage);

/// <summary>
/// 控制平面覆盖度响应
/// </summary>
/// <remarks>
/// 业务目标总量未配置时，该接口返回运行时健康覆盖度（<c>coverageMode = "runtime-health"</c>）
/// </remarks>
/// <param name="Coverage">整体覆盖度</param>
/// <param name="SampledAtUtc">采样时间（UTC）</param>
/// <param name="Items">各运行时覆盖度列表</param>
/// <param name="CoverageMode">覆盖度语义模式（runtime-health）</param>
public sealed record MgDashboardCoverageResponse(
    string Coverage,
    DateTimeOffset SampledAtUtc,
    IReadOnlyList<MgRuntimeCoverageItem> Items,
    string CoverageMode = "runtime-health");
