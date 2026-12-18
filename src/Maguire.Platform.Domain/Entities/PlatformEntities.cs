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
    DateTimeOffset UpdatedAtUtc);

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
    DateTimeOffset UpdatedAtUtc);

public sealed record ManagedPlanBinding(
    string PlanId,
    string TenantId,
    string SpiderId,
    string? DataSourceId,
    string? TargetOperation,
    string CreatedBy,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc);

public enum AlertMetricKind
{
    FailureCount = 0,
    DeadTaskCount = 1,
    PriceDropPercent = 2,
}

public sealed record AlertRule(
    string RuleId,
    string TenantId,
    string Name,
    AlertMetricKind MetricKind,
    decimal ThresholdValue,
    string? SpiderId,
    bool IsEnabled,
    DateTimeOffset CreatedAtUtc);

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
    DateTimeOffset CreatedAtUtc);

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
    DateTimeOffset OccurredAtUtc);
