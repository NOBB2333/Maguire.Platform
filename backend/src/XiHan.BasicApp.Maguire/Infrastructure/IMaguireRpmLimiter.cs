// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.BasicApp.Maguire.Infrastructure;

/// <summary>
/// OpenAPI 授权级每分钟 RPM 限流器契约
/// </summary>
/// <remarks>
/// 必须实现严格的 UTC 固定分钟上限语义（同一 UTC 分钟内最多放行 <c>rpmLimit</c> 次），与数据库 <c>mg_quota_usage</c> 回落路径保持一致
/// </remarks>
public interface IMaguireRpmLimiter
{
    /// <summary>
    /// 尝试占用一次授权级 UTC 分钟桶额度
    /// </summary>
    /// <param name="grantId">授权主键</param>
    /// <param name="rpmLimit">每分钟最大请求数</param>
    /// <param name="nowUtc">当前 UTC 时间</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>是否放行与建议重试秒数</returns>
    ValueTask<(bool Allowed, int RetryAfterSeconds)> TryAcquireAsync(
        Guid grantId,
        int rpmLimit,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken);
}
