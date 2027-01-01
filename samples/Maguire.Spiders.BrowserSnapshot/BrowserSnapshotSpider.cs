using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Maguire.Abstractions.Models;
using Maguire.Sdk;

namespace Maguire.Spiders.BrowserSnapshot;

/// <summary>
/// Playwright 浏览器渲染快照示例爬虫（<c>manifestVersion: 2</c>，依赖 <c>transport.playwright.v1</c>）。
/// 通过宿主托管的隔离 Chromium 上下文与回环出口代理（<c>PlaywrightEgressProxy</c>）抓取渲染后 DOM 摘要与结构指标。
/// </summary>
[Spider("browser-snapshot", DisplayName = "浏览器渲染快照采集")]
public sealed partial class BrowserSnapshotSpider : Spider
{
    private static readonly string[] _defaultUrls =
    [
        "https://example.com/",
        "https://www.iana.org/domains/reserved",
    ];

    /// <summary>
    /// 按目标 URL 列表批量扇出 Playwright 浏览器快照任务，便于观察浏览器槽位与渲染耗时。
    /// </summary>
    [SpiderOperation("snapshot.tour", IsOpenApi = true, IsRetryable = true, Description = "批量扇出 Playwright 浏览器渲染快照采集任务")]
    public async ValueTask<BrowserSnapshotBatchDto> StartTourAsync(
        BrowserSnapshotTourInput input,
        SpiderContext context,
        CancellationToken ct)
    {
        IReadOnlyList<string> urls = input.Urls is { Count: > 0 }
            ? input.Urls.Where(static u => !string.IsNullOrWhiteSpace(u)).Select(static u => u.Trim()).ToArray()
            : _defaultUrls;
        if (urls.Count == 0)
        {
            urls = _defaultUrls;
        }

        string batchKey = $"{DateTimeOffset.UtcNow:yyyyMMddHHmmss}-t{context.TaskId.Value}";
        for (int i = 0; i < urls.Count; i++)
        {
            await context.EmitOperationAsync(
                "snapshot.capture",
                new BrowserSnapshotInput(urls[i]),
                businessKey: $"browser-snapshot:tour:{batchKey}:{i + 1:D2}",
                retryPolicy: new RetryPolicy(1, TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(2)),
                cancellationToken: ct).ConfigureAwait(false);
        }

        BrowserSnapshotBatchDto summary = new(
            BatchKey: batchKey,
            UrlCount: urls.Count,
            TargetUrls: string.Join(",", urls),
            StartedAtUtc: DateTimeOffset.UtcNow);
        await context.EmitResultAsync(summary, businessKey: $"browser-snapshot:batch:{batchKey}", cancellationToken: ct)
            .ConfigureAwait(false);
        return summary;
    }

