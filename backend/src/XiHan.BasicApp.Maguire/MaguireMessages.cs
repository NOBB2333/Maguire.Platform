// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Localization.Abstractions.Messages;

namespace XiHan.BasicApp.Maguire;

/// <summary>
/// Maguire 模块的消息键目录
/// </summary>
/// <remarks>
/// 全部错误文案键对应嵌入的 10 个区域 JSON 文件，操作标题与权限文案按约定键同步生成
/// </remarks>
public static class MaguireMessages
{
    /// <summary>
    /// 消息目录名
    /// </summary>
    public const string CatalogName = "basicapp.maguire";

    /// <summary>
    /// 运行时连接不存在
    /// </summary>
    public const string RuntimeNotFound = "maguire.runtime.not_found";

    /// <summary>
    /// 数据源不存在
    /// </summary>
    public const string DataSourceNotFound = "maguire.datasource.not_found";

    /// <summary>
    /// 爬虫包不存在
    /// </summary>
    public const string PackageNotFound = "maguire.package.not_found";

    /// <summary>
    /// 服务绑定不存在
    /// </summary>
    public const string ServiceBindingNotFound = "maguire.service.not_found";

    /// <summary>
    /// 客户不存在
    /// </summary>
    public const string ClientNotFound = "maguire.client.not_found";

    /// <summary>
    /// 应用不存在
    /// </summary>
    public const string ApplicationNotFound = "maguire.app.not_found";

    /// <summary>
    /// API 密钥不存在
    /// </summary>
    public const string ApiKeyNotFound = "maguire.apikey.not_found";

    /// <summary>
    /// 告警规则不存在
    /// </summary>
    public const string AlertRuleNotFound = "maguire.alert_rule.not_found";

    /// <summary>
    /// 告警事件不存在
    /// </summary>
    public const string AlertIncidentNotFound = "maguire.alert_incident.not_found";

    /// <summary>
    /// 调用记录不存在
    /// </summary>
    public const string CallLogNotFound = "maguire.call_log.not_found";

    /// <summary>
    /// 通知发送通道不存在
    /// </summary>
    public const string NotificationChannelNotFound = "maguire.notification_channel.not_found";

    /// <summary>
    /// 运行时编码已存在
    /// </summary>
    public const string RuntimeCodeTaken = "maguire.runtime.code_taken";

    /// <summary>
    /// 数据源编码已存在
    /// </summary>
    public const string DataSourceCodeTaken = "maguire.datasource.code_taken";

    /// <summary>
    /// 爬虫包版本已存在
    /// </summary>
    public const string PackageVersionTaken = "maguire.package.version_taken";

    /// <summary>
    /// 服务端点版本已存在
    /// </summary>
    public const string ServiceBindingTaken = "maguire.service.version_taken";

    /// <summary>
    /// 客户编码已存在
    /// </summary>
    public const string ClientCodeTaken = "maguire.client.code_taken";

    /// <summary>
    /// 应用编码已存在
    /// </summary>
    public const string AppCodeTaken = "maguire.app.code_taken";

    /// <summary>
    /// API 密钥已吊销
    /// </summary>
    public const string ApiKeyRevoked = "maguire.apikey.revoked";

    /// <summary>
    /// 告警规则名称已存在
    /// </summary>
    public const string AlertRuleNameTaken = "maguire.alert_rule.name_taken";

    /// <summary>
    /// 告警事件状态非法
    /// </summary>
    public const string AlertIncidentStateInvalid = "maguire.alert_incident.state_invalid";

    /// <summary>
    /// 通知发送通道名称已存在
    /// </summary>
    public const string NotificationChannelNameTaken = "maguire.notification_channel.name_taken";

    /// <summary>
    /// 运行时地址不合法
    /// </summary>
    public const string RuntimeUrlInvalid = "maguire.runtime.url_invalid";

    /// <summary>
    /// 客户载荷含禁止字段
    /// </summary>
    public const string ForbiddenCustomerField = "maguire.sandbox.forbidden_field";

