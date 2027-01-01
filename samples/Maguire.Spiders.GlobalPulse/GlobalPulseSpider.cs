using System.Globalization;
using System.Text.Json.Serialization;
using Maguire.Abstractions.Models;
using Maguire.Sdk;

namespace Maguire.Spiders.GlobalPulse;

/// <summary>
/// 全球 24 城气象巡检演示爬虫（数据源：Open-Meteo 或本地回环中继）。
/// 专为体验中长耗时运行（默认全程约 60–80 秒）设计，便于从容观察总览大盘、运行详情、
/// 双 Worker 集群拓扑、并发限流槽位与实时落库结果。
/// </summary>
[Spider("global-pulse", DisplayName = "全球城市脉动巡检")]
public sealed class GlobalPulseSpider : Spider
{
    private const string DefaultOpenMeteoEndpoint = "https://api.open-meteo.com/v1/forecast";
    private const int DefaultForecastDays = 3;
    private const int DefaultStepDelayMs = 3200;
    private const int MinStepDelayMs = 0;
    private const int MaxStepDelayMs = 10_000;

    // 内置 24 个全球主要城市（覆盖中国内地 12 城、亚太 6 城、欧洲 3 城、北美 3 城）的真实坐标与 IANA 时区
    private static readonly PulseCitySpec[] _cityCatalog =
    [
        new("Beijing", "北京", "CN", 39.9042, 116.4074, "Asia/Shanghai"),
        new("Shanghai", "上海", "CN", 31.2304, 121.4737, "Asia/Shanghai"),
        new("Guangzhou", "广州", "CN", 23.1291, 113.2644, "Asia/Shanghai"),
        new("Shenzhen", "深圳", "CN", 22.5431, 114.0579, "Asia/Shanghai"),
        new("Hangzhou", "杭州", "CN", 30.2741, 120.1551, "Asia/Shanghai"),
        new("Chengdu", "成都", "CN", 30.5728, 104.0668, "Asia/Shanghai"),
        new("Wuhan", "武汉", "CN", 30.5928, 114.3055, "Asia/Shanghai"),
        new("Xian", "西安", "CN", 34.3416, 108.9398, "Asia/Shanghai"),
        new("Nanjing", "南京", "CN", 32.0603, 118.7969, "Asia/Shanghai"),
        new("Chongqing", "重庆", "CN", 29.4316, 106.9123, "Asia/Shanghai"),
        new("Tianjin", "天津", "CN", 39.0842, 117.2009, "Asia/Shanghai"),
        new("Suzhou", "苏州", "CN", 31.2989, 120.5853, "Asia/Shanghai"),
        new("HongKong", "香港", "APAC", 22.3193, 114.1694, "Asia/Hong_Kong"),
        new("Tokyo", "东京", "APAC", 35.6762, 139.6503, "Asia/Tokyo"),
        new("Seoul", "首尔", "APAC", 37.5665, 126.9780, "Asia/Seoul"),
        new("Singapore", "新加坡", "APAC", 1.3521, 103.8198, "Asia/Singapore"),
        new("Bangkok", "曼谷", "APAC", 13.7563, 100.5018, "Asia/Bangkok"),
        new("Sydney", "悉尼", "APAC", -33.8688, 151.2093, "Australia/Sydney"),
        new("London", "伦敦", "EU", 51.5072, -0.1276, "Europe/London"),
        new("Paris", "巴黎", "EU", 48.8566, 2.3522, "Europe/Paris"),
        new("Frankfurt", "法兰克福", "EU", 50.1109, 8.6821, "Europe/Berlin"),
        new("NewYork", "纽约", "NA", 40.7128, -74.0060, "America/New_York"),
        new("SanFrancisco", "旧金山", "NA", 37.7749, -122.4194, "America/Los_Angeles"),
        new("Toronto", "多伦多", "NA", 43.6532, -79.3832, "America/Toronto"),
    ];

    /// <summary>
    /// 按指定城市子集或全部 24 个默认城市向 Frontier 异步扇出单城采集任务，并写入批次汇总记录。
    /// </summary>
    [SpiderOperation(
        "pulse.tour",
        IsOpenApi = true,
        IsRetryable = true,
        Description = "巡检全球 24 个主要城市实时气象（默认全程约 60–80 秒，适合体验多节点调度、并发限流与实时监控）")]
    public async ValueTask<GlobalPulseBatchSummaryDto> StartTourAsync(
        GlobalPulseTourInput input,
        SpiderContext context,
        CancellationToken ct)
    {
        int forecastDays = Math.Clamp(input.ForecastDays, 1, 7);
        int stepDelayMs = Math.Clamp(input.StepDelayMs, MinStepDelayMs, MaxStepDelayMs);
        IReadOnlyList<PulseCitySpec> targets = ResolveTargetCities(input.Cities);

        DateTimeOffset startedAt = DateTimeOffset.UtcNow;
        // 批次键精确到秒，确保连续发起多次演示巡检时各批次互不覆盖
        string batchKey = startedAt.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);

