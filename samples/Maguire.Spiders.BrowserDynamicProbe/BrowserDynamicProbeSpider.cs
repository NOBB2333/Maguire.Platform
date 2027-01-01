using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Maguire.Abstractions.Models;
using Maguire.Sdk;

namespace Maguire.Spiders.BrowserDynamicProbe;

/// <summary>
/// Playwright 动态页面渲染与关键 DOM 探针示例爬虫（<c>manifestVersion: 2</c>，依赖 <c>transport.playwright.v1</c>）。
/// 面向 SPA 或动态渲染站点，验证渲染后文本长度、脚本与核心标签完整性，并输出健康探针结果。
/// </summary>
[Spider("browser-dynamic-probe", DisplayName = "动态页面渲染探针")]
public sealed partial class BrowserDynamicProbeSpider : Spider
{
    private static readonly string[] _defaultTargets =
    [
        "https://example.com/",
        "https://httpbin.org/html",
    ];

    /// <summary>
    /// 批量扇出多个动态页面渲染探针任务，用于并行验证浏览器上下文隔离与资源槽位。
    /// </summary>
    [SpiderOperation("probe.batch", IsOpenApi = true, IsRetryable = true, Description = "批量扇出动态页面 Playwright 渲染探针任务")]
    public async ValueTask<DynamicProbeBatchDto> StartBatchAsync(
        DynamicProbeBatchInput input,
        SpiderContext context,
        CancellationToken ct)
    {
        IReadOnlyList<string> urls = input.Urls is { Count: > 0 }
            ? input.Urls.Where(static u => !string.IsNullOrWhiteSpace(u)).Select(static u => u.Trim()).ToArray()
            : _defaultTargets;
        if (urls.Count == 0)
        {
            urls = _defaultTargets;
        }

        string keyword = string.IsNullOrWhiteSpace(input.ExpectedKeyword) ? "Example" : input.ExpectedKeyword.Trim();
        string batchKey = $"{DateTimeOffset.UtcNow:yyyyMMddHHmmss}-t{context.TaskId.Value}";

        for (int i = 0; i < urls.Count; i++)
        {
            await context.EmitOperationAsync(
                "probe.page",
                new DynamicProbeInput(urls[i], keyword),
                businessKey: $"browser-dynamic-probe:batch:{batchKey}:{i + 1:D2}",
                retryPolicy: new RetryPolicy(1, TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(2)),
                cancellationToken: ct).ConfigureAwait(false);
        }

        DynamicProbeBatchDto summary = new(
            BatchKey: batchKey,
            TargetCount: urls.Count,
            ExpectedKeyword: keyword,
            StartedAtUtc: DateTimeOffset.UtcNow);
        await context.EmitResultAsync(summary, businessKey: $"browser-dynamic-probe:summary:{batchKey}", cancellationToken: ct)
            .ConfigureAwait(false);
        return summary;
    }

