// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.BasicApp.Contracts.Security;

namespace XiHan.BasicApp.Maguire;

/// <summary>
/// Maguire 模块的权限码定义
/// </summary>
/// <remarks>
/// 覆盖 17 个控制平面与数据开放服务资源，读权限不进操作审计，管理写权限均标记审计
/// </remarks>
public static class MaguirePermissions
{
    /// <summary>
    /// 查看运行时连接
    /// </summary>
    public const string RuntimesRead = "maguire.mg-runtimes.read";

    /// <summary>
    /// 管理运行时连接
    /// </summary>
    public const string RuntimesManage = "maguire.mg-runtimes.manage";

    /// <summary>
    /// 查看采集总览与指标
    /// </summary>
    public const string DashboardRead = "maguire.mg-dashboard.read";

    /// <summary>
    /// 查看爬虫目录与操作定义
    /// </summary>
    public const string SpidersRead = "maguire.mg-spiders.read";

    /// <summary>
    /// 查看爬虫包与集群矩阵
    /// </summary>
    public const string PackagesRead = "maguire.mg-packages.read";

    /// <summary>
    /// 管理爬虫包生命周期
    /// </summary>
    public const string PackagesManage = "maguire.mg-packages.manage";

    /// <summary>
    /// 查看采集运行记录
    /// </summary>
    public const string RunsRead = "maguire.mg-runs.read";

    /// <summary>
    /// 控制采集运行与提交任务
    /// </summary>
    public const string RunsManage = "maguire.mg-runs.manage";

    /// <summary>
    /// 查看触发计划与执行记录
    /// </summary>
    public const string PlansRead = "maguire.mg-plans.read";

    /// <summary>
    /// 管理触发计划与手动触发
    /// </summary>
    public const string PlansManage = "maguire.mg-plans.manage";

    /// <summary>
    /// 查看失败任务与尝试历史
    /// </summary>
    public const string FailuresRead = "maguire.mg-failures.read";

    /// <summary>
    /// 预览与执行失败重放
    /// </summary>
    public const string FailuresManage = "maguire.mg-failures.manage";

    /// <summary>
    /// 查看集群节点与分区拓扑
    /// </summary>
    public const string ClusterRead = "maguire.mg-cluster.read";

    /// <summary>
    /// 预览与排空集群节点
    /// </summary>
    public const string ClusterManage = "maguire.mg-cluster.manage";

    /// <summary>
    /// 查看资源快照与阻塞诊断
    /// </summary>
    public const string ResourcesRead = "maguire.mg-resources.read";

    /// <summary>
    /// 调整运行时资源策略
    /// </summary>
    public const string ResourcesManage = "maguire.mg-resources.manage";

    /// <summary>
    /// 查看数据源与白名单策略
    /// </summary>
    public const string DatasourcesRead = "maguire.mg-datasources.read";

    /// <summary>
    /// 管理数据源与白名单策略
    /// </summary>
    public const string DatasourcesManage = "maguire.mg-datasources.manage";

    /// <summary>
    /// 查看采集结果与资产引用
    /// </summary>
    public const string ResultsRead = "maguire.mg-results.read";

    /// <summary>
    /// 查看 HTTP 抓包与请求追踪
    /// </summary>
    public const string TracesRead = "maguire.mg-traces.read";

    /// <summary>
    /// 查看订阅与发件箱投递
    /// </summary>
    public const string DeliveriesRead = "maguire.mg-deliveries.read";

    /// <summary>
    /// 管理订阅与重放发件箱
    /// </summary>
    public const string DeliveriesManage = "maguire.mg-deliveries.manage";

    /// <summary>
    /// 查看开放数据服务绑定
    /// </summary>
    public const string ServicesRead = "maguire.mg-services.read";

    /// <summary>
    /// 管理开放数据服务与沙盒试跑
    /// </summary>
    public const string ServicesManage = "maguire.mg-services.manage";

    /// <summary>
    /// 查看开放接口客户、应用与授权
    /// </summary>
    public const string ClientsRead = "maguire.mg-clients.read";

    /// <summary>
    /// 管理客户、应用、密钥与配额授权
    /// </summary>
    public const string ClientsManage = "maguire.mg-clients.manage";

    /// <summary>
    /// 查看调用日志、任务与对账台账
    /// </summary>
    public const string CallsRead = "maguire.mg-calls.read";

    /// <summary>
    /// 查看告警规则与告警事件
    /// </summary>
    public const string AlertsRead = "maguire.mg-alerts.read";

