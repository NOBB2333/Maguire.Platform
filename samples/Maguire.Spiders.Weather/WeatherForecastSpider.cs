using System.Globalization;
using System.Text.Json.Serialization;
using Maguire.Abstractions.Models;
using Maguire.Sdk;

namespace Maguire.Spiders.Weather;

/// <summary>
/// Free public weather forecast spider backed by Open-Meteo (no API key required).
/// Supports fan-out city batch crawling (<c>forecast.cities</c>) and single-city real-time lookup (<c>forecast.city</c>).
/// </summary>
[Spider("weather-forecast")]
public sealed class WeatherForecastSpider : Spider
{
    private const string DefaultOpenMeteoEndpoint = "https://api.open-meteo.com/v1/forecast";

    private static readonly CityCoord[] _defaultCities =
    [
        new("Beijing", 39.9042, 116.4074, "Asia/Shanghai"),
        new("Shanghai", 31.2304, 121.4737, "Asia/Shanghai"),
        new("Shenzhen", 22.5431, 114.0579, "Asia/Shanghai"),
        new("Guangzhou", 23.1291, 113.2644, "Asia/Shanghai"),
        new("Hangzhou", 30.2741, 120.1551, "Asia/Shanghai"),
        new("Chengdu", 30.5728, 104.0668, "Asia/Shanghai"),
        new("Tokyo", 35.6762, 139.6503, "Asia/Tokyo"),
        new("London", 51.5072, -0.1276, "Europe/London"),
    ];

    [SpiderOperation("forecast.cities", IsOpenApi = true, IsRetryable = true, Description = "Fans out weather forecast collection tasks for configured or default global cities.")]
    public async ValueTask<WeatherBatchSummaryDto> CrawlCitiesAsync(
        WeatherCitiesInput input,
        SpiderContext context,
        CancellationToken ct)
    {
        int days = input.ForecastDays is >= 1 and <= 7 ? input.ForecastDays : 3;
        IReadOnlyList<CityCoord> targets = input.Cities is { Count: > 0 }
            ? input.Cities
            : _defaultCities;

        string batchDate = DateTimeOffset.UtcNow.ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture);
        foreach (CityCoord city in targets)
        {
            await context.EmitOperationAsync(
                "forecast.city",
                new WeatherCityInput(city.City, city.Latitude, city.Longitude, city.TimeZone, days, input.ApiBaseUrl),
                businessKey: $"weather:{city.City.ToLowerInvariant()}:{batchDate}",
                retryPolicy: new RetryPolicy(2, TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(1)),
                cancellationToken: ct).ConfigureAwait(false);
        }

        WeatherBatchSummaryDto summary = new(
            BatchKey: batchDate,
            CityCount: targets.Count,
            ForecastDays: days,
            Cities: targets.Select(static c => c.City).ToArray());

