// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.BasicApp.Contracts.Pages;

namespace XiHan.BasicApp.Maguire;

/// <summary>
/// Maguire 模块的页面登记
/// </summary>
/// <remarks>
/// 16 个页面保留原 URL，按「工作台 / 数据采集 / 开放服务 / 系统运维」四个业务平面组织
/// </remarks>
public static class MaguirePages
{
    /// <summary>
    /// 采集总览页
    /// </summary>
    public static PageDescriptor Overview { get; } = new("maguire.overview", "/maguire/overview", "maguire.overview.title", "lucide:layout-dashboard", 100, MaguirePermissions.DashboardRead, directory: MenuDirectories.MaguireWorkspace);

    /// <summary>
    /// 爬虫目录页
    /// </summary>
    public static PageDescriptor Spiders { get; } = new("maguire.spiders", "/maguire/spiders", "maguire.spiders.title", "lucide:bug", 110, MaguirePermissions.SpidersRead, directory: MenuDirectories.MaguireControl);

    /// <summary>
    /// 爬虫包管理页
    /// </summary>
    public static PageDescriptor Packages { get; } = new("maguire.packages", "/maguire/packages", "maguire.packages.title", "lucide:package", 120, MaguirePermissions.PackagesRead, directory: MenuDirectories.MaguireControl);

    /// <summary>
    /// 调度计划页
    /// </summary>
    public static PageDescriptor Plans { get; } = new("maguire.plans", "/maguire/plans", "maguire.plans.title", "lucide:calendar-clock", 130, MaguirePermissions.PlansRead, directory: MenuDirectories.MaguireControl);

    /// <summary>
    /// 运行监控页
    /// </summary>
    public static PageDescriptor Runs { get; } = new("maguire.runs", "/maguire/runs", "maguire.runs.title", "lucide:play-circle", 140, MaguirePermissions.RunsRead, directory: MenuDirectories.MaguireControl);

    /// <summary>
    /// 故障与重放页
    /// </summary>
    public static PageDescriptor Failures { get; } = new("maguire.failures", "/maguire/failures", "maguire.failures.title", "lucide:alert-triangle", 150, MaguirePermissions.FailuresRead, directory: MenuDirectories.MaguireControl);

    /// <summary>
    /// 数据源策略页
    /// </summary>
    public static PageDescriptor Datasources { get; } = new("maguire.datasources", "/maguire/datasources", "maguire.datasources.title", "lucide:database", 160, MaguirePermissions.DatasourcesRead, directory: MenuDirectories.MaguireControl);

    /// <summary>
    /// 采集结果页
    /// </summary>
    public static PageDescriptor Results { get; } = new("maguire.results", "/maguire/results", "maguire.results.title", "lucide:table-2", 170, MaguirePermissions.ResultsRead, directory: MenuDirectories.MaguireControl);

    /// <summary>
    /// 开放数据服务页
    /// </summary>
    public static PageDescriptor Services { get; } = new("maguire.services", "/maguire/services", "maguire.services.title", "lucide:plug-zap", 200, MaguirePermissions.ServicesRead, directory: MenuDirectories.MaguireDataApi);

    /// <summary>
    /// 客户与密钥页
    /// </summary>
    public static PageDescriptor Clients { get; } = new("maguire.clients", "/maguire/clients", "maguire.clients.title", "lucide:key-round", 210, MaguirePermissions.ClientsRead, directory: MenuDirectories.MaguireDataApi);

    /// <summary>
    /// 调用审计与对账页
    /// </summary>
    public static PageDescriptor Calls { get; } = new("maguire.calls", "/maguire/calls", "maguire.calls.title", "lucide:activity", 220, MaguirePermissions.CallsRead, directory: MenuDirectories.MaguireDataApi);

    /// <summary>
    /// 交付与订阅页
    /// </summary>
    public static PageDescriptor Deliveries { get; } = new("maguire.deliveries", "/maguire/deliveries", "maguire.deliveries.title", "lucide:send", 230, MaguirePermissions.DeliveriesRead, directory: MenuDirectories.MaguireDataApi);

    /// <summary>
    /// 运行时连接页
    /// </summary>
    public static PageDescriptor Runtimes { get; } = new("maguire.runtimes", "/maguire/runtimes", "maguire.runtimes.title", "lucide:server", 300, MaguirePermissions.RuntimesRead, directory: MenuDirectories.MaguireOps);

    /// <summary>
    /// 集群拓扑页
    /// </summary>
    public static PageDescriptor Cluster { get; } = new("maguire.cluster", "/maguire/cluster", "maguire.cluster.title", "lucide:network", 310, MaguirePermissions.ClusterRead, directory: MenuDirectories.MaguireOps);

    /// <summary>
    /// 资源治理页
    /// </summary>
    public static PageDescriptor Resources { get; } = new("maguire.resources", "/maguire/resources", "maguire.resources.title", "lucide:gauge", 320, MaguirePermissions.ResourcesRead, directory: MenuDirectories.MaguireOps);

    /// <summary>
    /// 告警中心页
    /// </summary>
    public static PageDescriptor Alerts { get; } = new("maguire.alerts", "/maguire/alerts", "maguire.alerts.title", "lucide:bell-ring", 330, MaguirePermissions.AlertsRead, directory: MenuDirectories.MaguireOps);

    /// <summary>
    /// 全部顶层页面
    /// </summary>
    public static IReadOnlyList<PageDescriptor> All { get; } =
    [
        Overview,
        Spiders,
        Packages,
        Runs,
        Plans,
        Failures,
        Cluster,
        Resources,
        Datasources,
        Results,
        Deliveries,
        Services,
        Clients,
        Calls,
        Alerts,
        Runtimes,
    ];
}
