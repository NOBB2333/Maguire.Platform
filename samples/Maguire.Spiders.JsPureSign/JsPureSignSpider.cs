using System.Text.Json.Serialization;
using Maguire.Sdk;

namespace Maguire.Spiders.JsPureSign;

/// <summary>
/// 场景 A：零构建纯 JS + 轻量环境桩签名挑战示例爬虫（<c>manifestVersion: 2</c>，依赖 <c>js.node.v1</c>）。
/// 直接把 <c>js/sign/env.js</c> 与 <c>js/sign/sign.js</c> 打进 <c>.spider</c>，无需 <c>npm</c> 或打包器。
/// </summary>
[Spider("js-pure-sign", DisplayName = "JS 纯算法签名示例")]
public sealed class JsPureSignSpider : Spider
{
    /// <summary>
    /// 批量扇出多条签名挑战任务，便于在「并发策略全景图」与「集群节点」中实时观察 Node 24+ 槽位与双 Worker 分发。
    /// </summary>
    [SpiderOperation("sign.tour", IsOpenApi = true, IsRetryable = true, Description = "批量扇出纯 JS 签名任务（默认 16 条 × 1.2s，便于观察实时槽位与全景图）")]
    public async ValueTask<JsPureSignTourSummaryDto> StartTourAsync(
        JsPureSignTourInput input,
        SpiderContext context,
        CancellationToken ct)
    {
        int count = Math.Clamp(input.Count <= 0 ? 16 : input.Count, 1, 50);
        int stepDelayMs = Math.Clamp(input.StepDelayMs < 0 ? 1200 : input.StepDelayMs, 0, 2500);
        string basePath = string.IsNullOrWhiteSpace(input.Path) ? "/api/v1/items" : input.Path.Trim();
        string batchKey = $"{DateTimeOffset.UtcNow:yyyyMMddHHmmss}-t{context.TaskId.Value}";

        for (int i = 1; i <= count; i++)
        {
            await context.EmitOperationAsync(
                "sign.verify",
                new JsPureSignInput(
                    Path: $"{basePath}/{i}",
                    TimestampMs: DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    Nonce: $"{batchKey}-{i:D2}",
                    Params: new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["page"] = i.ToString(),
                        ["sort"] = "price_asc",
                        ["keyword"] = "laptop",
                    },
                    DelayMs: stepDelayMs),
                businessKey: $"js-pure-sign:tour:{batchKey}:{i:D2}",
                cancellationToken: ct).ConfigureAwait(false);
        }

        JsPureSignTourSummaryDto summary = new(
            BatchKey: batchKey,
            TaskCount: count,
            StepDelayMs: stepDelayMs,
            EstimatedSeconds: (int)Math.Ceiling(count * stepDelayMs / 1000.0),
            StartedAtUtc: DateTimeOffset.UtcNow);
        await context.EmitResultAsync(summary, businessKey: $"js-pure-sign:batch:{batchKey}", cancellationToken: ct).ConfigureAwait(false);
        return summary;
    }

    /// <summary>
    /// 调用隔离 Node.js 子进程执行签名算法并校验输出结构。
    /// </summary>
    [SpiderOperation("sign.verify", IsOpenApi = true, IsRetryable = true, Description = "执行零构建纯 JS 多轮 HMAC 签名挑战并输出签名凭据")]
    public async ValueTask<JsPureSignResultDto> VerifyAsync(
        JsPureSignInput input,
        SpiderContext context,
        CancellationToken ct)
    {
        string path = string.IsNullOrWhiteSpace(input.Path) ? "/api/v1/items" : input.Path.Trim();
        long ts = input.TimestampMs > 0 ? input.TimestampMs : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        string nonce = string.IsNullOrWhiteSpace(input.Nonce) ? Guid.NewGuid().ToString("N")[..8] : input.Nonce.Trim();
        int delayMs = Math.Clamp(input.DelayMs, 0, 2500);
        Dictionary<string, string> query = input.Params ?? new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["page"] = "1",
            ["sort"] = "price_asc",
            ["keyword"] = "laptop",
        };

        JsSignPayload signed = await context.Js.EvaluateAsync<JsSignPayload>(
            "sign",
            new
            {
                path,
                timestampMs = ts,
                nonce,
                delayMs,
                @params = query,
            },
            ct).ConfigureAwait(false);

        JsPureSignResultDto record = new(
            Path: signed.Path,
            TimestampMs: signed.TimestampMs,
            Nonce: signed.Nonce,
            CanonicalQuery: signed.CanonicalQuery,
            EnvDigest: signed.EnvDigest,
            Signature: signed.Signature,
            Token: signed.Token,
            SandboxProfiles: string.Join(",", context.Js.SupportedProfiles),
            VerifiedAtUtc: DateTimeOffset.UtcNow);

        await context.EmitResultAsync(
            record,
            businessKey: $"js-pure-sign:{signed.EnvDigest}:{signed.TimestampMs}:{signed.Nonce}",
            cancellationToken: ct).ConfigureAwait(false);
        return record;
    }
}

/// <summary>
/// 批量签名巡检输入参数。
/// </summary>
public sealed record JsPureSignTourInput(
    [property: JsonPropertyName("count")] int Count = 16,
    [property: JsonPropertyName("stepDelayMs")] int StepDelayMs = 1200,
    [property: JsonPropertyName("path")] string? Path = null);

/// <summary>
/// 批量签名巡检汇总记录。
/// </summary>
public sealed record JsPureSignTourSummaryDto(
    string BatchKey,
    int TaskCount,
    int StepDelayMs,
    int EstimatedSeconds,
    DateTimeOffset StartedAtUtc);

/// <summary>
/// 签名挑战输入参数。
/// </summary>
public sealed record JsPureSignInput(
    [property: JsonPropertyName("path")] string? Path = null,
    [property: JsonPropertyName("timestampMs")] long TimestampMs = 0,
    [property: JsonPropertyName("nonce")] string? Nonce = null,
    [property: JsonPropertyName("params")] Dictionary<string, string>? Params = null,
    [property: JsonPropertyName("delayMs")] int DelayMs = 0);

/// <summary>
/// Node.js 脚本返回的签名载荷。
/// </summary>
public sealed record JsSignPayload(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("timestampMs")] long TimestampMs,
    [property: JsonPropertyName("nonce")] string Nonce,
    [property: JsonPropertyName("canonicalQuery")] string CanonicalQuery,
    [property: JsonPropertyName("envDigest")] string EnvDigest,
    [property: JsonPropertyName("signature")] string Signature,
    [property: JsonPropertyName("token")] string Token);

/// <summary>
/// 入库结果记录。
/// </summary>
public sealed record JsPureSignResultDto(
    string Path,
    long TimestampMs,
    string Nonce,
    string CanonicalQuery,
    string EnvDigest,
    string Signature,
    string Token,
    string SandboxProfiles,
    DateTimeOffset VerifiedAtUtc);
