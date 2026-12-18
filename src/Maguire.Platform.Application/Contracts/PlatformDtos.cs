using System.Text.Json;
using Maguire.Platform.Domain.Entities;
using Maguire.Platform.Domain.Security;

namespace Maguire.Platform.Application.Contracts;

public sealed record IssuedTokenResult(
    string AccessToken,
    string TokenType,
    DateTimeOffset ExpiresAtUtc,
    PlatformUserSummary User);

public sealed record PlatformUserSummary(
    string UserId,
    string Username,
    string DisplayName,
    string Role,
    string TenantId,
    IReadOnlyList<string> Permissions);

public sealed record LoginRequest(string Username, string Password);

public sealed record CreateUserRequest(
    string Username,
    string DisplayName,
    string Password,
    PlatformRole Role,
    string TenantId);

public sealed record RegisterDataSourceRequest(
    string DataSourceId,
    string TenantId,
    string Name,
    IReadOnlyList<string> AllowedDomains,
    int MaxConcurrency,
    double MaxRequestsPerSecond,
    string ProtocolAuthorizationNote,
    string? SecretRef = null,
    string? SigningSecret = null);

public sealed record DeploySpiderRequest(
    string SourcePath,
    string? TenantId = null,
    bool Activate = true,
    string? ActivationMode = null);

public sealed record ControlSpiderVersionRequest(
    string? ActivationMode = null,
    string? Reason = null);

public sealed record LaunchRunRequest(
    string SpiderId,
    string? TenantId = null,
    string? SolutionId = null,
    string? SpiderVersion = null,
    string? DataSourceId = null,
    bool SealInput = false,
    string? IdempotencyKey = null,
    IReadOnlyList<RuntimeTaskSubmissionDto>? Tasks = null);

public sealed record SubmitTasksRequest(
    IReadOnlyList<RuntimeTaskSubmissionDto> Tasks,
    bool Seal = false);

public sealed record ControlRunRequest(
    string? Mode = null,
    long? ExpectedRevision = null,
    string? IdempotencyKey = null);

public sealed record ReplayTaskRequest(string? Reason = null, string? RunId = null);

public sealed record CreateAlertRuleRequest(
    string RuleId,
    string? TenantId,
    string Name,
    AlertMetricKind MetricKind,
    decimal ThresholdValue,
    string? SpiderId = null,
    bool IsEnabled = true);

public sealed record CreatePlatformSubscriptionRequest(
    string SubscriptionId,
    string? TenantId,
    string Destination,
    string? SecretRef,
    string? EventTypeFilter,
    bool IsActive = true);

public sealed record ProductQueryFilter(
    string TenantId,
    string? Category = null,
    string? Sku = null,
    decimal? MinPrice = null,
    decimal? MaxPrice = null,
    bool? InStock = null,
    int Page = 1,
    int PageSize = 50);

public sealed record PagedPlatformResult<T>(
    IReadOnlyList<T> Items,
    long TotalCount,
    int Page,
    int PageSize);

public sealed record RuntimeResourcePolicyDto(
    string Scope,
    string ScopeId,
    long PolicyRevision,
    int MaxConcurrency,
    double? MaxRequestsPerSecond,
    long? MaxBufferedBytes,
    string EnforcementState,
    int ActiveConcurrency,
    int FrozenConcurrency);

public sealed record RuntimeSpiderVersionDto(
    string PackageId,
    string Version,
    string ContentHash,
    string SdkVersion,
    IReadOnlyList<string> SpiderIds,
    string State,
    bool IsDefaultActive,
    long Revision,
    DateTimeOffset UpdatedAtUtc);

public sealed record RuntimeSpiderOperationDto(
    string OperationId,
    string InputType,
    string OutputType,
    bool HasTypedInput,
    bool HasTypedOutput,
    bool IsOpenApi,
    bool IsRetryable,
    string? Description);

public sealed record RuntimeSpiderOperationsDto(
    string SpiderId,
    string ActivePackageId,
    string ActiveVersion,
    string ContentHash,
    IReadOnlyList<RuntimeSpiderOperationDto> Operations,
    IReadOnlyList<string> HandlerIds);

