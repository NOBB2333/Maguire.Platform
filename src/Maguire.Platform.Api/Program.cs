using System.Text.Json;
using System.Text.Json.Serialization;
using Maguire.Platform.Api;
using Maguire.Platform.Application.Contracts;
using Maguire.Platform.Application.Ports;
using Maguire.Platform.Application.Services;
using Maguire.Platform.Infrastructure.Persistence;
using Maguire.Platform.Infrastructure.Runtime;
using Maguire.Platform.Infrastructure.Security;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.FileProviders;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

PlatformServerSettings settings = ResolveSettings(builder.Configuration, args);

builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
});
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();

builder.Services.AddSingleton(new EcommerceSolutionOptions
{
    Enabled = settings.EcommerceEnabled,
});

builder.Services.AddSingleton(new PlatformDatabaseOptions
{
    Provider = settings.DbProvider,
    ConnectionString = settings.ConnectionString,
    EcommerceEnabled = settings.EcommerceEnabled,
});
builder.Services.AddSingleton<SqlSugarPlatformDbContext>();
builder.Services.AddSingleton<IPlatformRepository, SqlSugarPlatformRepository>();
builder.Services.AddSingleton<IOpenApiRepository, SqlSugarOpenApiRepository>();
builder.Services.AddSingleton<IEcommerceResultRepository, SqlSugarEcommerceResultRepository>();

builder.Services.AddSingleton<IPasswordHasher, Pbkdf2PasswordHasher>();
builder.Services.AddSingleton(new PlatformAuthOptions
{
    SigningSecret = settings.TokenSigningSecret,
});
builder.Services.AddSingleton<ITokenService, HmacBearerTokenService>();
AesGcmDataSourceSecretService secretService = new(settings.TokenSigningSecret, settings.DataSourceSecrets);
builder.Services.AddSingleton<IDataSourceSecretService>(secretService);
builder.Services.AddSingleton(secretService);

builder.Services.AddSingleton(new MaguireRuntimeConnectionOptions
{
    BaseAddress = settings.RuntimeBaseUrl,
    BearerToken = settings.RuntimeBearerToken,
    ApiKey = settings.RuntimeApiKey,
});
builder.Services.AddSingleton<MultiRuntimeGatewayProvider>();
builder.Services.AddSingleton<IRuntimeGatewayProvider>(sp => sp.GetRequiredService<MultiRuntimeGatewayProvider>());
builder.Services.AddSingleton<IRuntimeControlGateway>(sp => sp.GetRequiredService<MultiRuntimeGatewayProvider>().GetGateway(PlatformRuntimeContext.DefaultRuntimeId));

builder.Services.AddSingleton<IPlatformShortCache>(sp => new InMemoryPlatformShortCache(defaultTtlSeconds: settings.ShortCacheTtlSeconds));
builder.Services.AddSingleton<IMonitoringSettingsProvider>(sp => new InMemoryMonitoringSettingsProvider(
    sp.GetRequiredService<IPlatformShortCache>(),
    initialSamplingEnabled: settings.MetricSamplingEnabled,
    initialIntervalSeconds: settings.MetricSamplingIntervalSeconds,
    initialRetentionDays: settings.MetricRetentionDays,
    initialCacheTtlSeconds: settings.ShortCacheTtlSeconds));
builder.Services.AddSingleton<ICustomerCallMetricsReader, OpenApiCallMetricsReader>();
builder.Services.AddSingleton<ICustomerRateLimiter, DotNetFixedWindowCustomerRateLimiter>();
builder.Services.AddSingleton(sp => new CustomerOpenApiService(
    sp.GetRequiredService<IOpenApiRepository>(),
    sp.GetRequiredService<IPlatformRepository>(),
    sp.GetRequiredService<IRuntimeGatewayProvider>(),
    rateLimiter: sp.GetRequiredService<ICustomerRateLimiter>(),
    secretService: sp.GetRequiredService<IDataSourceSecretService>()));

