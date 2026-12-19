using Maguire.Platform.Domain.Security;

namespace Maguire.Platform.Domain.Entities;

public sealed record PlatformUser(
    string UserId,
    string Username,
    string DisplayName,
    string PasswordHash,
    string PasswordSalt,
    PlatformRole Role,
    string TenantId,
    bool IsActive,
    DateTimeOffset CreatedAtUtc);

public sealed record PlatformRoleRecord(
    string RoleName,
    string Description,
    IReadOnlyList<string> Permissions,
    DateTimeOffset UpdatedAtUtc);

public sealed record AuthorizedDataSource(
    string DataSourceId,
    string TenantId,
    string Name,
    IReadOnlyList<string> AllowedDomains,
    int MaxConcurrency,
    double MaxRequestsPerSecond,
    string ProtocolAuthorizationNote,
    long PolicyRevision,
    bool IsActive,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    string? SecretRef = null,
    bool HasSigningSecret = false);

public sealed record SpiderArtifactRegistration(
    string ArtifactId,
    string TenantId,
    string PackageId,
    string Version,
    string ContentHash,
    string SpiderId,
    string SourcePath,
    string LifecycleState,
    bool IsDefaultActive,
    long Revision,
    string RegisteredBy,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    string RuntimeId = "default",
    IReadOnlyList<string>? SpiderIds = null);

public sealed record ManagedRunBinding(
    string RunId,
    string TenantId,
    string SolutionId,
    string SpiderId,
    string SpiderVersion,
    string? DataSourceId,
    string State,
    bool IsInputSealed,
    string CreatedBy,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    string RuntimeId = "default",
    string? SourceKind = null,
    string? PlanId = null);

public sealed record ManagedPlanBinding(
    string PlanId,
    string TenantId,
    string SpiderId,
    string? DataSourceId,
    string? TargetOperation,
    string CreatedBy,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    string RuntimeId = "default");

public enum AlertMetricKind
{
    FailureCount = 0,
    DeadTaskCount = 1,
    PriceDropPercent = 2,
    WorkerOffline = 3,
    PlanFailed = 4,
    PluginLoadFailed = 5,
    DeliveryFailed = 6,
}

public sealed record AlertRule(
    string RuleId,
    string TenantId,
    string Name,
    AlertMetricKind MetricKind,
    decimal ThresholdValue,
    string? SpiderId,
    bool IsEnabled,
    DateTimeOffset CreatedAtUtc,
    string? RuntimeId = null,
    int WindowSeconds = 300,
    bool DistinctTargetsOnly = true);

public sealed record AlertIncident(
    string IncidentId,
    string RuleId,
    string TenantId,
    string? RunId,
    string? TaskId,
    string Severity,
    string Message,
    string PayloadJson,
    bool Acknowledged,
    DateTimeOffset CreatedAtUtc,
    string RuntimeId = "default",
    string TargetKey = "",
    string Status = "Open",
    int OccurrenceCount = 1,
    DateTimeOffset? FirstOccurredAtUtc = null,
    DateTimeOffset? LastOccurredAtUtc = null,
    string? AcknowledgedBy = null,
    DateTimeOffset? AcknowledgedAtUtc = null,
    DateTimeOffset? ResolvedAtUtc = null)
{
    public DateTimeOffset? FirstSeenAtUtc => FirstOccurredAtUtc ?? CreatedAtUtc;
    public DateTimeOffset? LastSeenAtUtc => LastOccurredAtUtc ?? CreatedAtUtc;
    public string? TargetId => string.IsNullOrWhiteSpace(TargetKey) ? null : TargetKey;
    public string? TargetKind =>
        !string.IsNullOrWhiteSpace(TaskId) ? "task"
        : !string.IsNullOrWhiteSpace(RunId) ? "run"
        : null;
}

public sealed record OperationAuditEntry(
    string AuditId,
    string TenantId,
    string ActorUserId,
    string ActorUsername,
    string Action,
    string ResourceType,
    string ResourceId,
    string DetailJson,
    bool Succeeded,
    DateTimeOffset OccurredAtUtc,
    string RuntimeId = "default");

public sealed record RuntimeConnection(
    string RuntimeId,
    string Name,
    string BaseUrl,
    string AuthKind,
    string? EncryptedCredential,
    string? CredentialRef,
    bool IsEnabled,
    bool IsDefault,
    DateTimeOffset? LastTestedAtUtc,
    string? LastHealthState,
    string? CachedCapabilitiesJson,
    DateTimeOffset UpdatedAtUtc);

public sealed record MetricBucket(
    string BucketId,
    string RuntimeId,
    string TenantId,
    string MetricName,
    string DimensionKey,
    DateTimeOffset BucketStartUtc,
    int SampleCount,
    double LastValue,
    double MinValue,
    double MaxValue,
    double? DeltaValue);

public sealed record AlertWindowEvent(
    string EventKey,
    string RuntimeId,
    string TenantId,
    string RuleId,
    string GroupKey,
    string DistinctEntityId,
    string EventId,
    DateTimeOffset OccurredAtUtc);

public sealed record MonitoringSettingsRecord(
    bool MetricSamplingEnabled,
    int SamplingIntervalSeconds,
    int MetricRetentionDays,
    int ShortCacheTtlSeconds,
    DateTimeOffset UpdatedAtUtc);
