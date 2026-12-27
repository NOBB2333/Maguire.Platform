// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.BasicApp.Maguire.Infrastructure;

/// <summary>
/// 调用质量与成功率统一口径计算器
/// </summary>
/// <remarks>
/// 总览、调用汇总与告警评估统一排除沙盒 <c>dry-run</c> 调用，并将 <c>succeeded</c>、<c>accepted</c> 与 <c>queued</c> 视为成功或已受理
/// </remarks>
public static class MaguireCallMetrics
{
    /// <summary>
    /// 判断业务状态是否为沙盒干跑
    /// </summary>
    /// <param name="businessStatus">业务状态文本</param>
    /// <returns>干跑状态返回真</returns>
    public static bool IsDryRun(string? businessStatus)
        => string.Equals(businessStatus, "dry-run", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 判断业务状态是否视为成功或已受理
    /// </summary>
    /// <param name="businessStatus">业务状态文本</param>
    /// <returns>成功或已受理返回真</returns>
    public static bool IsSucceededOrAccepted(string? businessStatus)
        => string.Equals(businessStatus, "succeeded", StringComparison.OrdinalIgnoreCase)
            || string.Equals(businessStatus, "accepted", StringComparison.OrdinalIgnoreCase)
            || string.Equals(businessStatus, "queued", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 判断业务状态是否为被拒绝请求
    /// </summary>
    /// <param name="businessStatus">业务状态文本</param>
    /// <returns>拒绝状态返回真</returns>
    public static bool IsRejected(string? businessStatus)
        => string.Equals(businessStatus, "rejected", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 按统一口径计算成功率百分比（0–100）
    /// </summary>
    /// <param name="statuses">原始调用的业务状态集合</param>
    /// <returns>排除干跑后的总条数、成功条数、拒绝条数、失败条数与成功率</returns>
    public static (int Total, int Succeeded, int Rejected, int Failed, double SuccessRate) Summarize(IEnumerable<string?> statuses)
    {
        ArgumentNullException.ThrowIfNull(statuses);
        var total = 0;
        var succeeded = 0;
        var rejected = 0;
        foreach (var status in statuses)
        {
            if (IsDryRun(status))
            {
                continue;
            }

            total++;
            if (IsSucceededOrAccepted(status))
            {
                succeeded++;
            }
            else if (IsRejected(status))
            {
                rejected++;
            }
        }

        var failed = total - succeeded - rejected;
        var successRate = total == 0 ? 100.0 : Math.Round(succeeded * 100.0 / total, 2);
        return (total, succeeded, rejected, failed, successRate);
    }
}