builder.Services.AddSingleton<PlatformAuthService>();
builder.Services.AddSingleton<PlatformRuntimeRegistryService>();
builder.Services.AddSingleton(sp => new PlatformSettingsService(
    sp.GetRequiredService<IPlatformRepository>(),
    sp.GetRequiredService<IPasswordHasher>(),
    sp.GetRequiredService<IMonitoringSettingsProvider>(),
    sp.GetRequiredService<IRuntimeGatewayProvider>(),
    sp.GetRequiredService<PlatformAuthService>()));
builder.Services.AddSingleton<MetricBucketSamplerService>();
builder.Services.AddHostedService<MetricBucketSamplerHostedService>();
builder.Services.AddSingleton<DataSourceGovernanceService>();
builder.Services.AddSingleton(sp => new SpiderArtifactService(
    sp.GetRequiredService<IPlatformRepository>(),
    sp.GetRequiredService<IRuntimeControlGateway>(),
    sp.GetRequiredService<IRuntimeGatewayProvider>(),
    sp.GetRequiredService<IPlatformShortCache>(),
    settings.SharedPackagesDirectory));
builder.Services.AddSingleton<RunAndPlanManagementService>();
builder.Services.AddSingleton(sp => new ClusterObservabilityService(
    sp.GetRequiredService<IPlatformRepository>(),
    sp.GetRequiredService<IRuntimeControlGateway>(),
    sp.GetRequiredService<IRuntimeGatewayProvider>(),
    sp.GetRequiredService<IPlatformShortCache>(),
    sp.GetRequiredService<ICustomerCallMetricsReader>(),
    ecommerceEnabled: settings.EcommerceEnabled));
builder.Services.AddSingleton(sp => new AlertAndWebhookIngestionService(
    sp.GetRequiredService<IPlatformRepository>(),
    sp.GetRequiredService<IEcommerceResultRepository>(),
    sp.GetRequiredService<IRuntimeControlGateway>(),
    settings.WebhookSecret,
    trustedCallbackUrisProvider: () => ResolveTrustedWebhookCallbackUris(sp, settings.PublicBaseUrl),
    ecommerceEnabled: settings.EcommerceEnabled,
    gatewayProvider: sp.GetRequiredService<IRuntimeGatewayProvider>()));
builder.Services.AddSingleton<BusinessResultQueryAndExportService>();

WebApplication app = builder.Build();

using (IServiceScope initScope = app.Services.CreateScope())
{
    IPlatformRepository repo = initScope.ServiceProvider.GetRequiredService<IPlatformRepository>();
    await repo.EnsureInitializedAsync().ConfigureAwait(false);

    Maguire.Platform.Domain.Entities.MonitoringSettingsRecord? persistedMonitoring =
        await repo.GetMonitoringSettingsAsync().ConfigureAwait(false);
    if (persistedMonitoring is not null)
    {
        initScope.ServiceProvider
            .GetRequiredService<IMonitoringSettingsProvider>()
            .ApplyPersistedSettings(persistedMonitoring);
    }

    MultiRuntimeGatewayProvider runtimeProvider = initScope.ServiceProvider.GetRequiredService<MultiRuntimeGatewayProvider>();
    await runtimeProvider.SeedDefaultRuntimeIfMissingAsync().ConfigureAwait(false);

    PlatformAuthService authService = initScope.ServiceProvider.GetRequiredService<PlatformAuthService>();
    foreach (PlatformSeedUserConfig seed in settings.SeedUsers)
    {
        await authService.SeedUserIfMissingAsync(
            seed.Username,
            seed.DisplayName,
            seed.Password,
            seed.Role,
            seed.TenantId).ConfigureAwait(false);
    }
}

app.UsePlatformRuntimeContext();
app.UsePlatformBearerAuth();
app.UsePlatformStrictJsonValidation();
app.MapPlatformApiEndpoints(ecommerceEnabled: settings.EcommerceEnabled);