    /// <summary>
    /// 管理告警规则与处置事件
    /// </summary>
    public const string AlertsManage = "maguire.mg-alerts.manage";

    /// <summary>
    /// 全部权限描述列表
    /// </summary>
    public static IReadOnlyList<PermissionDescriptor> All { get; } =
    [
        new(RuntimesRead, "Read Maguire runtimes", PermissionScope.Both, description: "View configured Maguire runtime connections and probe states."),
        new(RuntimesManage, "Manage Maguire runtimes", PermissionScope.Both, audited: true, description: "Create, update, delete and test Maguire runtime connections."),
        new(DashboardRead, "Read Maguire dashboard", PermissionScope.Both, description: "View Maguire control plane overview, metric trends, output stats and coverage."),
        new(SpidersRead, "Read spiders", PermissionScope.Both, description: "List spiders and inspect spider operation contracts from Maguire runtimes."),
        new(PackagesRead, "Read spider packages", PermissionScope.Both, description: "View registered spider packages and cluster plugin deployment matrix."),
        new(PackagesManage, "Manage spider packages", PermissionScope.Both, audited: true, description: "Register, activate, drain and unload spider package versions."),
        new(RunsRead, "Read runs", PermissionScope.Both, description: "Inspect Maguire crawl runs, progress, tasks and wait-age histograms."),
        new(RunsManage, "Manage runs", PermissionScope.Both, audited: true, description: "Create, append, pause, resume, cancel and rerun Maguire crawl runs."),
        new(PlansRead, "Read trigger plans", PermissionScope.Both, description: "List scheduled trigger plans and view plan execution histories."),
        new(PlansManage, "Manage trigger plans", PermissionScope.Both, audited: true, description: "Create, update, delete and trigger scheduled Maguire plans."),
        new(FailuresRead, "Read failures", PermissionScope.Both, description: "Inspect failed tasks and per-task execution attempts."),
        new(FailuresManage, "Replay failures", PermissionScope.Both, audited: true, description: "Preview and execute failure replays for failed Maguire tasks."),
        new(ClusterRead, "Read cluster topology", PermissionScope.Both, description: "View Maguire workers, partition ownership and cluster topology."),
        new(ClusterManage, "Drain cluster workers", PermissionScope.Both, audited: true, description: "Preview drain impact and drain Maguire cluster workers."),
        new(ResourcesRead, "Read runtime resources", PermissionScope.Both, description: "Inspect Maguire resource snapshots, quotas and stage blocking bottlenecks."),
        new(ResourcesManage, "Patch resource policies", PermissionScope.Both, audited: true, description: "Update Maguire runtime resource policy limits."),
        new(DatasourcesRead, "Read data sources", PermissionScope.Both, description: "View data source domain allowlists, secret references and concurrency limits."),
        new(DatasourcesManage, "Manage data sources", PermissionScope.Both, audited: true, description: "Create, update and delete Maguire data source policies."),
        new(ResultsRead, "Read crawl results", PermissionScope.Both, description: "Browse committed crawl results and sanitized asset references."),
        new(TracesRead, "Read HTTP traces", PermissionScope.Both, description: "Inspect recorded HTTP request and response exchanges for runs and tasks."),
        new(DeliveriesRead, "Read deliveries", PermissionScope.Both, description: "View delivery subscriptions and outbox delivery records."),
        new(DeliveriesManage, "Manage deliveries", PermissionScope.Both, audited: true, description: "Create or delete delivery subscriptions and replay outbox entries."),
        new(ServicesRead, "Read data services", PermissionScope.Both, description: "View OpenAPI service bindings and field projection definitions."),
        new(ServicesManage, "Manage data services", PermissionScope.Both, audited: true, description: "Create, update, delete data service bindings and execute sandbox trials."),
        new(ClientsRead, "Read API clients", PermissionScope.Both, description: "View API clients, applications, key metadata and service grants."),
        new(ClientsManage, "Manage API clients", PermissionScope.Both, audited: true, description: "Manage API clients, applications, API key lifecycle and quota grants."),
        new(CallsRead, "Read API call logs", PermissionScope.Both, description: "Inspect API call logs, six-stage timelines, async jobs and quota reconciliation."),
        new(AlertsRead, "Read alerts", PermissionScope.Both, description: "View alert rules and active or historical alert incidents."),
        new(AlertsManage, "Manage alerts", PermissionScope.Both, audited: true, description: "Create, update, delete alert rules and acknowledge or resolve incidents."),
    ];
}
