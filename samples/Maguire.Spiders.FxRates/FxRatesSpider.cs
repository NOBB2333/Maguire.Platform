using System.Text.Json.Serialization;
using Maguire.Abstractions.Models;
using Maguire.Sdk;

namespace Maguire.Spiders.FxRates;

/// <summary>
/// 公共汇率参考价示例爬虫（数据源：Frankfurter / 欧洲央行 ECB，免 API Key）。
/// 支持多币种批量快照（<c>rates.latest</c>）与单货币对实时查询（<c>rates.pair</c>）。
/// </summary>
[Spider("fx-rates", DisplayName = "外汇汇率采集")]
public sealed class FxRatesSpider : Spider
{
    private const string FrankfurterBaseUrl = "https://api.frankfurter.dev/v1/latest";
    private const string DefaultSymbols = "CNY,EUR,JPY,GBP,HKD,SGD,AUD";

    /// <summary>
    /// 批量拉取基准货币对多目标货币的最新参考汇率，逐币种写出明细并汇总批次结果。
    /// </summary>
    [SpiderOperation("rates.latest", IsOpenApi = true, IsRetryable = true, Description = "获取欧洲央行（ECB）指定目标货币的最新参考汇率")]
    public async ValueTask<FxBatchDto> FetchLatestAsync(
        FxLatestInput input,
        SpiderContext context,
        CancellationToken ct)
    {
        string baseCurrency = string.IsNullOrWhiteSpace(input.BaseCurrency) ? "USD" : input.BaseCurrency.Trim().ToUpperInvariant();
        string symbols = string.IsNullOrWhiteSpace(input.Symbols) ? DefaultSymbols : input.Symbols.Trim().ToUpperInvariant();
        string endpoint = string.IsNullOrWhiteSpace(input.ApiBaseUrl) ? FrankfurterBaseUrl : input.ApiBaseUrl.TrimEnd('/');
        string url = $"{endpoint}?base={Uri.EscapeDataString(baseCurrency)}&symbols={Uri.EscapeDataString(symbols)}";

        FrankfurterPayload payload = await FetchPayloadAsync(url, context, ct).ConfigureAwait(false);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        List<FxRateRowDto> rows = [];

        foreach ((string symbol, decimal rate) in (payload.Rates ?? new Dictionary<string, decimal>()).OrderBy(static kv => kv.Key, StringComparer.Ordinal))
        {
            FxRateRowDto row = new(baseCurrency, symbol, rate, payload.Date ?? string.Empty, "frankfurter.dev (ECB)", now);
            rows.Add(row);
            await context.EmitResultAsync(
                row,
                businessKey: $"fx:{baseCurrency.ToLowerInvariant()}_{symbol.ToLowerInvariant()}",
                cancellationToken: ct).ConfigureAwait(false);
        }

        FxBatchDto batch = new(baseCurrency, payload.Date ?? string.Empty, rows.Count, rows, now);
        await context.EmitResultAsync(batch, businessKey: $"fx:batch:{baseCurrency.ToLowerInvariant()}:{payload.Date}", cancellationToken: ct)
            .ConfigureAwait(false);
        return batch;
    }

    /// <summary>
    /// 查询单个货币对（如 USD/CNY）的实时参考汇率。
    /// </summary>
    [SpiderOperation("rates.pair", IsOpenApi = true, IsRetryable = true, Description = "查询 Frankfurter / ECB 指定货币对的实时参考汇率")]
    public async ValueTask<FxRateRowDto> FetchPairAsync(
        FxPairInput input,
        SpiderContext context,
        CancellationToken ct)
    {
        string baseCurrency = string.IsNullOrWhiteSpace(input.BaseCurrency) ? "USD" : input.BaseCurrency.Trim().ToUpperInvariant();
        string quoteCurrency = string.IsNullOrWhiteSpace(input.QuoteCurrency) ? "CNY" : input.QuoteCurrency.Trim().ToUpperInvariant();
        string endpoint = string.IsNullOrWhiteSpace(input.ApiBaseUrl) ? FrankfurterBaseUrl : input.ApiBaseUrl.TrimEnd('/');
        string url = $"{endpoint}?base={Uri.EscapeDataString(baseCurrency)}&symbols={Uri.EscapeDataString(quoteCurrency)}";

        FrankfurterPayload payload = await FetchPayloadAsync(url, context, ct).ConfigureAwait(false);
        if (payload.Rates is null || !payload.Rates.TryGetValue(quoteCurrency, out decimal rate))
        {
            throw new InvalidOperationException($"Rate for {baseCurrency}/{quoteCurrency} was not returned by Frankfurter.");
        }

        FxRateRowDto row = new(baseCurrency, quoteCurrency, rate, payload.Date ?? string.Empty, "frankfurter.dev (ECB)", DateTimeOffset.UtcNow);
        await context.EmitResultAsync(row, businessKey: $"fx:{baseCurrency.ToLowerInvariant()}_{quoteCurrency.ToLowerInvariant()}", cancellationToken: ct)
            .ConfigureAwait(false);
        return row;
    }

    /// <summary>
    /// 经由 Maguire 托管 HTTP 客户端请求 Frankfurter 接口并反序列化 JSON。
    /// </summary>
    private static async ValueTask<FrankfurterPayload> FetchPayloadAsync(string url, SpiderContext context, CancellationToken ct)
    {
        RequestTarget target = RequestTarget.ForSource(
            context.DefaultSourceId,
            url,
            context.Session.Id,
            context.DefaultAuthorizationScope);

        using SpiderResponse resp = await context.Http.SendAsync(
            target,
            static builder => builder.WithMethod("GET").WithHeader("Accept", "application/json"),
            ct).ConfigureAwait(false);

        if (resp.StatusCode != 200)
        {
            throw new HttpRequestException($"Frankfurter returned HTTP {resp.StatusCode} for {url}.");
        }

        return await resp.ReadJsonAsync<FrankfurterPayload>(ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Frankfurter payload deserialized to null.");
    }
}

/// <summary>批量汇率查询入参（基准币种、逗号分隔的目标币种、可选中继地址）。</summary>
public sealed record FxLatestInput(string BaseCurrency = "USD", string Symbols = "CNY,EUR,JPY,GBP,HKD,SGD,AUD", string? ApiBaseUrl = null);

/// <summary>单货币对查询入参。</summary>
public sealed record FxPairInput(string BaseCurrency = "USD", string QuoteCurrency = "CNY", string? ApiBaseUrl = null);

/// <summary>单条汇率记录输出 DTO。</summary>
public sealed record FxRateRowDto(
    string BaseCurrency,
    string QuoteCurrency,
    decimal Rate,
    string RateDate,
    string Source,
    DateTimeOffset CollectedAtUtc);

/// <summary>批量汇率汇总输出 DTO。</summary>
public sealed record FxBatchDto(
    string BaseCurrency,
    string RateDate,
    int Count,
    IReadOnlyList<FxRateRowDto> Rates,
    DateTimeOffset CollectedAtUtc);

internal sealed record FrankfurterPayload(
    [property: JsonPropertyName("base")] string? Base,
    [property: JsonPropertyName("date")] string? Date,
    [property: JsonPropertyName("rates")] Dictionary<string, decimal>? Rates);
