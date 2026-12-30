using System.Globalization;
using System.Text;
using System.Text.Json;
using Maguire.Abstractions.Models;
using Maguire.Sdk;

namespace Maguire.Spiders.GoldQuote;

/// <summary>
/// 黄金基准实时行情示例爬虫：支持上海金 Au(T+D)、COMEX 黄金（GC）、伦敦现货黄金（XAU）。
/// 主源为新浪财经（按 Latin1 解码规避 GB18030 编码异常），缺失品种自动回退东方财富 push2 接口补齐。
/// </summary>
[Spider("gold-quote")]
public sealed class GoldQuoteSpider : Spider
{
    private const string BrowserUserAgent = "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";
    private const string SinaQuoteUrl = "https://hq.sinajs.cn/list=gds_AUTD,hf_GC,hf_XAU";
    private const string EastmoneyQuoteUrl = "https://push2.eastmoney.com/api/qt/ulist.np/get?fltt=2&fields=f2,f3,f4,f12,f13,f14,f18&secids=118.AUTD,101.GC00Y,122.XAU";
    private static readonly string[] _symbolOrder = ["AUTD", "GC", "XAU"];

    /// <summary>
    /// 拉取全部黄金基准品种的最新快照，逐品种落库并输出批次汇总。
    /// </summary>
    [SpiderOperation("gold.snapshot", IsOpenApi = true, IsRetryable = true, Description = "获取上海金 Au(T+D)、COMEX 黄金（GC）和伦敦现货黄金（XAU）最新基准行情")]
    public async ValueTask<GoldSnapshotDto> FetchSnapshotAsync(
        GoldSnapshotInput input,
        SpiderContext context,
        CancellationToken ct)
    {
        IReadOnlyList<GoldQuoteDto> quotes = await FetchMergedQuotesAsync(context, input.ApiBaseUrl, ct).ConfigureAwait(false);
        foreach (GoldQuoteDto quote in quotes)
        {
            await context.EmitResultAsync(
                quote,
                businessKey: $"gold:{quote.Symbol.ToLowerInvariant()}",
                cancellationToken: ct).ConfigureAwait(false);
        }

        GoldSnapshotDto snapshot = new(
            CollectedAtUtc: DateTimeOffset.UtcNow,
            Count: quotes.Count,
            Quotes: quotes);

        await context.EmitResultAsync(
            snapshot,
            businessKey: $"gold:snapshot:{DateTimeOffset.UtcNow:yyyyMMddHHmm}",
            cancellationToken: ct).ConfigureAwait(false);
        return snapshot;
    }