        foreach (PulseCitySpec city in targets)
        {
            await context.EmitOperationAsync(
                "pulse.city",
                new GlobalPulseCityInput(
                    CityCode: city.Code,
                    ForecastDays: forecastDays,
                    StepDelayMs: stepDelayMs,
                    ApiBaseUrl: input.ApiBaseUrl,
                    BatchKey: batchKey),
                businessKey: $"pulse:{city.Code}:{batchKey}",
                retryPolicy: new RetryPolicy(2, TimeSpan.FromMilliseconds(300), TimeSpan.FromSeconds(1)),
                cancellationToken: ct).ConfigureAwait(false);
        }

        // 单槽位顺序耗时估算（双 Worker 并发时实际总时长约为该值的一半）
        int estimatedSeconds = (int)Math.Ceiling(targets.Count * stepDelayMs / 1000.0);

        GlobalPulseBatchSummaryDto summary = new(
            BatchKey: batchKey,
            CityCount: targets.Count,
            ForecastDays: forecastDays,
            StepDelayMs: stepDelayMs,
            EstimatedDurationSeconds: estimatedSeconds,
            Cities: targets.Select(static c => c.Code).ToArray(),
            StartedAtUtc: startedAt);

        await context.EmitResultAsync(
            summary,
            businessKey: $"pulse:batch:{batchKey}",
            cancellationToken: ct).ConfigureAwait(false);

