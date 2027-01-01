using System.Text.Json.Serialization;
using Maguire.Sdk;

namespace Maguire.Spiders.JsDomChallenge;

/// <summary>
/// 场景 B：预构建单文件（零 <c>node_modules</c>）DOM 原型链补环境挑战示例爬虫（<c>manifestVersion: 2</c>，依赖 <c>js.node.v1</c>）。
/// 开发机在 <c>js-src/</c> 执行 <c>npm run build</c> 生成 <c>js/challenge/bundle.cjs</c>，服务器上无需执行 <c>npm install</c>。
/// </summary>
[Spider("js-dom-challenge", DisplayName = "JS DOM 补环境挑战示例")]
public sealed class JsDomChallengeSpider : Spider
{
    /// <summary>
    /// 批量扇出多条 DOM 补环境自检任务，便于在「并发策略全景图」与「集群节点」中实时观察 Node 24+ 槽位消耗。
    /// </summary>
    [SpiderOperation("challenge.tour", IsOpenApi = true, IsRetryable = true, Description = "批量扇出 DOM 补环境自检任务（默认 16 条 × 1.2s，便于观察实时槽位与全景图）")]
    public async ValueTask<DomChallengeTourSummaryDto> StartTourAsync(
        DomChallengeTourInput input,
        SpiderContext context,
        CancellationToken ct)
    {
        int count = Math.Clamp(input.Count <= 0 ? 16 : input.Count, 1, 50);
        int stepDelayMs = Math.Clamp(input.StepDelayMs < 0 ? 1200 : input.StepDelayMs, 0, 2500);
        string batchKey = $"{DateTimeOffset.UtcNow:yyyyMMddHHmmss}-t{context.TaskId.Value}";

        for (int i = 1; i <= count; i++)
        {
            await context.EmitOperationAsync(
                "challenge.verify",
                new DomChallengeInput(
                    Nonce: $"{batchKey}-{i:D2}",
                    TimestampMs: DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    DelayMs: stepDelayMs),
                businessKey: $"js-dom-challenge:tour:{batchKey}:{i:D2}",
                cancellationToken: ct).ConfigureAwait(false);
        }

        DomChallengeTourSummaryDto summary = new(
            BatchKey: batchKey,
            TaskCount: count,
            StepDelayMs: stepDelayMs,
            EstimatedSeconds: (int)Math.Ceiling(count * stepDelayMs / 1000.0),
            StartedAtUtc: DateTimeOffset.UtcNow);
        await context.EmitResultAsync(summary, businessKey: $"js-dom-challenge:batch:{batchKey}", cancellationToken: ct).ConfigureAwait(false);
        return summary;
    }

    /// <summary>
    /// 在隔离 Node.js 子进程中运行 DOM 原型链、[native code] 与 Canvas 指纹桩自检并输出令牌。
    /// </summary>
    [SpiderOperation("challenge.verify", IsOpenApi = true, IsRetryable = true, Description = "执行 DOM 原型链与 [native code] 补环境自检挑战并生成令牌")]
    public async ValueTask<DomChallengeResultDto> VerifyAsync(
        DomChallengeInput input,
        SpiderContext context,
        CancellationToken ct)
    {
        string nonce = string.IsNullOrWhiteSpace(input.Nonce) ? Guid.NewGuid().ToString("N")[..10] : input.Nonce.Trim();
        long ts = input.TimestampMs > 0 ? input.TimestampMs : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        int delayMs = Math.Clamp(input.DelayMs, 0, 2500);

        DomChallengePayload output = await context.Js.EvaluateAsync<DomChallengePayload>(
            "challenge",
            new { nonce, timestampMs = ts, delayMs },
            ct).ConfigureAwait(false);

        DomChallengeResultDto record = new(
            Nonce: nonce,
            TimestampMs: ts,
            AllPassed: output.AllPassed,
            PassedCount: output.PassedCount,
            TotalChecks: output.TotalChecks,
            FailedChecks: string.Join(",", output.FailedChecks),
            FingerprintHash: output.FingerprintHash,
            ChallengeToken: output.ChallengeToken,
            VerifiedAtUtc: DateTimeOffset.UtcNow);

        await context.EmitResultAsync(
            record,
            businessKey: $"js-dom-challenge:{nonce}:{ts}",
            cancellationToken: ct).ConfigureAwait(false);
        return record;
    }
}

/// <summary>
/// 批量补环境自检输入参数。
/// </summary>
public sealed record DomChallengeTourInput(
    [property: JsonPropertyName("count")] int Count = 16,
    [property: JsonPropertyName("stepDelayMs")] int StepDelayMs = 1200);

/// <summary>
/// 批量补环境自检汇总记录。
/// </summary>
public sealed record DomChallengeTourSummaryDto(
    string BatchKey,
    int TaskCount,
    int StepDelayMs,
    int EstimatedSeconds,
    DateTimeOffset StartedAtUtc);

/// <summary>
/// 补环境挑战输入参数。
/// </summary>
public sealed record DomChallengeInput(
    [property: JsonPropertyName("nonce")] string? Nonce = null,
    [property: JsonPropertyName("timestampMs")] long TimestampMs = 0,
    [property: JsonPropertyName("delayMs")] int DelayMs = 0);

/// <summary>
/// Node.js 返回的补环境自检载荷。
/// </summary>
public sealed record DomChallengePayload(
    [property: JsonPropertyName("allPassed")] bool AllPassed,
    [property: JsonPropertyName("passedCount")] int PassedCount,
    [property: JsonPropertyName("totalChecks")] int TotalChecks,
    [property: JsonPropertyName("failedChecks")] string[] FailedChecks,
    [property: JsonPropertyName("fingerprintHash")] string FingerprintHash,
    [property: JsonPropertyName("challengeToken")] string ChallengeToken);

/// <summary>
/// 入库结果记录。
/// </summary>
public sealed record DomChallengeResultDto(
    string Nonce,
    long TimestampMs,
    bool AllPassed,
    int PassedCount,
    int TotalChecks,
    string FailedChecks,
    string FingerprintHash,
    string ChallengeToken,
    DateTimeOffset VerifiedAtUtc);