if (!string.IsNullOrWhiteSpace(settings.WebDistPath) && Directory.Exists(settings.WebDistPath))
{
    PhysicalFileProvider distProvider = new(Path.GetFullPath(settings.WebDistPath));
    app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = distProvider });
    app.UseStaticFiles(new StaticFileOptions { FileProvider = distProvider });
    app.MapFallback(async ctx =>
    {
        if (ctx.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase) ||
            ctx.Request.Path.StartsWithSegments("/openapi", StringComparison.OrdinalIgnoreCase) ||
            ctx.Request.Path.StartsWithSegments("/scalar", StringComparison.OrdinalIgnoreCase))
        {
            ctx.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        string indexPath = Path.Combine(Path.GetFullPath(settings.WebDistPath), "index.html");
        if (File.Exists(indexPath))
        {
            ctx.Response.ContentType = "text/html; charset=utf-8";
            await ctx.Response.SendFileAsync(indexPath, ctx.RequestAborted).ConfigureAwait(false);
        }
        else
        {
            ctx.Response.StatusCode = StatusCodes.Status404NotFound;
        }
    });
}

await app.StartAsync().ConfigureAwait(false);

if (settings.PrintReadyJson)
{
    IServerAddressesFeature? addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>();
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        @event = "ready",
        service = "Maguire.Platform.Api",
        httpUrl = addresses?.Addresses.FirstOrDefault(),
    }));
}

await app.WaitForShutdownAsync().ConfigureAwait(false);

static PlatformServerSettings ResolveSettings(IConfiguration config, string[] args)
{
    string providerRaw = config["Platform:DbProvider"] ?? "postgres";
    PlatformDbProvider provider = string.Equals(providerRaw, "sqlite", StringComparison.OrdinalIgnoreCase)
        ? PlatformDbProvider.Sqlite
        : PlatformDbProvider.PostgreSql;

    string connStr = config["Platform:ConnectionString"]
        ?? throw new InvalidOperationException("Platform:ConnectionString must be configured.");
    string runtimeUrl = config["Platform:RuntimeBaseUrl"]
        ?? throw new InvalidOperationException("Platform:RuntimeBaseUrl must be configured.");
    string signingSecret = config["Platform:TokenSigningSecret"]
        ?? throw new InvalidOperationException("Platform:TokenSigningSecret must be configured (minimum 16 characters).");
    string webhookSecret = config["Platform:WebhookSecret"]
        ?? throw new InvalidOperationException("Platform:WebhookSecret must be configured.");

    List<PlatformSeedUserConfig> seedUsers = [];
    string? seedJson = config["Platform:SeedUsersJson"];
    if (!string.IsNullOrWhiteSpace(seedJson))
    {
        JsonSerializerOptions seedOptions = new(JsonSerializerDefaults.Web);
        seedOptions.Converters.Add(new JsonStringEnumConverter());
        PlatformSeedUserConfig[]? parsed = JsonSerializer.Deserialize<PlatformSeedUserConfig[]>(seedJson, seedOptions);
        if (parsed is not null)
        {
            seedUsers.AddRange(parsed);
        }
    }
    else
    {
        config.GetSection("Platform:SeedUsers").Bind(seedUsers);
    }

    string? webDistPath = config["Platform:WebDistPath"];
    if (string.IsNullOrWhiteSpace(webDistPath))
    {
        string candidate = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "web", "dist"));
        if (Directory.Exists(candidate))
        {
            webDistPath = candidate;
        }
    }

    bool printReady = args.Contains("--print-ready-json", StringComparer.OrdinalIgnoreCase) ||
                      string.Equals(config["Platform:PrintReadyJson"], "true", StringComparison.OrdinalIgnoreCase);

    Dictionary<string, string> dsSecrets = new(StringComparer.OrdinalIgnoreCase);
    string? dsSecretsJson = config["Platform:DataSourceSecretsJson"];
    if (!string.IsNullOrWhiteSpace(dsSecretsJson))
    {
        Dictionary<string, string>? parsedSecrets = JsonSerializer.Deserialize<Dictionary<string, string>>(dsSecretsJson);
        if (parsedSecrets is not null)
        {
            foreach ((string k, string v) in parsedSecrets)
            {
                dsSecrets[k] = v;
            }
        }
    }
    else
    {
        config.GetSection("Platform:DataSourceSecrets").Bind(dsSecrets);
    }

    // P14: Unified feature toggle — strictly default FALSE for generic deployments!
    bool ecommerceEnabled = bool.TryParse(config["Solutions:Ecommerce:Enabled"], out bool parsedEcom) && parsedEcom;
    bool samplingEnabled = !bool.TryParse(config["Platform:Monitoring:MetricSamplingEnabled"], out bool parsedSamp) || parsedSamp;
    int samplingInterval = int.TryParse(config["Platform:Monitoring:SamplingIntervalSeconds"], out int parsedInterval)
        ? Math.Clamp(parsedInterval, 10, 3600)
        : 60;
    int retentionDays = int.TryParse(config["Platform:Monitoring:MetricRetentionDays"], out int parsedRet)
        ? Math.Clamp(parsedRet, 1, 365)
        : 14;
    int cacheTtl = int.TryParse(config["Platform:Monitoring:ShortCacheTtlSeconds"], out int parsedCache)
        ? Math.Clamp(parsedCache, 1, 10)
        : 5;

    return new PlatformServerSettings
    {
        DbProvider = provider,
        ConnectionString = connStr,
        RuntimeBaseUrl = new Uri(runtimeUrl, UriKind.Absolute),
        RuntimeBearerToken = config["Platform:RuntimeBearerToken"],
        RuntimeApiKey = config["Platform:RuntimeApiKey"],
        TokenSigningSecret = signingSecret,
        WebhookSecret = webhookSecret,
        WebDistPath = webDistPath,
        PublicBaseUrl = config["Platform:PublicBaseUrl"] ?? config["MAGUIRE_PLATFORM_PUBLIC_URL"],
        PrintReadyJson = printReady,
        SeedUsers = seedUsers,
        DataSourceSecrets = dsSecrets,
        EcommerceEnabled = ecommerceEnabled,
        SharedPackagesDirectory = config["Platform:SharedPackagesDirectory"],
        MetricSamplingEnabled = samplingEnabled,
        MetricSamplingIntervalSeconds = samplingInterval,
        MetricRetentionDays = retentionDays,
        ShortCacheTtlSeconds = cacheTtl,
    };
}

