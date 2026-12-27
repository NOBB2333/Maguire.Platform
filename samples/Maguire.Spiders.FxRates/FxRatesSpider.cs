using System.Text.Json.Serialization;
using Maguire.Abstractions.Models;
using Maguire.Sdk;

namespace Maguire.Spiders.FxRates;

/// <summary>
/// Free public FX reference-rate spider backed by Frankfurter / ECB (no API key required).
/// Supports multi-currency batch snapshots (<c>rates.latest</c>) and real-time pair lookup (<c>rates.pair</c>).
/// </summary>
[Spider("fx-rates")]
public sealed class FxRatesSpider : Spider
{
    private const string FrankfurterBaseUrl = "https://api.frankfurter.dev/v1/latest";
    private const string DefaultSymbols = "CNY,EUR,JPY,GBP,HKD,SGD,AUD";

    [SpiderOperation("rates.latest", IsOpenApi = true, IsRetryable = true, Description = "Fetches latest ECB reference FX rates for configured target currencies.")]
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

    [SpiderOperation("rates.pair", IsOpenApi = true, IsRetryable = true, Description = "Fetches a single live currency pair rate from Frankfurter / ECB.")]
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

public sealed record FxLatestInput(string BaseCurrency = "USD", string Symbols = "CNY,EUR,JPY,GBP,HKD,SGD,AUD", string? ApiBaseUrl = null);

public sealed record FxPairInput(string BaseCurrency = "USD", string QuoteCurrency = "CNY", string? ApiBaseUrl = null);

public sealed record FxRateRowDto(
    string BaseCurrency,
    string QuoteCurrency,
    decimal Rate,
    string RateDate,
    string Source,
    DateTimeOffset CollectedAtUtc);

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