public sealed record RuntimeSpiderVersionControlResultDto(
    string OperationId,
    string Status,
    string PackageId,
    string Version,
    string ContentHash,
    string State,
    bool IsDefaultActive,
    long Revision);

public sealed record RuntimeTaskSubmissionDto(
    string? Kind = null,
    string? TargetName = null,
    string? Method = null,
    string? Uri = null,
    JsonElement? Input = null,
    string? BusinessKey = null,
    int Priority = 0,
    string? SourceId = null,
    string? AuthorizationScope = null,
    string? SessionAffinityKey = null,
    bool DedupEnabled = true,
    string? DedupScopeKind = null,
    string? SchemaId = null,
    int MaxAttempts = 3);

public sealed record RuntimeRunDto(
    string RunId,
    string TenantId,
    string SolutionId,
    string SpiderId,
    string PackageId,
    string SpiderVersion,
    string ContentHash,
    string State,
    string? PauseMode,
    long Generation,
    long CommandRevision,
    bool IsInputSealed,
    long DiscoveredCount,
    long DuplicateCount,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc);

public sealed record RuntimeRunProgressDto(
    string RunId,
    string State,
    long Discovered,
    long Admitted,
    long Duplicate,
    long Ready,
    long Leased,
    long Running,
    long RetryWait,
    long Succeeded,
    long Dead,
    long Cancelled,
    long Unexpanded,
    long TransferPending,
    bool IsInputSealed,
    double? CompletionPercentage,
    double? OldestWaitingMs,
    double? ThroughputPerSecond);

public sealed record RuntimeSseEventDto(
    long? EventSeq,
    string EventType,
    string DataJson);

public sealed record RuntimeTaskAttemptDto(
    string TaskId,
    long AttemptEpoch,
    string RunId,
    string WorkerId,
    long WorkerIncarnation,
    string? Outcome,
    string? ErrorCategory,
    string? ErrorMessage,
    DateTimeOffset ClaimedAtUtc,
    DateTimeOffset? CompletedAtUtc);

public sealed record RuntimeTaskReplayDto(
    string TaskId,
    string RunId,
    string PreviousState,
    string CurrentState,
    long CurrentEpoch,
    bool RunReopened);

public sealed record CreateRuntimePlanRequest(
    string PlanId,
    string SpiderId,
    string? TenantId = null,
    string? SolutionId = null,
    string? CronExpression = null,
    long? IntervalMs = null,
    DateTimeOffset? OneShotAtUtc = null,
    string TimeZoneId = "UTC",
    bool Enabled = true,
    string? MisfirePolicy = null,
    string? OverlapPolicy = null,
    int MaxCatchUpCount = 5,
    string? IdempotencyPrefix = null,
    string? TargetOperation = null,
    JsonElement? Input = null,
    string? SourceId = null,
    string? AuthorizationScope = null,
    bool SealInput = true,
    string? SpiderVersion = null,
    string? DataSourceId = null);

public sealed record PatchRuntimePlanRequest(
    bool? Enabled = null,
    string? CronExpression = null,
    long? IntervalMs = null,
    string? TimeZoneId = null,
    string? MisfirePolicy = null,
    string? OverlapPolicy = null);

public sealed record RuntimeWorkerSummaryDto(
    string WorkerId,
    long Incarnation,
    string? Zone,
    string State,
    DateTimeOffset LastSeenUtc,
    long TelemetrySequence);

public sealed record RuntimePartitionSummaryDto(
    int PartitionId,
    string OwnerWorkerId,
    long OwnerEpoch,
    DateTimeOffset LeaseExpiresAtUtc,
    string Phase);

public sealed record RuntimeMonitoringOverviewDto(
    JsonElement Capabilities,
    IReadOnlyList<RuntimeWorkerSummaryDto> Workers,
    IReadOnlyList<RuntimePartitionSummaryDto> Partitions,
    string MetricsPrometheusText);

public sealed record WebhookIngestionResult(
    bool Accepted,
    bool Deduplicated,
    string EventId,
    string EventType,
    string? Sku,
    int IncidentsCreated);

public sealed record ManagedRunSummaryDto(
    ManagedRunBinding Binding,
    RuntimeRunDto? LiveRun,
    RuntimeRunProgressDto? LiveProgress);
