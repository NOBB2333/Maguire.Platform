// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.BasicApp.Contracts.Pages;

namespace XiHan.BasicApp.Maguire;

/// <summary>
/// Maguire 模块的页面登记
/// </summary>
/// <remarks>
/// 13 个顶层页面：运行总览直接置于顶层，其余按「数据采集 / 开放服务 / 集群运维」三个业务平面组织：
/// 数据采集对齐行业标准心智（爬虫管理 / 运行与失败 / 定时计划 / 采集数据集），
/// 失败重放并入运行中心，域名与并发策略并入配额治理，保留全部后端操作与权限码复用
/// </remarks>
public static class MaguirePages
{
    /// <summary>
    /// 采集总览页
    /// </summary>
    public static PageDescriptor Overview { get; } = new("maguire.overview", "/maguire/overview", "maguire.overview.title", "lucide:layout-dashboard", 50, MaguirePermissions.DashboardRead, directory: null);

    /// <summary>
    /// 爬虫管理页（Spider 目录 + 制品包上传与台账）
    /// </summary>
    public static PageDescriptor Spiders { get; } = new("maguire.spiders", "/maguire/spiders", "maguire.spiders.title", "lucide:bug", 110, MaguirePermissions.SpidersRead, directory: MenuDirectories.MaguireControl);

    /// <summary>
    /// 运行与失败页（运行记录 + 抓包 + 失败任务与受控重放）
    /// </summary>
    public static PageDescriptor Runs { get; } = new("maguire.runs", "/maguire/runs", "maguire.runs.title", "lucide:play-circle", 120, MaguirePermissions.RunsRead, directory: MenuDirectories.MaguireControl);

    /// <summary>
    /// 定时计划页（独立 Cron 调度计划管理）
    /// </summary>
    public static PageDescriptor Plans { get; } = new("maguire.plans", "/maguire/plans", "maguire.plans.title", "lucide:calendar-clock", 125, MaguirePermissions.PlansRead, directory: MenuDirectories.MaguireControl);

    /// <summary>
    /// 采集数据集页
    /// </summary>
    public static PageDescriptor Results { get; } = new("maguire.results", "/maguire/results", "maguire.results.title", "lucide:table-2", 130, MaguirePermissions.ResultsRead, directory: MenuDirectories.MaguireControl);

    /// <summary>
    /// 发布 API 服务页
    /// </summary>
    public static PageDescriptor Services { get; } = new("maguire.services", "/maguire/services", "maguire.services.title", "lucide:plug-zap", 200, MaguirePermissions.ServicesRead, directory: MenuDirectories.MaguireDataApi);

    /// <summary>
    /// 商户与密钥授权页
    /// </summary>
    public static PageDescriptor Clients { get; } = new("maguire.clients", "/maguire/clients", "maguire.clients.title", "lucide:key-round", 210, MaguirePermissions.ClientsRead, directory: MenuDirectories.MaguireDataApi);

    /// <summary>
    /// 调用日志与对账页
    /// </summary>
    public static PageDescriptor Calls { get; } = new("maguire.calls", "/maguire/calls", "maguire.calls.title", "lucide:activity", 220, MaguirePermissions.CallsRead, directory: MenuDirectories.MaguireDataApi);

    /// <summary>
    /// 节点与集群页（节点遥测 + 分片拓扑 + Worker×制品版本矩阵）
    /// </summary>
    public static PageDescriptor Cluster { get; } = new("maguire.cluster", "/maguire/cluster", "maguire.cluster.title", "lucide:network", 300, MaguirePermissions.ClusterRead, directory: MenuDirectories.MaguireOps);

    /// <summary>
    /// 配额与域名策略页（并发负载与九维配额 + 域名限流与密钥策略）
    /// </summary>
    public static PageDescriptor Resources { get; } = new("maguire.resources", "/maguire/resources", "maguire.resources.title", "lucide:gauge", 310, MaguirePermissions.ResourcesRead, directory: MenuDirectories.MaguireOps);

    /// <summary>
    /// 事件与 Outbox 页
    /// </summary>
    public static PageDescriptor Deliveries { get; } = new("maguire.deliveries", "/maguire/deliveries", "maguire.deliveries.title", "lucide:send", 320, MaguirePermissions.DeliveriesRead, directory: MenuDirectories.MaguireOps);

    /// <summary>
    /// 告警中心页
    /// </summary>
    public static PageDescriptor Alerts { get; } = new("maguire.alerts", "/maguire/alerts", "maguire.alerts.title", "lucide:bell-ring", 330, MaguirePermissions.AlertsRead, directory: MenuDirectories.MaguireOps);

    /// <summary>
    /// 运行域设置页
    /// </summary>
    public static PageDescriptor Runtimes { get; } = new("maguire.runtimes", "/maguire/runtimes", "maguire.runtimes.title", "lucide:server", 340, MaguirePermissions.RuntimesRead, directory: MenuDirectories.MaguireOps);

    /// <summary>
    /// 全部顶层菜单页面
    /// </summary>
    public static IReadOnlyList<PageDescriptor> All { get; } =
    [
        Overview,
        Spiders,
        Runs,
        Plans,
        Results,
        Services,
        Clients,
        Calls,
        Cluster,
        Resources,
        Deliveries,
        Alerts,
        Runtimes,
    ];
}