    /// <summary>
    /// 使用宿主托管的 Playwright Chromium 渲染单个目标 URL，提取标题、描述、H1、链接数与脚本数并入库。
    /// </summary>
    [SpiderOperation("snapshot.capture", IsOpenApi = true, IsRetryable = true, Description = "使用 Playwright Chromium 渲染单个网页并提取 DOM 快照指标")]
    public async ValueTask<BrowserSnapshotDto> CaptureAsync(
        BrowserSnapshotInput input,
        SpiderContext context,
        CancellationToken ct)
    {
        string url = string.IsNullOrWhiteSpace(input.Url) ? _defaultUrls[0] : input.Url.Trim();
        RequestTarget target = RequestTarget.ForSource(
            context.DefaultSourceId,
            url,
            context.Session.Id,
            context.DefaultAuthorizationScope,
            transportId: "playwright");

        int statusCode;
        string finalUrl;
        string? contentType;
        string html;
        double playwrightMs;

        var sw = System.Diagnostics.Stopwatch.StartNew();
        using (SpiderResponse resp = await context.Http.SendAsync(
            target,
            static builder => builder.WithMethod("GET").WithHeader("Accept", "text/html,application/xhtml+xml"),
            ct).ConfigureAwait(false))
        {
            statusCode = resp.StatusCode;
            finalUrl = resp.FinalUri.ToString();
            contentType = resp.ContentType;
            ReadOnlyMemory<byte> rawBytes = await resp.ReadBytesAsync(maxBytes: 4 * 1024 * 1024, ct).ConfigureAwait(false);
            html = Encoding.UTF8.GetString(rawBytes.Span);
        }
        sw.Stop();
        playwrightMs = sw.Elapsed.TotalMilliseconds;

        string title = ExtractFirstGroup(TitleRegex(), html);
        string description = ExtractFirstGroup(MetaDescRegex(), html);
        string heading = StripTags(ExtractFirstGroup(H1Regex(), html));
        int linkCount = AnchorTagRegex().Count(html);
        int scriptCount = ScriptTagRegex().Count(html);

        BrowserSnapshotDto record = new(
            RequestedUrl: url,
            FinalUrl: finalUrl,
            StatusCode: statusCode,
            ContentType: contentType ?? string.Empty,
            Title: title,
            MetaDescription: description,
            PrimaryHeading: heading,
            LinkCount: linkCount,
            ScriptCount: scriptCount,
            HtmlBytes: Encoding.UTF8.GetByteCount(html),
            RenderElapsedMs: Math.Round(playwrightMs, 1),
            CapturedAtUtc: DateTimeOffset.UtcNow);

        await context.EmitResultAsync(
            record,
            businessKey: $"browser-snapshot:{Uri.EscapeDataString(url)}:{DateTimeOffset.UtcNow:yyyyMMddHHmm}",
            cancellationToken: ct).ConfigureAwait(false);
        return record;
    }

    private static string ExtractFirstGroup(Regex regex, string html)
    {
        Match m = regex.Match(html);
        return m.Success ? System.Net.WebUtility.HtmlDecode(m.Groups[1].Value).Trim() : string.Empty;
    }

    private static string StripTags(string value) =>
        string.IsNullOrEmpty(value) ? string.Empty : HtmlTagRegex().Replace(value, string.Empty).Trim();

    [GeneratedRegex(@"<title[^>]*>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex TitleRegex();

    [GeneratedRegex(@"<meta[^>]+name=[""']description[""'][^>]+content=[""']([^""']*)[""']", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex MetaDescRegex();

    [GeneratedRegex(@"<h1[^>]*>(.*?)</h1>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex H1Regex();

    [GeneratedRegex(@"<a\b", RegexOptions.IgnoreCase)]
    private static partial Regex AnchorTagRegex();

    [GeneratedRegex(@"<script\b", RegexOptions.IgnoreCase)]
    private static partial Regex ScriptTagRegex();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex HtmlTagRegex();
}

/// <summary>
/// 批量快照任务输入参数。
/// </summary>
public sealed record BrowserSnapshotTourInput(
    [property: JsonPropertyName("urls")] IReadOnlyList<string>? Urls = null);

/// <summary>
/// 批量快照汇总记录。
/// </summary>
public sealed record BrowserSnapshotBatchDto(
    string BatchKey,
    int UrlCount,
    string TargetUrls,
    DateTimeOffset StartedAtUtc);

/// <summary>
/// 单页快照输入参数。
/// </summary>
public sealed record BrowserSnapshotInput(
    [property: JsonPropertyName("url")] string? Url = null);

/// <summary>
/// Playwright 渲染快照入库记录。
/// </summary>
public sealed record BrowserSnapshotDto(
    string RequestedUrl,
    string FinalUrl,
    int StatusCode,
    string ContentType,
    string Title,
    string MetaDescription,
    string PrimaryHeading,
    int LinkCount,
    int ScriptCount,
    int HtmlBytes,
    double RenderElapsedMs,
    DateTimeOffset CapturedAtUtc);