        return summary;
    }

    /// <summary>
    /// 采集单个全球城市的实时气温、相对湿度、风速、WMO 天气代码及当日最低/最高温预报。
    /// 通过可控的节奏延时（<c>stepDelayMs</c>）让任务在监控大盘与集群槽位中保持清晰可见。
    /// </summary>
    [SpiderOperation(
        "pulse.city",
        IsOpenApi = true,
        IsRetryable = true,
        Description = "采集单个全球城市的实时气温、湿度、风速、WMO天气代码及未来多日预报")]
    public async ValueTask<GlobalPulseCityDto> FetchCityAsync(
        GlobalPulseCityInput input,
        SpiderContext context,
        CancellationToken ct)
    {
        PulseCitySpec city = FindCity(input.CityCode);
        int forecastDays = Math.Clamp(input.ForecastDays, 1, 7);
        int stepDelayMs = Math.Clamp(input.StepDelayMs, MinStepDelayMs, MaxStepDelayMs);
        string endpoint = string.IsNullOrWhiteSpace(input.ApiBaseUrl)
            ? DefaultOpenMeteoEndpoint
            : input.ApiBaseUrl.TrimEnd('/');

        // 将节奏延时拆分为请求前后两段：既错峰平缓出站请求，也让任务持续停留在执行槽位中便于观察
        int preDelayMs = stepDelayMs / 2;
        int postDelayMs = stepDelayMs - preDelayMs;
        if (preDelayMs > 0)
        {
            await Task.Delay(preDelayMs, ct).ConfigureAwait(false);
        }

        string url = string.Create(
            CultureInfo.InvariantCulture,
            $"{endpoint}?latitude={city.Latitude:F4}&longitude={city.Longitude:F4}&current=temperature_2m,relative_humidity_2m,wind_speed_10m,weather_code&daily=temperature_2m_max,temperature_2m_min&timezone={Uri.EscapeDataString(city.TimeZone)}&forecast_days={forecastDays}");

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
                throw new HttpRequestException($"气象接口返回异常状态码 HTTP {resp.StatusCode}（城市：{city.Code}）。");
            }

            payload = await resp.ReadJsonAsync<OpenMeteoPayload>(ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"气象接口返回空 JSON 载荷（城市：{city.Code}）。");
        }

        if (postDelayMs > 0)
        {
            await Task.Delay(postDelayMs, ct).ConfigureAwait(false);
        }

        double todayMin = payload.Daily?.Temperature2mMin is { Length: > 0 } mins ? mins[0] : 0d;
        double todayMax = payload.Daily?.Temperature2mMax is { Length: > 0 } maxs ? maxs[0] : 0d;
        DateTimeOffset collectedAtUtc = DateTimeOffset.UtcNow;
        string batchTag = string.IsNullOrWhiteSpace(input.BatchKey)
            ? collectedAtUtc.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture)
            : input.BatchKey;

        GlobalPulseCityDto result = new(
            CityCode: city.Code,
            CityNameZh: city.NameZh,
            Region: city.Region,
            Latitude: payload.Latitude,
            Longitude: payload.Longitude,
            TimeZone: payload.Timezone ?? city.TimeZone,
            TemperatureC: payload.Current?.Temperature2m ?? 0d,
            HumidityPercent: payload.Current?.RelativeHumidity2m ?? 0d,
            WindSpeedKmh: payload.Current?.WindSpeed10m ?? 0d,
            WeatherCode: payload.Current?.WeatherCode ?? -1,
            TodayMinC: todayMin,
            TodayMaxC: todayMax,
            ForecastDays: forecastDays,
            StepDelayMs: stepDelayMs,
            ObservedAt: payload.Current?.Time ?? collectedAtUtc.ToString("O", CultureInfo.InvariantCulture),
            CollectedAtUtc: collectedAtUtc);

        await context.EmitResultAsync(
            result,
            businessKey: $"pulse:{city.Code}:{batchTag}",
            cancellationToken: ct).ConfigureAwait(false);

        return result;
    }

    /// <summary>
    /// 根据传入的城市编码或中文名筛选目标城市；未传入时返回全部 24 个内置城市。
    /// </summary>
    private static IReadOnlyList<PulseCitySpec> ResolveTargetCities(IReadOnlyList<string>? requested)
    {
        if (requested is null || requested.Count == 0)
        {
            return _cityCatalog;
        }

        List<PulseCitySpec> matched = [];
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);

        foreach (string raw in requested)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            string key = raw.Trim();
            PulseCitySpec? found = _cityCatalog.FirstOrDefault(c =>
                string.Equals(c.Code, key, StringComparison.OrdinalIgnoreCase)
                || string.Equals(c.NameZh, key, StringComparison.OrdinalIgnoreCase));

            if (found is not null && seen.Add(found.Code))
            {
                matched.Add(found);
            }
        }

        if (matched.Count == 0)
        {
            string supported = string.Join(", ", _cityCatalog.Select(static c => c.Code));
            throw new ArgumentException($"未匹配到有效城市，请从内置 24 城中选择：{supported}。", nameof(requested));
        }

        return matched;
    }

    /// <summary>
    /// 按城市编码或中文名查找内置城市定义。
    /// </summary>
    private static PulseCitySpec FindCity(string cityCode)
    {
        if (string.IsNullOrWhiteSpace(cityCode))
        {
            throw new ArgumentException("cityCode 不能为空。", nameof(cityCode));
        }

        string key = cityCode.Trim();
        PulseCitySpec? found = _cityCatalog.FirstOrDefault(c =>
            string.Equals(c.Code, key, StringComparison.OrdinalIgnoreCase)
            || string.Equals(c.NameZh, key, StringComparison.OrdinalIgnoreCase));

        return found ?? throw new ArgumentException($"未知城市编码：{cityCode}，请使用内置 24 城列表中的编码。", nameof(cityCode));
    }
}

/// <summary>内置全球城市元数据（编码、中文名、区域、经纬度、IANA 时区）。</summary>
internal sealed record PulseCitySpec(
    string Code,
    string NameZh,
    string Region,
    double Latitude,
    double Longitude,
    string TimeZone);

/// <summary>全球巡检批量任务入参。</summary>
public sealed record GlobalPulseTourInput(
    IReadOnlyList<string>? Cities = null,
    int ForecastDays = 3,
    int StepDelayMs = 3200,
    string? ApiBaseUrl = null);

/// <summary>单城市气象采集任务入参。</summary>
public sealed record GlobalPulseCityInput(
    string CityCode,
    int ForecastDays = 3,
    int StepDelayMs = 3200,
    string? ApiBaseUrl = null,
    string? BatchKey = null);

/// <summary>全球巡检批次汇总输出 DTO。</summary>
public sealed record GlobalPulseBatchSummaryDto(
    string BatchKey,
    int CityCount,
    int ForecastDays,
    int StepDelayMs,
    int EstimatedDurationSeconds,
    string[] Cities,
    DateTimeOffset StartedAtUtc);

/// <summary>单城市气象实时观测与当日预报输出 DTO。</summary>
public sealed record GlobalPulseCityDto(
    string CityCode,
    string CityNameZh,
    string Region,
    double Latitude,
    double Longitude,
    string TimeZone,
    double TemperatureC,
    double HumidityPercent,
    double WindSpeedKmh,
    int WeatherCode,
    double TodayMinC,
    double TodayMaxC,
    int ForecastDays,
    int StepDelayMs,
    string ObservedAt,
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