    /// <summary>
    /// 查询单个黄金基准品种（AUTD / GC / XAU）的实时报价。
    /// </summary>
    [SpiderOperation("gold.symbol", IsOpenApi = true, IsRetryable = true, Description = "查询单个黄金基准品种（AUTD、GC 或 XAU）的实时行情")]
    public async ValueTask<GoldQuoteDto> FetchSymbolAsync(
        GoldSymbolInput input,
        SpiderContext context,
        CancellationToken ct)
    {
        string requested = string.IsNullOrWhiteSpace(input.Symbol) ? "XAU" : input.Symbol.Trim().ToUpperInvariant();
        IReadOnlyList<GoldQuoteDto> quotes = await FetchMergedQuotesAsync(context, input.ApiBaseUrl, ct).ConfigureAwait(false);
        GoldQuoteDto found = quotes.FirstOrDefault(q => string.Equals(q.Symbol, requested, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"Gold symbol '{requested}' was not returned by upstream quote providers.");

        await context.EmitResultAsync(
            found,
            businessKey: $"gold:{found.Symbol.ToLowerInvariant()}",
            cancellationToken: ct).ConfigureAwait(false);
        return found;
    }

    private static async ValueTask<IReadOnlyList<GoldQuoteDto>> FetchMergedQuotesAsync(
        SpiderContext context,
        string? apiBaseUrl,
        CancellationToken ct)
    {
        Dictionary<string, GoldQuoteDto> merged = new(StringComparer.OrdinalIgnoreCase);
        string sinaUrl = string.IsNullOrWhiteSpace(apiBaseUrl) ? SinaQuoteUrl : $"{apiBaseUrl.TrimEnd('/')}/gold/sina";
        string eastmoneyUrl = string.IsNullOrWhiteSpace(apiBaseUrl) ? EastmoneyQuoteUrl : $"{apiBaseUrl.TrimEnd('/')}/gold/eastmoney";

        // 主数据源：新浪财经行情接口
        try
        {
            RequestTarget sinaTarget = RequestTarget.ForSource(
                context.DefaultSourceId,
                sinaUrl,
                context.Session.Id,
                context.DefaultAuthorizationScope);

            using SpiderResponse sinaResp = await context.Http.SendAsync(
                sinaTarget,
                static builder => builder
                    .WithMethod("GET")
                    .WithHeader("Referer", "https://finance.sina.com.cn/")
                    .WithHeader("User-Agent", BrowserUserAgent),
                ct).ConfigureAwait(false);

            if (sinaResp.StatusCode == 200)
            {
                ReadOnlyMemory<byte> bytes = await sinaResp.ReadBytesAsync(cancellationToken: ct).ConfigureAwait(false);
                string raw = Encoding.Latin1.GetString(bytes.Span);
                foreach (GoldQuoteDto quote in ParseSinaQuotes(raw))
                {
                    if (quote.Price > 0m)
                    {
                        merged[quote.Symbol] = quote;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _ = ex;
            // 主源异常时自动降级到东方财富备用源
        }

        // 备用数据源：东方财富 push2 接口（仅在主源品种不全时补齐）
        if (merged.Count < _symbolOrder.Length)
        {
            RequestTarget emTarget = RequestTarget.ForSource(
                context.DefaultSourceId,
                eastmoneyUrl,
                context.Session.Id,
                context.DefaultAuthorizationScope);

            using SpiderResponse emResp = await context.Http.SendAsync(
                emTarget,
                static builder => builder
                    .WithMethod("GET")
                    .WithHeader("Referer", "https://quote.eastmoney.com/")
                    .WithHeader("User-Agent", BrowserUserAgent),
                ct).ConfigureAwait(false);

            if (emResp.StatusCode == 200)
            {
                ReadOnlyMemory<byte> bytes = await emResp.ReadBytesAsync(cancellationToken: ct).ConfigureAwait(false);
                string raw = Encoding.UTF8.GetString(bytes.Span);
                foreach (GoldQuoteDto quote in ParseEastmoneyQuotes(raw))
                {
                    if (quote.Price > 0m)
                    {
                        merged.TryAdd(quote.Symbol, quote);
                    }
                }
            }
        }

        List<GoldQuoteDto> ordered = _symbolOrder
            .Where(merged.ContainsKey)
            .Select(symbol => merged[symbol])
            .ToList();

        if (ordered.Count == 0)
        {
            throw new HttpRequestException("All gold quote upstream sources (Sina, Eastmoney) returned empty quotes.");
        }

        return ordered;
    }

    /// <summary>解析新浪财经逗号分隔的行情文本。</summary>
    public static IReadOnlyList<GoldQuoteDto> ParseSinaQuotes(string raw)
    {
        List<GoldQuoteDto> list = [];
        if (string.IsNullOrWhiteSpace(raw))
        {
            return list;
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        foreach (string line in raw.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int startQuote = line.IndexOf('"', StringComparison.Ordinal);
            int endQuote = line.LastIndexOf('"');
            if (startQuote < 0 || endQuote <= startQuote)
            {
                continue;
            }

            string payload = line[(startQuote + 1)..endQuote];
            string[] fields = payload.Split(',');
            if (fields.Length < 4)
            {
                continue;
            }

            decimal latest = ParseDecimal(fields[0]);
            decimal preClose = fields.Length > 7 ? ParseDecimal(fields[7]) : 0m;
            if (line.Contains("gds_AUTD", StringComparison.Ordinal))
            {
                list.Add(BuildQuote("AUTD", "上海金 Au(T+D)", "CNY/g", latest, preClose, "sina", now));
            }
            else if (line.Contains("hf_GC", StringComparison.Ordinal))
            {
                list.Add(BuildQuote("GC", "COMEX 黄金", "USD/oz", latest, preClose, "sina", now));
            }
            else if (line.Contains("hf_XAU", StringComparison.Ordinal))
            {
                list.Add(BuildQuote("XAU", "伦敦现货黄金", "USD/oz", latest, preClose, "sina", now));
            }
        }

        return list;
    }

    /// <summary>解析东方财富 push2 JSON 行情响应。</summary>
    public static IReadOnlyList<GoldQuoteDto> ParseEastmoneyQuotes(string raw)
    {
        List<GoldQuoteDto> list = [];
        if (string.IsNullOrWhiteSpace(raw))
        {
            return list;
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        using JsonDocument doc = JsonDocument.Parse(raw);
        if (!doc.RootElement.TryGetProperty("data", out JsonElement data)
            || data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("diff", out JsonElement diff)
            || diff.ValueKind != JsonValueKind.Array)
        {
            return list;
        }

        foreach (JsonElement item in diff.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("f12", out JsonElement codeEl))
            {
                continue;
            }

            string? code = codeEl.GetString();
            decimal price = ReadJsonDecimal(item, "f2");
            decimal preClose = ReadJsonDecimal(item, "f18");

            switch (code)
            {
                case "AUTD":
                    list.Add(BuildQuote("AUTD", "上海金 Au(T+D)", "CNY/g", price, preClose, "eastmoney", now));
                    break;
                case "GC00Y":
                    list.Add(BuildQuote("GC", "COMEX 黄金", "USD/oz", price, preClose, "eastmoney", now));
                    break;
                case "XAU":
                    list.Add(BuildQuote("XAU", "伦敦现货黄金", "USD/oz", price, preClose, "eastmoney", now));
                    break;
            }
        }

        return list;
    }

    private static GoldQuoteDto BuildQuote(string symbol, string name, string unit, decimal price, decimal preClose, string source, DateTimeOffset collectedAtUtc)
    {
        decimal change = preClose > 0m ? decimal.Round(price - preClose, 4, MidpointRounding.AwayFromZero) : 0m;
        decimal pct = preClose > 0m ? decimal.Round(change / preClose * 100m, 2, MidpointRounding.AwayFromZero) : 0m;
        return new GoldQuoteDto(symbol, name, unit, price, preClose, change, pct, source, collectedAtUtc);
    }

    private static decimal ReadJsonDecimal(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out JsonElement prop))
        {
            return 0m;
        }

        return prop.ValueKind switch
        {
            JsonValueKind.Number when prop.TryGetDecimal(out decimal value) => value,
            JsonValueKind.String => ParseDecimal(prop.GetString() ?? string.Empty),
            _ => 0m,
        };
    }

    private static decimal ParseDecimal(string raw)
        => decimal.TryParse(raw.Trim(), CultureInfo.InvariantCulture, out decimal value) ? value : 0m;
}

/// <summary>批量黄金行情快照入参。</summary>
public sealed record GoldSnapshotInput(bool IncludeBackup = true, string? ApiBaseUrl = null);

/// <summary>单品种黄金查询入参（AUTD / GC / XAU）。</summary>
public sealed record GoldSymbolInput(string Symbol = "XAU", string? ApiBaseUrl = null);

/// <summary>单品种黄金行情输出 DTO。</summary>
public sealed record GoldQuoteDto(
    string Symbol,
    string Name,
    string Unit,
    decimal Price,
    decimal PreClose,
    decimal Change,
    decimal ChangePct,
    string Source,
    DateTimeOffset CollectedAtUtc);

/// <summary>黄金行情批量快照输出 DTO。</summary>
public sealed record GoldSnapshotDto(
    DateTimeOffset CollectedAtUtc,
    int Count,
    IReadOnlyList<GoldQuoteDto> Quotes);