    /// <summary>
    /// 通过 Playwright 渲染单个目标 URL，检查预期关键字、正文文本摘要、响应头数量及是否出现核心 DOM 元素。
    /// </summary>
    [SpiderOperation("probe.page", IsOpenApi = true, IsRetryable = true, Description = "使用 Playwright 探测单个动态页面的渲染完整性与关键字命中情况")]
    public async ValueTask<DynamicProbeResultDto> ProbeAsync(
        DynamicProbeInput input,
        SpiderContext context,
        CancellationToken ct)
    {
        string url = string.IsNullOrWhiteSpace(input.Url) ? _defaultTargets[0] : input.Url.Trim();
        string keyword = input.ExpectedKeyword?.Trim() ?? string.Empty;

        RequestTarget target = RequestTarget.ForSource(
            context.DefaultSourceId,
            url,
            context.Session.Id,
            context.DefaultAuthorizationScope,
            transportId: "playwright");

        int statusCode;
        string finalUrl;
        int headerCount;
        double renderMs;
        string html;

        var sw = System.Diagnostics.Stopwatch.StartNew();
        using (SpiderResponse resp = await context.Http.SendAsync(
            target,
            static builder => builder.WithMethod("GET").WithHeader("Accept", "text/html,application/xhtml+xml"),
            ct).ConfigureAwait(false))
        {
            statusCode = resp.StatusCode;
            finalUrl = resp.FinalUri.ToString();
            headerCount = resp.Headers.Count;
            ReadOnlyMemory<byte> rawBytes = await resp.ReadBytesAsync(maxBytes: 4 * 1024 * 1024, ct).ConfigureAwait(false);
            html = Encoding.UTF8.GetString(rawBytes.Span);
        }
        sw.Stop();
        renderMs = sw.Elapsed.TotalMilliseconds;

        string plainText = CollapseWhitespace(HtmlTagRegex().Replace(ScriptStyleRegex().Replace(html, " "), " "));
        string textSample = plainText.Length > 240 ? plainText[..240] : plainText;
        bool hasHeading = HeadingRegex().IsMatch(html);
        bool hasScript = ScriptTagRegex().IsMatch(html);
        bool keywordMatched = string.IsNullOrEmpty(keyword)
            || plainText.Contains(keyword, StringComparison.OrdinalIgnoreCase);

        DynamicProbeResultDto record = new(
            TargetUrl: url,
            FinalUrl: finalUrl,
            StatusCode: statusCode,
            ResponseHeaderCount: headerCount,
            HasHeadingTag: hasHeading,
            HasScriptTag: hasScript,
            ExpectedKeyword: keyword,
            KeywordMatched: keywordMatched,
            VisibleTextLength: plainText.Length,
            TextSample: textSample,
            RenderElapsedMs: Math.Round(renderMs, 1),
            ProbedAtUtc: DateTimeOffset.UtcNow);

        await context.EmitResultAsync(
            record,
            businessKey: $"browser-dynamic-probe:{Uri.EscapeDataString(url)}:{DateTimeOffset.UtcNow:yyyyMMddHHmm}",
            cancellationToken: ct).ConfigureAwait(false);
        return record;
    }

    private static string CollapseWhitespace(string input) =>
        WhitespaceRegex().Replace(input, " ").Trim();

    [GeneratedRegex(@"<(script|style)[^>]*>.*?</\1>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex ScriptStyleRegex();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex HtmlTagRegex();

    [GeneratedRegex(@"<(h1|h2|main)\b", RegexOptions.IgnoreCase)]
    private static partial Regex HeadingRegex();

    [GeneratedRegex(@"<script\b", RegexOptions.IgnoreCase)]
    private static partial Regex ScriptTagRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();
}

/// <summary>
/// 批量探针输入参数。
/// </summary>
public sealed record DynamicProbeBatchInput(
    [property: JsonPropertyName("urls")] IReadOnlyList<string>? Urls = null,
    [property: JsonPropertyName("expectedKeyword")] string? ExpectedKeyword = "Example");

/// <summary>
/// 批量探针汇总记录。
/// </summary>
public sealed record DynamicProbeBatchDto(
    string BatchKey,
    int TargetCount,
    string ExpectedKeyword,
    DateTimeOffset StartedAtUtc);

/// <summary>
/// 单页探针输入参数。
/// </summary>
public sealed record DynamicProbeInput(
    [property: JsonPropertyName("url")] string? Url = null,
    [property: JsonPropertyName("expectedKeyword")] string? ExpectedKeyword = null);

/// <summary>
/// 动态页面渲染探针结果记录。
/// </summary>
public sealed record DynamicProbeResultDto(
    string TargetUrl,
    string FinalUrl,
    int StatusCode,
    int ResponseHeaderCount,
    bool HasHeadingTag,
    bool HasScriptTag,
    string ExpectedKeyword,
    bool KeywordMatched,
    int VisibleTextLength,
    string TextSample,
    double RenderElapsedMs,
    DateTimeOffset ProbedAtUtc);
