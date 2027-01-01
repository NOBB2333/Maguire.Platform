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
[Spider("gold-quote", DisplayName = "黄金行情采集")]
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
        IReadOnlyList<EnrichedGoldQuote> quotes = await FetchMergedQuotesAsync(context, input.ApiBaseUrl, ct).ConfigureAwait(false);
        foreach (EnrichedGoldQuote entry in quotes)
        {
            await context.EmitSerializedResultAsync(
                entry.PayloadUtf8Json,
                schemaId: "Maguire.Spiders.GoldQuote.GoldQuoteDto",
                businessKey: $"gold:{entry.Quote.Symbol.ToLowerInvariant()}",
                cancellationToken: ct).ConfigureAwait(false);
        }

        GoldSnapshotDto snapshot = new(
            CollectedAtUtc: DateTimeOffset.UtcNow,
            Count: quotes.Count,
            Quotes: quotes.Select(static q => q.Quote).ToArray());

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
        IReadOnlyList<EnrichedGoldQuote> quotes = await FetchMergedQuotesAsync(context, input.ApiBaseUrl, ct).ConfigureAwait(false);
        EnrichedGoldQuote found = quotes.FirstOrDefault(q => string.Equals(q.Quote.Symbol, requested, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"Gold symbol '{requested}' was not returned by upstream quote providers.");

        await context.EmitSerializedResultAsync(
            found.PayloadUtf8Json,
            schemaId: "Maguire.Spiders.GoldQuote.GoldQuoteDto",
            businessKey: $"gold:{found.Quote.Symbol.ToLowerInvariant()}",
            cancellationToken: ct).ConfigureAwait(false);
        return found.Quote;
    }

    private sealed record EnrichedGoldQuote(GoldQuoteDto Quote, byte[] PayloadUtf8Json);

    private static async ValueTask<IReadOnlyList<EnrichedGoldQuote>> FetchMergedQuotesAsync(
        SpiderContext context,
        string? apiBaseUrl,
        CancellationToken ct)
    {
        Dictionary<string, EnrichedGoldQuote> merged = new(StringComparer.OrdinalIgnoreCase);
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
                foreach (EnrichedGoldQuote entry in ParseSinaQuoteRecords(raw))
                {
                    if (entry.Quote.Price > 0m)
                    {
                        merged[entry.Quote.Symbol] = entry;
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
                foreach (EnrichedGoldQuote entry in ParseEastmoneyQuoteRecords(raw))
                {
                    if (entry.Quote.Price > 0m)
                    {
                        merged.TryAdd(entry.Quote.Symbol, entry);
                    }
                }
            }
        }

        List<EnrichedGoldQuote> ordered = _symbolOrder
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
        => ParseSinaQuoteRecords(raw).Select(static r => r.Quote).ToList();

    private static IReadOnlyList<EnrichedGoldQuote> ParseSinaQuoteRecords(string raw)
    {
        List<EnrichedGoldQuote> list = [];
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
            decimal bid = fields.Length > 2 ? ParseDecimal(fields[2]) : 0m;
            decimal ask = fields.Length > 3 ? ParseDecimal(fields[3]) : 0m;
            decimal high = fields.Length > 4 ? ParseDecimal(fields[4]) : 0m;
            decimal low = fields.Length > 5 ? ParseDecimal(fields[5]) : 0m;
            string? quoteTime = fields.Length > 6 && !string.IsNullOrWhiteSpace(fields[6]) ? fields[6].Trim() : null;
            decimal open = fields.Length > 8 ? ParseDecimal(fields[8]) : 0m;
            string? volume = fields.Length > 9 && !string.IsNullOrWhiteSpace(fields[9]) ? fields[9].Trim() : null;
            string? quoteDate = fields.Length > 12 && !string.IsNullOrWhiteSpace(fields[12]) ? fields[12].Trim() : null;

            string? symbol = null;
            string? name = null;
            string? unit = null;
            string? upstreamCode = null;
            if (line.Contains("gds_AUTD", StringComparison.Ordinal))
            {
                (symbol, name, unit, upstreamCode) = ("AUTD", "上海金 Au(T+D)", "CNY/g", "gds_AUTD");
            }
            else if (line.Contains("hf_GC", StringComparison.Ordinal))
            {
                (symbol, name, unit, upstreamCode) = ("GC", "COMEX 黄金", "USD/oz", "hf_GC");
            }
            else if (line.Contains("hf_XAU", StringComparison.Ordinal))
            {
                (symbol, name, unit, upstreamCode) = ("XAU", "伦敦现货黄金", "USD/oz", "hf_XAU");
            }

            if (symbol is null || name is null || unit is null)
            {
                continue;
            }

            GoldQuoteDto quote = BuildQuote(symbol, name, unit, latest, preClose, "sina", now);
            byte[] json = SerializeEnrichedQuote(quote, new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["upstreamCode"] = upstreamCode,
                ["open"] = open > 0m ? open : null,
                ["high"] = high > 0m ? high : null,
                ["low"] = low > 0m ? low : null,
                ["bid"] = bid > 0m ? bid : null,
                ["ask"] = ask > 0m ? ask : null,
                ["volume"] = volume,
                ["quoteDate"] = quoteDate,
                ["quoteTime"] = quoteTime,
                ["rawLine"] = payload,
            });
            list.Add(new EnrichedGoldQuote(quote, json));
        }

        return list;
    }

    /// <summary>解析东方财富 push2 JSON 行情响应。</summary>
    public static IReadOnlyList<GoldQuoteDto> ParseEastmoneyQuotes(string raw)
        => ParseEastmoneyQuoteRecords(raw).Select(static r => r.Quote).ToList();

    private static IReadOnlyList<EnrichedGoldQuote> ParseEastmoneyQuoteRecords(string raw)
    {
        List<EnrichedGoldQuote> list = [];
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

            (string? symbol, string? name, string? unit) = code switch
            {
                "AUTD" => ("AUTD", "上海金 Au(T+D)", "CNY/g"),
                "GC00Y" => ("GC", "COMEX 黄金", "USD/oz"),
                "XAU" => ("XAU", "伦敦现货黄金", "USD/oz"),
                _ => (null, null, null),
            };

            if (symbol is null || name is null || unit is null)
            {
                continue;
            }

            GoldQuoteDto quote = BuildQuote(symbol, name, unit, price, preClose, "eastmoney", now);
            Dictionary<string, object?> extras = new(StringComparer.Ordinal)
            {
                ["upstreamCode"] = code,
                ["marketCode"] = item.TryGetProperty("f13", out JsonElement f13) ? f13.GetRawText() : null,
                ["upstreamName"] = item.TryGetProperty("f14", out JsonElement f14) && f14.ValueKind == JsonValueKind.String ? f14.GetString() : null,
                ["rawChange"] = item.TryGetProperty("f4", out JsonElement f4) ? ReadJsonDecimal(item, "f4") : null,
                ["rawChangePct"] = item.TryGetProperty("f3", out JsonElement f3) ? ReadJsonDecimal(item, "f3") : null,
            };
            byte[] json = SerializeEnrichedQuote(quote, extras, item);
            list.Add(new EnrichedGoldQuote(quote, json));
        }

        return list;
    }

    private static byte[] SerializeEnrichedQuote(
        GoldQuoteDto quote,
        IReadOnlyDictionary<string, object?> extras,
        JsonElement? rawUpstreamObject = null)
    {
        using MemoryStream ms = new();
        using (Utf8JsonWriter writer = new(ms, new JsonWriterOptions { Indented = false }))
        {
            writer.WriteStartObject();
            writer.WriteString("symbol", quote.Symbol);
            writer.WriteString("name", quote.Name);
            writer.WriteString("unit", quote.Unit);
            writer.WriteNumber("price", quote.Price);
            writer.WriteNumber("preClose", quote.PreClose);
            writer.WriteNumber("change", quote.Change);
            writer.WriteNumber("changePct", quote.ChangePct);
            writer.WriteString("source", quote.Source);
            writer.WriteString("collectedAtUtc", quote.CollectedAtUtc);

            HashSet<string> written = new(StringComparer.OrdinalIgnoreCase)
            {
                "symbol", "name", "unit", "price", "preClose", "change", "changePct", "source", "collectedAtUtc",
            };

            foreach ((string key, object? val) in extras)
            {
                if (val is null || !written.Add(key))
                {
                    continue;
                }

                writer.WritePropertyName(key);
                JsonSerializer.Serialize(writer, val);
            }

            if (rawUpstreamObject is { ValueKind: JsonValueKind.Object } obj)
            {
                foreach (JsonProperty prop in obj.EnumerateObject())
                {
                    if (!written.Add(prop.Name))
                    {
                        continue;
                    }

                    prop.WriteTo(writer);
                }
            }

            writer.WriteEndObject();
        }

        return ms.ToArray();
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