static IReadOnlyList<Uri> ResolveTrustedWebhookCallbackUris(IServiceProvider sp, string? publicBaseUrl)
{
    List<Uri> uris = [];
    if (!string.IsNullOrWhiteSpace(publicBaseUrl) &&
        Uri.TryCreate(publicBaseUrl.Trim(), UriKind.Absolute, out Uri? pub) &&
        (pub.Scheme == Uri.UriSchemeHttp || pub.Scheme == Uri.UriSchemeHttps))
    {
        UriBuilder ub = new(pub)
        {
            Path = "/api/platform/v1/webhooks/maguire",
            Query = string.Empty,
            Fragment = string.Empty,
        };
        uris.Add(ub.Uri);
    }

    IServerAddressesFeature? addresses = sp.GetService<IServer>()?.Features.Get<IServerAddressesFeature>();
    if (addresses is not null)
    {
        foreach (string addr in addresses.Addresses)
        {
            if (!Uri.TryCreate(addr, UriKind.Absolute, out Uri? bound) ||
                (bound.Scheme != Uri.UriSchemeHttp && bound.Scheme != Uri.UriSchemeHttps))
            {
                continue;
            }

            UriBuilder ub = new(bound)
            {
                Path = "/api/platform/v1/webhooks/maguire",
                Query = string.Empty,
                Fragment = string.Empty,
            };
            if (string.IsNullOrWhiteSpace(publicBaseUrl))
            {
                if (string.Equals(ub.Host, "0.0.0.0", StringComparison.Ordinal))
                {
                    ub.Host = "127.0.0.1";
                }
                else if (string.Equals(ub.Host, "[::]", StringComparison.Ordinal) ||
                         string.Equals(ub.Host, "::", StringComparison.Ordinal))
                {
                    ub.Host = "[::1]";
                }
            }

            uris.Add(ub.Uri);
        }
    }

    return uris;
}

public partial class Program;