    /// <summary>
    /// JSON 字段格式不合法
    /// </summary>
    public const string JsonInvalid = "maguire.validation.json_invalid";

    /// <summary>
    /// 参数取值不合法
    /// </summary>
    public const string ArgumentInvalid = "maguire.validation.argument_invalid";

    /// <summary>
    /// 不支持的筛选条件
    /// </summary>
    public const string FilterUnsupported = "maguire.query.filter_unsupported";

    /// <summary>
    /// 不支持的排序字段
    /// </summary>
    public const string SortUnsupported = "maguire.query.sort_unsupported";

    /// <summary>
    /// 服务绑定已停用
    /// </summary>
    public const string ServiceDisabled = "maguire.service.disabled";

    /// <summary>
    /// 运行时已停用
    /// </summary>
    public const string RuntimeDisabled = "maguire.runtime.disabled";

    /// <summary>
    /// 运行时不可达
    /// </summary>
    public const string RuntimeUnreachable = "maguire.runtime.unreachable";

    /// <summary>
    /// 运行时返回失败状态码
    /// </summary>
    public const string RuntimeRequestFailed = "maguire.runtime.request_failed";

    /// <summary>
    /// 运行时返回失败状态码并附带详情
    /// </summary>
    public const string RuntimeRequestFailedWithDetail = "maguire.runtime.request_failed_detail";

    /// <summary>
    /// 运行时凭据无法解密
    /// </summary>
    public const string CredentialUnreadable = "maguire.runtime.credential_unreadable";

    /// <summary>
    /// 后台任务「告警规则评估」的标题
    /// </summary>
    public const string AlertsEvaluatorJobTitle = "jobs.maguire.alerts.evaluator.title";

    /// <summary>
    /// 后台任务「告警规则评估」的说明
    /// </summary>
    public const string AlertsEvaluatorJobDescription = "jobs.maguire.alerts.evaluator.description";

    /// <summary>
    /// 后台任务「指标采样」的标题
    /// </summary>
    public const string MetricsSamplerJobTitle = "jobs.maguire.metrics.sampler.title";

    /// <summary>
    /// 后台任务「指标采样」的说明
    /// </summary>
    public const string MetricsSamplerJobDescription = "jobs.maguire.metrics.sampler.description";

    /// <summary>
    /// 操作 <c>mg-alerts.channels</c> 的说明
    /// </summary>
    public const string AlertChannelsDescription = "mg_alerts.channels.description";

    /// <summary>
    /// 操作 <c>mg-alerts.create-channel</c> 的说明
    /// </summary>
    public const string CreateAlertChannelDescription = "mg_alerts.create_channel.description";

    /// <summary>
    /// 操作 <c>mg-alerts.update-channel</c> 的说明
    /// </summary>
    public const string UpdateAlertChannelDescription = "mg_alerts.update_channel.description";

    /// <summary>
    /// 操作 <c>mg-alerts.delete-channel</c> 的说明
    /// </summary>
    public const string DeleteAlertChannelDescription = "mg_alerts.delete_channel.description";

    /// <summary>
    /// 操作 <c>mg-alerts.test-channel</c> 的说明
    /// </summary>
    public const string TestAlertChannelDescription = "mg_alerts.test_channel.description";

    /// <summary>
    /// 操作 <c>mg-cluster.rebalance</c> 的说明
    /// </summary>
    public const string ClusterRebalanceDescription = "mg_cluster.rebalance.description";

    /// <summary>
    /// 操作 <c>mg-runs.update-routing</c> 的说明
    /// </summary>
    public const string RunUpdateRoutingDescription = "mg_runs.update_routing.description";

    private static readonly Lazy<MessageCatalog> _catalog = new(static () => MessageCatalog.FromEmbeddedResources(CatalogName, typeof(MaguireMessages)));

    /// <summary>
    /// 本模块的消息目录（10 种区域文件）
    /// </summary>
    public static MessageCatalog Catalog => _catalog.Value;
}