        await context.EmitResultAsync(summary, businessKey: $"weather:batch:{batchDate}", cancellationToken: ct)
            .ConfigureAwait(false);
        return summary;
    }

    [SpiderOperation("forecast.city", IsOpenApi = true, IsRetryable = true, Description = "Fetches current weather and multi-day forecast for a single city from Open-Meteo.")]
    public async ValueTask<WeatherForecastDto> FetchCityAsync(
        WeatherCityInput input,
        SpiderContext context,
        CancellationToken ct)
    {
        int days = input.ForecastDays is >= 1 and <= 7 ? input.ForecastDays : 3;
        string tz = string.IsNullOrWhiteSpace(input.TimeZone) ? "auto" : input.TimeZone;
        string endpoint = string.IsNullOrWhiteSpace(input.ApiBaseUrl) ? DefaultOpenMeteoEndpoint : input.ApiBaseUrl.TrimEnd('/');
        string url = string.Create(
            CultureInfo.InvariantCulture,
            $"{endpoint}?latitude={input.Latitude:F4}&longitude={input.Longitude:F4}&current=temperature_2m,relative_humidity_2m,wind_speed_10m,weather_code&daily=temperature_2m_max,temperature_2m_min&timezone={Uri.EscapeDataString(tz)}&forecast_days={days}");

        RequestTarget target = RequestTarget.ForSource(
            context.DefaultSourceId,
            url,
            context.Session.Id,
            context.DefaultAuthorizationScope);

        OpenMeteoPayload payload;
        using (SpiderResponse resp = await context.Http.SendAsync(
            target,
            static builder => builder.WithMethod("GET").WithHeader("Accept", "application/json"),
            ct).ConfigureAwait(false))
        {
            if (resp.StatusCode != 200)
            {
                throw new HttpRequestException($"Open-Meteo returned HTTP {resp.StatusCode} for {input.City}.");
            }

            payload = await resp.ReadJsonAsync<OpenMeteoPayload>(ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"Open-Meteo payload was null for {input.City}.");
        }

        List<DailyRangeDto> forecast = [];
        if (payload.Daily?.Time is { Length: > 0 } dates)
        {
            double[] maxArr = payload.Daily.Temperature2mMax ?? [];
            double[] minArr = payload.Daily.Temperature2mMin ?? [];
            for (int i = 0; i < dates.Length; i++)
            {
                double maxTemp = i < maxArr.Length ? maxArr[i] : 0d;
                double minTemp = i < minArr.Length ? minArr[i] : 0d;
                forecast.Add(new DailyRangeDto(dates[i], minTemp, maxTemp));
            }
        }

        WeatherForecastDto result = new(
            City: input.City,
            Latitude: payload.Latitude,
            Longitude: payload.Longitude,
            TimeZone: payload.Timezone ?? tz,
            ObservedAt: payload.Current?.Time ?? DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
            TemperatureC: payload.Current?.Temperature2m ?? 0d,
            HumidityPct: payload.Current?.RelativeHumidity2m ?? 0d,
            WindSpeedKmh: payload.Current?.WindSpeed10m ?? 0d,
            WeatherCode: payload.Current?.WeatherCode ?? -1,
            Condition: DescribeWmoCode(payload.Current?.WeatherCode ?? -1),
            Forecast: forecast,
            Source: "open-meteo.com",
            CollectedAtUtc: DateTimeOffset.UtcNow);

        await context.EmitResultAsync(
            result,
            businessKey: $"weather:{input.City.ToLowerInvariant()}",
            cancellationToken: ct).ConfigureAwait(false);
        return result;
    }

    private static string DescribeWmoCode(int code) => code switch
    {
        0 => "Clear sky",
        1 or 2 or 3 => "Partly cloudy",
        45 or 48 => "Fog",
        51 or 53 or 55 => "Drizzle",
        61 or 63 or 65 => "Rain",
        71 or 73 or 75 or 77 => "Snow",
        80 or 81 or 82 => "Rain showers",
        95 or 96 or 99 => "Thunderstorm",
        _ => "Unknown",
    };
}

public sealed record CityCoord(string City, double Latitude, double Longitude, string TimeZone = "auto");

public sealed record WeatherCitiesInput(int ForecastDays = 3, IReadOnlyList<CityCoord>? Cities = null, string? ApiBaseUrl = null);

public sealed record WeatherCityInput(string City, double Latitude, double Longitude, string TimeZone = "auto", int ForecastDays = 3, string? ApiBaseUrl = null);

public sealed record WeatherBatchSummaryDto(string BatchKey, int CityCount, int ForecastDays, string[] Cities);

public sealed record DailyRangeDto(string Date, double MinC, double MaxC);

public sealed record WeatherForecastDto(
    string City,
    double Latitude,
    double Longitude,
    string TimeZone,
    string ObservedAt,
    double TemperatureC,
    double HumidityPct,
    double WindSpeedKmh,
    int WeatherCode,
    string Condition,
    IReadOnlyList<DailyRangeDto> Forecast,
    string Source,
    DateTimeOffset CollectedAtUtc);

internal sealed record OpenMeteoPayload(
    [property: JsonPropertyName("latitude")] double Latitude,
    [property: JsonPropertyName("longitude")] double Longitude,
    [property: JsonPropertyName("timezone")] string? Timezone,
    [property: JsonPropertyName("current")] OpenMeteoCurrent? Current,
    [property: JsonPropertyName("daily")] OpenMeteoDaily? Daily);

internal sealed record OpenMeteoCurrent(
    [property: JsonPropertyName("time")] string? Time,
    [property: JsonPropertyName("temperature_2m")] double Temperature2m,
    [property: JsonPropertyName("relative_humidity_2m")] double RelativeHumidity2m,
    [property: JsonPropertyName("wind_speed_10m")] double WindSpeed10m,
    [property: JsonPropertyName("weather_code")] int WeatherCode);

internal sealed record OpenMeteoDaily(
    [property: JsonPropertyName("time")] string[]? Time,
    [property: JsonPropertyName("temperature_2m_max")] double[]? Temperature2mMax,
    [property: JsonPropertyName("temperature_2m_min")] double[]? Temperature2mMin);
