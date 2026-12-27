// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using Microsoft.Extensions.Configuration;
using XiHan.Framework.Scheduling.Abstractions.Schedules;

namespace XiHan.BasicApp.Maguire;

/// <summary>
/// Maguire 模块配置选项
/// </summary>
/// <remarks>
/// 配置节 <c>BasicApp:Maguire</c>：包含运行时凭据加密密钥、HTTP 超时秒数与指标采样周期
/// </remarks>
public sealed record MaguireOptions
{
    /// <summary>
    /// 配置节名称
    /// </summary>
    public const string ConfigurationSection = "BasicApp:Maguire";

    /// <summary>
    /// 运行时凭据加密密钥配置键
    /// </summary>
    public const string CredentialKeyConfigPath = "BasicApp:Maguire:CredentialEncryptionKey";

    /// <summary>
    /// 凭据加密密钥（可选，生产环境通过环境变量配置）
    /// </summary>
    public string? CredentialEncryptionKey { get; init; }

    /// <summary>
    /// 运行时网关 HTTP 请求超时秒数
    /// </summary>
    public int RuntimeTimeoutSeconds { get; init; } = 15;

    /// <summary>
    /// 指标采样作业计划（缺省每分钟一次）
    /// </summary>
    public JobSchedule SamplerSchedule { get; init; } = JobSchedule.FromCron("* * * * *");

    /// <summary>
    /// 告警评估作业计划（缺省每分钟一次）
    /// </summary>
    public JobSchedule AlertEvaluatorSchedule { get; init; } = JobSchedule.FromCron("* * * * *");

    /// <summary>
    /// 从宿主配置读取选项
    /// </summary>
    /// <param name="configuration">应用配置</param>
    /// <returns>校验后的模块选项</returns>
    public static MaguireOptions FromConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection(ConfigurationSection);
        var options = new MaguireOptions
        {
            CredentialEncryptionKey = string.IsNullOrWhiteSpace(section["CredentialEncryptionKey"])
                ? null
                : section["CredentialEncryptionKey"]!.Trim(),
        };

        if (section["RuntimeTimeoutSeconds"] is { Length: > 0 } timeoutRaw)
        {
            if (!int.TryParse(timeoutRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds) || seconds is < 1 or > 120)
            {
                throw new ArgumentException($"'{ConfigurationSection}:RuntimeTimeoutSeconds' must be an integer between 1 and 120, but was '{timeoutRaw}'.");
            }

            options = options with { RuntimeTimeoutSeconds = seconds };
        }

        if (section["SamplerCron"] is { Length: > 0 } cron)
        {
            try
            {
                options = options with { SamplerSchedule = JobSchedule.FromCron(cron) };
            }
            catch (ArgumentException exception)
            {
                throw new ArgumentException($"'{ConfigurationSection}:SamplerCron' is not a valid cron expression: '{cron}'.", exception);
            }
        }

        if (section["AlertEvaluatorCron"] is { Length: > 0 } alertCron)
        {
            try
            {
                options = options with { AlertEvaluatorSchedule = JobSchedule.FromCron(alertCron) };
            }
            catch (ArgumentException exception)
            {
                throw new ArgumentException($"'{ConfigurationSection}:AlertEvaluatorCron' is not a valid cron expression: '{alertCron}'.", exception);
            }
        }

        return options;
    }
}
