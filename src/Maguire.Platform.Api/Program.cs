using System.Text.Json;
using System.Text.Json.Serialization;
using Maguire.Platform.Api;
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

builder.Services.AddSingleton(new PlatformDatabaseOptions
{
    Provider = settings.DbProvider,
    ConnectionString = settings.ConnectionString,
});
builder.Services.AddSingleton<SqlSugarPlatformDbContext>();
builder.Services.AddSingleton<IPlatformRepository, SqlSugarPlatformRepository>();
builder.Services.AddSingleton<IEcommerceResultRepository, SqlSugarEcommerceResultRepository>();

builder.Services.AddSingleton<IPasswordHasher, Pbkdf2PasswordHasher>();
builder.Services.AddSingleton(new PlatformAuthOptions
{
    SigningSecret = settings.TokenSigningSecret,
});
builder.Services.AddSingleton<ITokenService, HmacBearerTokenService>();
builder.Services.AddSingleton<IDataSourceSecretService>(
    new AesGcmDataSourceSecretService(settings.TokenSigningSecret, settings.DataSourceSecrets));

builder.Services.AddSingleton(new MaguireRuntimeConnectionOptions
{
    BaseAddress = settings.RuntimeBaseUrl,
    BearerToken = settings.RuntimeBearerToken,
    ApiKey = settings.RuntimeApiKey,
});
builder.Services.AddSingleton<IRuntimeControlGateway, MaguireSdkRuntimeGateway>();

builder.Services.AddSingleton<PlatformAuthService>();
builder.Services.AddSingleton<DataSourceGovernanceService>();
builder.Services.AddSingleton<SpiderArtifactService>();
builder.Services.AddSingleton<RunAndPlanManagementService>();
builder.Services.AddSingleton<ClusterObservabilityService>();
builder.Services.AddSingleton(sp => new AlertAndWebhookIngestionService(
    sp.GetRequiredService<IPlatformRepository>(),
    sp.GetRequiredService<IEcommerceResultRepository>(),
    sp.GetRequiredService<IRuntimeControlGateway>(),
    settings.WebhookSecret,
    trustedCallbackUrisProvider: () => ResolveTrustedWebhookCallbackUris(sp, settings.PublicBaseUrl)));
builder.Services.AddSingleton<BusinessResultQueryAndExportService>();

WebApplication app = builder.Build();

using (IServiceScope initScope = app.Services.CreateScope())
{
    IPlatformRepository repo = initScope.ServiceProvider.GetRequiredService<IPlatformRepository>();
    await repo.EnsureInitializedAsync().ConfigureAwait(false);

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

app.UsePlatformBearerAuth();
app.UsePlatformStrictJsonValidation();
app.MapPlatformApiEndpoints();

if (!string.IsNullOrWhiteSpace(settings.WebDistPath) && Directory.Exists(settings.WebDistPath))
{
    PhysicalFileProvider distProvider = new(Path.GetFullPath(settings.WebDistPath));
    app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = distProvider });
    app.UseStaticFiles(new StaticFileOptions { FileProvider = distProvider });
    app.MapFallback(async ctx =>
    {
        if (ctx.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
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
