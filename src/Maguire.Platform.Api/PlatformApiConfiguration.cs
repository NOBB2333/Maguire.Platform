using Maguire.Platform.Domain.Security;
using Maguire.Platform.Infrastructure.Persistence;

namespace Maguire.Platform.Api;

public sealed class PlatformSeedUserConfig
{
    public required string Username { get; init; }
    public required string DisplayName { get; init; }
    public required string Password { get; init; }
    public PlatformRole Role { get; init; } = PlatformRole.TenantOperator;
    public required string TenantId { get; init; }
}

public sealed class PlatformServerSettings
{
    public PlatformDbProvider DbProvider { get; init; } = PlatformDbProvider.PostgreSql;
    public required string ConnectionString { get; init; }
    public required Uri RuntimeBaseUrl { get; init; }
    public string? RuntimeBearerToken { get; init; }
    public string? RuntimeApiKey { get; init; }
    public required string TokenSigningSecret { get; init; }
    public required string WebhookSecret { get; init; }
    public string? WebDistPath { get; init; }
    public string? PublicBaseUrl { get; init; }
    public bool PrintReadyJson { get; init; }
    public IReadOnlyList<PlatformSeedUserConfig> SeedUsers { get; init; } = [];
    public IReadOnlyDictionary<string, string> DataSourceSecrets { get; init; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    public bool EcommerceEnabled { get; init; }
    public string? SharedPackagesDirectory { get; init; }
    public bool MetricSamplingEnabled { get; init; } = true;
    public int MetricSamplingIntervalSeconds { get; init; } = 60;
    public int MetricRetentionDays { get; init; } = 14;
    public int ShortCacheTtlSeconds { get; init; } = 5;
}
