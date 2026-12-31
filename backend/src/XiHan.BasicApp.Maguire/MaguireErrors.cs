// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.BasicApp.Maguire;

/// <summary>
/// Maguire 模块的错误码定义
/// </summary>
/// <remarks>
/// 格式为 <c>MAGUIRE_&lt;KIND&gt;_&lt;NNN&gt;</c>，供后端失败结果与前端精准识别
/// </remarks>
public static class MaguireErrors
{
    /// <summary>
    /// 运行时连接不存在
    /// </summary>
    public const string RuntimeNotFound = "MAGUIRE_NOTFOUND_001";

    /// <summary>
    /// 数据源不存在
    /// </summary>
    public const string DataSourceNotFound = "MAGUIRE_NOTFOUND_002";

    /// <summary>
    /// 爬虫包版本不存在
    /// </summary>
    public const string PackageNotFound = "MAGUIRE_NOTFOUND_003";

    /// <summary>
    /// 服务绑定不存在
    /// </summary>
    public const string ServiceBindingNotFound = "MAGUIRE_NOTFOUND_004";

    /// <summary>
    /// 客户不存在
    /// </summary>
    public const string ClientNotFound = "MAGUIRE_NOTFOUND_005";

    /// <summary>
    /// 应用不存在
    /// </summary>
    public const string ApplicationNotFound = "MAGUIRE_NOTFOUND_006";

    /// <summary>
    /// API 密钥不存在
    /// </summary>
    public const string ApiKeyNotFound = "MAGUIRE_NOTFOUND_007";

    /// <summary>
    /// 告警规则不存在
    /// </summary>
    public const string AlertRuleNotFound = "MAGUIRE_NOTFOUND_008";

    /// <summary>
    /// 告警事件不存在
    /// </summary>
    public const string AlertIncidentNotFound = "MAGUIRE_NOTFOUND_009";

    /// <summary>
    /// 调用记录不存在
    /// </summary>
    public const string CallLogNotFound = "MAGUIRE_NOTFOUND_010";

    /// <summary>
    /// 通知发送通道不存在
    /// </summary>
    public const string NotificationChannelNotFound = "MAGUIRE_NOTFOUND_011";

    /// <summary>
    /// 运行时编码已存在
    /// </summary>
    public const string RuntimeCodeTaken = "MAGUIRE_CONFLICT_001";

    /// <summary>
    /// 数据源编码在目标运行时下已存在
    /// </summary>
    public const string DataSourceCodeTaken = "MAGUIRE_CONFLICT_002";

    /// <summary>
    /// 爬虫包版本在目标运行时下已存在
    /// </summary>
    public const string PackageVersionTaken = "MAGUIRE_CONFLICT_003";

    /// <summary>
    /// 服务端点版本已存在
    /// </summary>
    public const string ServiceBindingTaken = "MAGUIRE_CONFLICT_004";

    /// <summary>
    /// 客户编码已存在
    /// </summary>
    public const string ClientCodeTaken = "MAGUIRE_CONFLICT_005";

    /// <summary>
    /// 应用编码在客户下已存在
    /// </summary>
    public const string AppCodeTaken = "MAGUIRE_CONFLICT_006";

    /// <summary>
    /// API 密钥已吊销，不能重复吊销或轮换
    /// </summary>
    public const string ApiKeyRevoked = "MAGUIRE_CONFLICT_007";

    /// <summary>
    /// 告警规则名称在目标运行时下已存在
    /// </summary>
    public const string AlertRuleNameTaken = "MAGUIRE_CONFLICT_008";

    /// <summary>
    /// 告警事件状态不允许当前流转
    /// </summary>
    public const string AlertIncidentStateInvalid = "MAGUIRE_CONFLICT_009";

    /// <summary>
    /// 通知发送通道名称已存在
    /// </summary>
    public const string NotificationChannelNameTaken = "MAGUIRE_CONFLICT_010";

    /// <summary>
    /// 运行时地址不合法或被安全策略拒绝
    /// </summary>
    public const string RuntimeUrlInvalid = "MAGUIRE_VALIDATION_001";

    /// <summary>
    /// 客户请求载荷包含禁止传递的控制平面字段
    /// </summary>
    public const string ForbiddenCustomerField = "MAGUIRE_VALIDATION_002";

    /// <summary>
    /// JSON 字段格式不合法
    /// </summary>
    public const string JsonInvalid = "MAGUIRE_VALIDATION_003";

    /// <summary>
    /// 参数取值超出支持范围
    /// </summary>
    public const string ArgumentInvalid = "MAGUIRE_VALIDATION_004";

    /// <summary>
    /// 列表筛选或排序字段不受支持
    /// </summary>
    public const string QueryUnsupported = "MAGUIRE_VALIDATION_005";

    /// <summary>
    /// 服务绑定已停用，禁止调用
    /// </summary>
    public const string ServiceDisabled = "MAGUIRE_DENIED_001";

    /// <summary>
    /// 运行时已停用
    /// </summary>
    public const string RuntimeDisabled = "MAGUIRE_UNAVAILABLE_001";

    /// <summary>
    /// 无法连接 Maguire 运行时
    /// </summary>
    public const string RuntimeUnreachable = "MAGUIRE_UNAVAILABLE_002";

    /// <summary>
    /// Maguire 运行时返回错误响应
    /// </summary>
    public const string RuntimeRequestFailed = "MAGUIRE_UNAVAILABLE_003";

    /// <summary>
    /// 运行时凭据解密失败
    /// </summary>
    public const string CredentialUnreadable = "MAGUIRE_UNAVAILABLE_004";
}
