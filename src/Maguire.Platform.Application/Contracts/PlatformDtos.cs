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
    IReadOnlyList<string> Permissions,
    bool IsActive = true);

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
    bool IsEnabled = true,
    string? RuntimeId = null,
    int WindowSeconds = 300,
    bool DistinctTargetsOnly = true);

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

public sealed record RuntimeSpiderInvocationResultDto(
    string InvocationId,
    string RunId,
    string RootTaskId,
    string SpiderId,
    string OperationId,
    string? BusinessKey,
    string State,
    string StatusUrl,
    JsonElement? Result = null,
    string? ResultRef = null,
    string? ErrorCategory = null,
    string? ErrorMessage = null,
    DateTimeOffset? CreatedAtUtc = null);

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
    DateTimeOffset UpdatedAtUtc,
    DateTimeOffset? StartedAtUtc = null,
    DateTimeOffset? TerminalAtUtc = null,
    string? SourceKind = null,
    string? PlanId = null);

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

// ── P14: Solutions Feature Toggle ──────────────────────────────────────────────
public sealed class EcommerceSolutionOptions
{
    public bool Enabled { get; set; }
}

// ── Shared: Host Capabilities & F01–F06 Catalog DTOs ───────────────────────────
public sealed record HostCapabilitiesDto(
    string Product,
    string TargetFramework,
    string StorageProvider,
    int SchemaVersion,
    string Role,
    IReadOnlyList<string> Protocols,
    IReadOnlyList<string> Features,
    bool SupportsRunCatalog,
    bool SupportsRunSummary,
    bool SupportsFailuresCatalog,
    bool SupportsPlansCatalog,
    bool SupportsPlanExecutions,
    bool SupportsResourcesSnapshot,
    bool SupportsWorkerActivity,
    bool SupportsRunWorkers,
    bool SupportsRunAssets,
    bool SupportsPackageUpload,
    JsonElement RawJson);

public sealed record RuntimeRunCatalogTaskCountsDto(
    long SucceededCount,
    long DeadCount,
    long ActiveTaskCount,
    long TotalMaterializedTaskCount,
    DateTimeOffset CountsSampledAtUtc);

public sealed record RuntimeRunCatalogEntryDto(
    RuntimeRunDto Run,
    RuntimeRunCatalogTaskCountsDto TaskCounts);

public sealed record RuntimeRunsCatalogPageDto(
    IReadOnlyList<RuntimeRunCatalogEntryDto> Items,
    string? NextCursor,
    bool HasMore,
    DateTimeOffset AsOfUtc,
    string Coverage);

public sealed record RuntimeSpiderRunSummaryDto(
    string SpiderId,
    long TotalRunCount,
    long ActiveRunCount,
    long PausedRunCount,
    DateTimeOffset? LastStartedAtUtc,
    DateTimeOffset? LastSucceededTerminalAtUtc,
    string? LatestState,
    string? LatestRunId);

public sealed record RuntimeRunsSummaryDto(
    IReadOnlyDictionary<string, long> StateCounts,
    long TotalRunCount,
    long ActiveRunCount,
    long ActiveSpiderCount,
    long PausedOnlySpiderCount,
    IReadOnlyList<RuntimeSpiderRunSummaryDto> Spiders,
    DateTimeOffset AsOfUtc,
    string Coverage);

public sealed record RuntimeFailureCatalogEntryDto(
    long? FailureEventId,
    string EventKind,
    string TenantId,
    string RunId,
    string SpiderId,
    string SpiderVersion,
    string TaskId,
    long AttemptEpoch,
    string? WorkerId,
    long? WorkerIncarnation,
    string? BusinessKey,
    string? ErrorCategory,
    string? ErrorMessage,
    DateTimeOffset OccurredAtUtc,
    string? CurrentTaskState)
{
    public string State => CurrentTaskState ?? EventKind;
}

public sealed record RuntimeFailuresCountSummaryDto(
    long TotalCount,
    long AttemptFailedCount,
    long EnteredDeadCount)
{
    public long TotalMatching => TotalCount;
    public long? CurrentDeadCount => EnteredDeadCount;
    public long? HistoryEventCount => TotalCount;
}

public sealed record RuntimeFailuresCatalogPageDto(
    string Mode,
    IReadOnlyList<RuntimeFailureCatalogEntryDto> Items,
    string? NextCursor,
    bool HasMore,
    DateTimeOffset AsOfUtc,
    DateTimeOffset? CoverageFromUtc,
    RuntimeFailuresCountSummaryDto? Summary,
    string Coverage)
{
    public long? TotalCount => Summary?.TotalCount;
}

public sealed record RuntimePlanCatalogItemDto(
    string PlanId,
    string TenantId,
    string SolutionId,
    string SpiderId,
    string? SpiderVersion,
    string? CronExpression,
    long? IntervalMs,
    DateTimeOffset? OneShotAtUtc,
    string TimeZoneId,
    bool Enabled,
    string MisfirePolicy,
    string OverlapPolicy,
    long ScheduleRevision,
    DateTimeOffset? NextFireAtUtc,
    DateTimeOffset? LastFireAtUtc,
    string? ActiveRunId,
    DateTimeOffset UpdatedAtUtc,
    string? LastStatus,
    string? LastReason,
    string? LastRunId,
    DateTimeOffset? LastOccurrenceFiredAtUtc);

public sealed record RuntimePlansCatalogPageDto(
    IReadOnlyList<RuntimePlanCatalogItemDto> Items,
    string? NextCursor,
    bool HasMore,
    DateTimeOffset AsOfUtc);

public sealed record RuntimePlanExecutionItemDto(
    string PlanId,
    string FireId,
    DateTimeOffset ScheduledAtUtc,
    DateTimeOffset ActualTriggeredAtUtc,
    string Status,
    string? Reason,
    string? RunId,
    string? ReplacedRunId)
{
    public string ExecutionId => FireId;
    public DateTimeOffset ScheduledFireUtc => ScheduledAtUtc;
    public DateTimeOffset DecidedAtUtc => ActualTriggeredAtUtc;
    public string Decision => Status;
}

public sealed record RuntimePlanExecutionsPageDto(
    string PlanId,
    IReadOnlyList<RuntimePlanExecutionItemDto> Items,
    string? NextCursor,
    bool HasMore,
    DateTimeOffset AsOfUtc);

public sealed record RuntimeWaiterMetricsDto(
    long CurrentWaiting,
    long TotalWaitCount,
    double CumulativeWaitMs,
    string LastWaitCondition);

public sealed record RuntimeResourceScopeSnapshotDto(
    string Scope,
    string ScopeId,
    long PolicyRevision,
    int? MaxConcurrency,
    int? GrantedConcurrency,
    int? InUseConcurrency,
    int? FrozenConcurrency,
    int? AvailableConcurrency,
    double? MaxRequestsPerSecond,
    double? AvailableRateTokens,
    long? MaxBufferedBytes,
    long? CurrentBufferedBytes,
    string EnforcementState,
    string PrimaryWaitCondition,
    RuntimeWaiterMetricsDto? Waiters);

public sealed record RuntimeStageResourceSnapshotDto(
    string Stage,
    int? Limit,
    int InUse,
    int? Available,
    RuntimeWaiterMetricsDto Waiters);

public sealed record RuntimeActiveBrowserSessionDto(
    string SessionHandleId,
    string WorkerId,
    long WorkerIncarnation,
    string? TenantId,
    string? RunId,
    string? SpiderId,
    DateTimeOffset StartedAtUtc);

public sealed record RuntimeBrowserSessionSnapshotDto(
    int ActiveSessionCount,
    IReadOnlyList<RuntimeActiveBrowserSessionDto> Sessions,
    long TotalCreatedCount,
    long TotalCreateFailures,
    long TotalCloseFailures,
    string? LastSanitizedCloseError,
    DateTimeOffset? LastCloseErrorAtUtc);

public sealed record RuntimeResourcesSnapshotDto(
    DateTimeOffset AsOfUtc,
    string Coverage,
    string? WorkerId,
    long? WorkerIncarnation,
    long? MaxBufferedBytesPerWorker,
    long? CurrentWorkerBufferedBytes,
    int? CachedUnusedCredits,
    long? TotalHttpInUse,
    long? TotalHttpWaiters,
    IReadOnlyList<RuntimeResourceScopeSnapshotDto> Scopes,
    IReadOnlyList<RuntimeStageResourceSnapshotDto> Stages,
    RuntimeBrowserSessionSnapshotDto? BrowserSessions,
    RuntimeWaiterMetricsDto? HttpWaiters,
    RuntimeWaiterMetricsDto? ByteWaiters);

public sealed record RuntimeWorkerPluginStatusDto(
    string PackageId,
    string Version,
    string ContentHash,
    IReadOnlyList<string> SpiderIds,
    string State,
    string? SanitizedError,
    DateTimeOffset ConfirmedAtUtc);

public sealed record RuntimeWorkerActivityRowDto(
    string RunId,
    string TenantId,
    string SpiderId,
    string SpiderVersion,
    string Stage,
    int LeasedPending,
    int Executing,
    int ActiveBrowserSessions,
    int ActiveDownloads,
    DateTimeOffset LastActivityAtUtc);

public sealed record RuntimeProcessResourceSampleDto(
    DateTimeOffset SampledAtUtc,
    long WorkingSetBytes,
    double? ProcessCpuPercent,
    int ProcessorCount,
    long? GcHeapSizeBytes,
    long? GcTotalAllocatedBytes,
    long? GcGen0Delta,
    long? GcGen1Delta,
    long? GcGen2Delta,
    bool IsStale);

public sealed record RuntimeLocalVolumeSampleDto(
    DateTimeOffset SampledAtUtc,
    string VolumeRoot,
    long? AvailableFreeBytes,
    long? TotalSizeBytes,
    bool IsStale,
    string? SanitizedError);

public sealed record RuntimeHostHardwareSampleDto(
    DateTimeOffset SampledAtUtc,
    double? CpuLoadPercent,
    long? TotalPhysicalMemoryBytes,
    long? AvailablePhysicalMemoryBytes,
    bool IsStale,
    string? SanitizedError);

public sealed record RuntimeWorkerActivityResponseDto(
    string WorkerId,
    long Incarnation,
    string State,
    bool IsStale,
    DateTimeOffset LastSeenUtc,
    DateTimeOffset? TelemetryUpdatedAtUtc,
    long TelemetrySequence,
    string Coverage,
    int TotalLeasedPending,
    int TotalExecuting,
    int ActiveBrowserSessions,
    int ActiveDownloads,
    IReadOnlyList<RuntimeWorkerActivityRowDto> Activities,
    IReadOnlyList<RuntimeWorkerPluginStatusDto> Plugins,
    RuntimeProcessResourceSampleDto? ProcessSample,
    RuntimeLocalVolumeSampleDto? VolumeSample,
    RuntimeHostHardwareSampleDto? HardwareSample)
{
    public IReadOnlyList<RuntimeWorkerPluginStatusDto> LoadedPackages => Plugins;
}

public sealed record RuntimeRunWorkerContributionDto(
    string WorkerId,
    long Incarnation,
    string State,
    bool IsStale,
    DateTimeOffset LastSeenUtc,
    DateTimeOffset? TelemetryUpdatedAtUtc,
    int LeasedPending,
    int Executing,
    int ActiveBrowserSessions,
    int ActiveDownloads,
    DateTimeOffset? LastActivityAtUtc,
    IReadOnlyList<RuntimeWorkerActivityRowDto> Activities)
{
    public int LeasedPendingCount => LeasedPending;
    public int ExecutingCount => Executing;
}

public sealed record RuntimeRunWorkersResponseDto(
    string RunId,
    DateTimeOffset AsOfUtc,
    string Coverage,
    int TotalLeasedPending,
    int TotalExecuting,
    int TotalActiveBrowserSessions,
    int TotalActiveDownloads,
    IReadOnlyList<RuntimeRunWorkerContributionDto> Workers);

public sealed record RuntimeRunAssetReferenceDto(
    long ReferenceId,
    string RunId,
    string? TaskId,
    string? BusinessKey,
    string SafeFileName,
    string ContentType,
    long LengthBytes,
    string Sha256Digest,
    DateTimeOffset CreatedAtUtc,
    string AvailabilityState)
{
    public string ContentHash => Sha256Digest;
    public string FileName => SafeFileName;
    public long SizeBytes => LengthBytes;
}

public sealed record RuntimeRunAssetsPageDto(
    string RunId,
    IReadOnlyList<RuntimeRunAssetReferenceDto> Items,
    string? NextCursor,
    bool HasMore,
    long TotalReferenceCount,
    long DistinctObjectCount)
{
    public long ReferenceCount => TotalReferenceCount;
    public long DeduplicatedObjectCount => DistinctObjectCount;
    public DateTimeOffset AsOfUtc { get; init; } = DateTimeOffset.UtcNow;
    public string Coverage { get; init; } = "complete";
}

public sealed class RuntimeAssetContentHandle(
    Stream contentStream,
    string contentType,
    string? fileName,
    long? contentLength,
    IAsyncDisposable? underlying = null) : IAsyncDisposable, IDisposable
{
    private int _disposed;
    public Stream Stream { get; } = contentStream;
    public string ContentType { get; } = contentType;
    public string? FileName { get; } = fileName;
    public long? ContentLength { get; } = contentLength;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            Stream.Dispose();
            if (underlying is IDisposable d)
            {
                d.Dispose();
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            await Stream.DisposeAsync().ConfigureAwait(false);
            if (underlying is not null)
            {
                await underlying.DisposeAsync().ConfigureAwait(false);
            }
        }
    }
}

// ── P01: Dashboard Overview & Trends ───────────────────────────────────────────
public sealed record DashboardSpiderCountsDto(
    long Total,
    long Running,
    long? NotRunning,
    long PausedOnly,
    string Coverage,
    DateTimeOffset SampledAtUtc)
{
    public bool IsCompleteScope => string.Equals(Coverage, "complete", StringComparison.OrdinalIgnoreCase);
}

public sealed record DashboardRunCountsDto(
    long ActiveRuns,
    long? StartedToday,
    long? EndedToday,
    IReadOnlyDictionary<string, long> StateCounts,
    string Coverage,
    DateTimeOffset SampledAtUtc)
{
    public long Active => ActiveRuns;
    public long? CompletedToday => EndedToday;
    public DateTimeOffset AsOfUtc => SampledAtUtc;
}

public sealed record DashboardFailureCountsDto(
    long? CurrentDead,
    long? HistoryFailures,
    DateTimeOffset? CoverageFromUtc,
    string Coverage,
    DateTimeOffset SampledAtUtc)
{
    public long? CurrentDeadTasks => CurrentDead;
    public long? HistoricalFailureEvents => HistoryFailures;
}

public sealed record DashboardStageCountsDto(
    int OnlineWorkers,
    int TotalWorkers,
    long? HttpInUse,
    double? HttpRatePerSec,
    int? PlaywrightActiveSessions,
    int? PlaywrightSlotsInUse,
    int? PlaywrightSlotsCapacity,
    int? ActiveDownloads,
    string Coverage,
    DateTimeOffset AsOfUtc);

public sealed record DashboardGovernanceCountsDto(
    long OpenAlerts,
    long AcknowledgedAlerts,
    long CustomerApiRequests,
    long CustomerApiErrors,
    DateTimeOffset? WindowFromUtc = null,
    DateTimeOffset? WindowToUtc = null);

public sealed record DashboardResourceCountsDto(
    int OnlineWorkers,
    int TotalWorkers,
    long? HttpInUse,
    long? HttpWaiters,
    int? BrowserActiveSessions,
    int? BrowserSlotsInUse,
    int? BrowserSlotLimit,
    int? DownloadsInUse,
    int? DownloadSlotLimit,
    string Coverage,
    DateTimeOffset SampledAtUtc);

public sealed record DashboardPlatformCountsDto(
    long OpenAlerts,
    long AcknowledgedAlerts,
    long CustomerRequestCount,
    bool EcommerceEnabled,
    DateTimeOffset SampledAtUtc);

public sealed record DashboardOverviewDto(
    string RuntimeId,
    DateTimeOffset AsOfUtc,
    string Coverage,
    DashboardSpiderCountsDto Spiders,
    DashboardRunCountsDto Runs,
    DashboardFailureCountsDto Failures,
    DashboardResourceCountsDto Resources,
    DashboardPlatformCountsDto Platform,
    IReadOnlyList<RunListItemDto> RecentRuns,
    IReadOnlyList<AlertIncident> RecentIncidents,
    IReadOnlyDictionary<string, bool> Capabilities,
    string? TenantId = null,
    string? CoverageNotice = null,
    long CustomerApiErrors = 0)
{
    public DashboardStageCountsDto Stages => new(
        Resources.OnlineWorkers,
        Resources.TotalWorkers,
        Resources.HttpInUse,
        null,
        Resources.BrowserActiveSessions,
        Resources.BrowserSlotsInUse,
        Resources.BrowserSlotLimit,
        Resources.DownloadsInUse,
        Resources.Coverage,
        Resources.SampledAtUtc);

    public DashboardGovernanceCountsDto Governance => new(
        Platform.OpenAlerts,
        Platform.AcknowledgedAlerts,
        Platform.CustomerRequestCount,
        CustomerApiErrors);
}

public sealed record DashboardTrendPointDto(
    DateTimeOffset BucketStartUtc,
    double? Value,
    double? MinValue,
    double? MaxValue,
    int SampleCount,
    double? DeltaValue);

public sealed record DashboardTrendSeriesDto(
    string MetricName,
    string DimensionKey,
    string Unit,
    IReadOnlyList<DashboardTrendPointDto> Points);

public sealed record DashboardTrendBucketDto(
    DateTimeOffset BucketUtc,
    double? Throughput,
    double? Backlog,
    double? Failures,
    double? HttpRatePerSec,
    double? BrowserActiveSessions,
    int? SampleCount);

public sealed record DashboardTrendsResponseDto(
    string RuntimeId,
    DateTimeOffset FromUtc,
    DateTimeOffset ToUtc,
    int BucketSeconds,
    IReadOnlyList<DashboardTrendSeriesDto> Series,
    string? TenantId = null,
    string Coverage = "complete",
    IReadOnlyList<DashboardTrendBucketDto>? Buckets = null)
{
    public DateTimeOffset AsOfUtc { get; init; } = DateTimeOffset.UtcNow;
    public IReadOnlyList<DashboardTrendBucketDto> BucketsList => Buckets ?? [];
}

// ── P02: Logical Spider Catalog ────────────────────────────────────────────────
public sealed record SpiderVersionRefDto(
    string PackageId,
    string Version,
    string ContentHash,
    string LifecycleState,
    bool IsDefaultActive,
    long Revision,
    DateTimeOffset UpdatedAtUtc)
{
    public string State => LifecycleState;
}

public sealed record LogicalSpiderCatalogItemDto(
    string RuntimeId,
    string SpiderId,
    string PackageId,
    string? DefaultVersion,
    IReadOnlyList<SpiderVersionRefDto> Versions,
    string Source,
    long? ActiveRunCount,
    long? PausedRunCount,
    long? TotalRunCount,
    int? ParticipatingWorkerCount,
    DateTimeOffset? LastStartedAtUtc,
    DateTimeOffset? LastSucceededTerminalAtUtc,
    DateTimeOffset? NextScheduledFireAtUtc,
    string? NextPlanId,
    string Coverage)
{
    public string DisplayName => SpiderId;
    public IReadOnlyList<string> PackageIds => [PackageId];
    public string SourceKind => Source;
    public DateTimeOffset? LastSucceededAtUtc => LastSucceededTerminalAtUtc;
    public DateTimeOffset? NextPlanAtUtc => NextScheduledFireAtUtc;
}

public sealed record LogicalSpiderCatalogResponseDto(
    string RuntimeId,
    IReadOnlyList<LogicalSpiderCatalogItemDto> Items,
    DateTimeOffset AsOfUtc,
    string Coverage);

// ── P03: Package Preview, Upload & Per-Worker Matrix ───────────────────────────
public sealed record PackagePreviewDto(
    string PackageId,
    string Version,
    string ContentHash,
    string SdkVersion,
    IReadOnlyList<string> SpiderIds,
    int EntryCount,
    long UncompressedBytes);

public sealed record PackageWorkerStatusDto(
    string WorkerId,
    long Incarnation,
    string WorkerState,
    string LoadState,
    string? SanitizedError,
    DateTimeOffset? ConfirmedAtUtc)
{
    public DateTimeOffset? ObservedAtUtc => ConfirmedAtUtc;
}

public sealed record PackageMatrixItemDto(
    string RuntimeId,
    string PackageId,
    string Version,
    string ContentHash,
    string SdkVersion,
    IReadOnlyList<string> SpiderIds,
    string LifecycleState,
    bool IsDefaultActive,
    long Revision,
    DateTimeOffset UpdatedAtUtc,
    int ObservedWorkerCount,
    int LoadedWorkerCount,
    int FailedWorkerCount,
    IReadOnlyList<PackageWorkerStatusDto> Workers,
    string Coverage)
{
    public string State => LifecycleState;
    public int LoadedCount => LoadedWorkerCount;
    public int ExpectedWorkerCount => ObservedWorkerCount;
    public IReadOnlyList<PackageWorkerStatusDto> WorkerStatuses => Workers;
}

public sealed record PackagesMatrixResponseDto(
    string RuntimeId,
    IReadOnlyList<PackageMatrixItemDto> Items,
    int TotalObservedWorkers,
    DateTimeOffset AsOfUtc,
    string Coverage);

// ── P04: Generic Run Management ────────────────────────────────────────────────
public sealed record RunListItemDto(
    ManagedRunBinding? Binding,
    RuntimeRunDto? LiveRun,
    RuntimeRunDto? Run,
    RuntimeRunProgressDto? LiveProgress,
    RuntimeRunCatalogTaskCountsDto? TaskCounts,
    string RuntimeId,
    bool IsExternal,
    string? CreatedBy,
    bool IsReadOnly,
    string? SourceKind,
    string? PlanId)
{
    [System.Text.Json.Serialization.JsonPropertyName("readOnly")]
    public bool ReadOnly => IsReadOnly;
}

public sealed record RunsCatalogResponseDto(
    string RuntimeId,
    IReadOnlyList<RunListItemDto> Items,
    string? NextCursor,
    bool HasMore,
    DateTimeOffset AsOfUtc,
    string Coverage);

public sealed record RunDetailDto(
    string RuntimeId,
    ManagedRunBinding? Binding,
    RuntimeRunDto Run,
    RuntimeRunProgressDto? Progress,
    bool IsExternal,
    string? CreatedBy,
    bool IsReadOnly,
    string? SourceKind,
    string? PlanId,
    DateTimeOffset AsOfUtc)
{
    public RuntimeRunDto LiveRun => Run;
    public RuntimeRunProgressDto? LiveProgress => Progress;
    [System.Text.Json.Serialization.JsonPropertyName("readOnly")]
    public bool ReadOnly => IsReadOnly;
    public string Coverage { get; init; } = "complete";
}

public sealed record RerunRunRequest(
    string? IdempotencyKey = null,
    bool SealInput = true,
    string? DataSourceId = null);

// ── P05: Scheduled Plans & Executions ──────────────────────────────────────────
public sealed record PlanListItemDto(
    string RuntimeId,
    RuntimePlanCatalogItemDto Plan,
    ManagedPlanBinding? Binding,
    bool IsExternal,
    bool IsReadOnly)
{
    public string PlanId => Plan.PlanId;
    public string TenantId => Plan.TenantId;
    public string SpiderId => Plan.SpiderId;
    public string? SpiderVersion => Plan.SpiderVersion;
    public string? DataSourceId => Binding?.DataSourceId;
    public string? TargetOperation => Binding?.TargetOperation;
    public string ScheduleKind =>
        !string.IsNullOrWhiteSpace(Plan.CronExpression) ? "Cron"
        : Plan.IntervalMs.HasValue ? "Interval"
        : "OneShot";
    public string? CronExpression => Plan.CronExpression;
    public long? IntervalMs => Plan.IntervalMs;
    public DateTimeOffset? OneShotAtUtc => Plan.OneShotAtUtc;
    public string TimeZoneId => Plan.TimeZoneId;
    public bool Enabled => Plan.Enabled;
    public string MisfirePolicy => Plan.MisfirePolicy;
    public string OverlapPolicy => Plan.OverlapPolicy;
    public DateTimeOffset? NextRunAtUtc => Plan.NextFireAtUtc;
    public DateTimeOffset? LastTriggeredAtUtc => Plan.LastFireAtUtc;
    public string? LastRunId => Plan.LastRunId;
    public string? CreatedBy => Binding?.CreatedBy;
    public DateTimeOffset UpdatedAtUtc => Plan.UpdatedAtUtc;
    [System.Text.Json.Serialization.JsonPropertyName("readOnly")]
    public bool ReadOnly => IsReadOnly;
}

public sealed record PlansCatalogResponseDto(
    string RuntimeId,
    IReadOnlyList<PlanListItemDto> Items,
    string? NextCursor,
    bool HasMore,
    DateTimeOffset AsOfUtc,
    string Coverage);

public sealed record TriggerPlanRequest(
    string? IdempotencyKey = null);

// ── P06: Cross-Run Failures & Batch Replay ─────────────────────────────────────
public sealed record BatchReplayRequest(
    IReadOnlyList<string> TaskIds,
    bool PreviewOnly = true,
    string? Reason = null);

public sealed record BatchReplayItemResultDto(
    string TaskId,
    string? RunId,
    string? SpiderId,
    string? SpiderVersion,
    string? ParentRunState,
    string Status,
    bool RequiresNewRun,
    bool RequiresResume,
    string Reason,
    RuntimeTaskReplayDto? Receipt = null)
{
    public string Outcome => RequiresNewRun ? "BlockedCancelledRun" : Status;
    public string? RunState => ParentRunState;
}

public sealed record BatchReplayResponseDto(
    bool PreviewOnly,
    int Succeeded,
    int Skipped,
    int Conflicts,
    int Failed,
    IReadOnlyList<BatchReplayItemResultDto> Items)
{
    public int RequestedCount => Items.Count;
    public int SucceededCount => Succeeded;
    public int SkippedCount => Skipped;
    public int ConflictCount => Conflicts;
    public int FailedCount => Failed;
    public int BlockedCancelledRunCount => Items.Count(static i => i.RequiresNewRun);
    public DateTimeOffset ObservedAtUtc { get; init; } = DateTimeOffset.UtcNow;
}

// ── P07: Cluster Topology & Drain Preview ──────────────────────────────────────
public sealed record ClusterTopologyNodeDto(
    string Id,
    string Kind,
    string Label,
    string? State = null,
    string? SpiderId = null,
    string? RunId = null,
    string? WorkerId = null,
    string? PackageId = null,
    string? Version = null);

public sealed record ClusterTopologyEdgeDto(
    string From,
    string To,
    string? Label = null,
    double? Weight = null);

public sealed record ClusterTopologyResponseDto(
    string RuntimeId,
    DateTimeOffset AsOfUtc,
    string Coverage,
    IReadOnlyList<RuntimeWorkerSummaryDto> Workers,
    IReadOnlyList<RuntimePartitionSummaryDto> Partitions,
    IReadOnlyList<RuntimeWorkerActivityResponseDto> WorkerActivities,
    IReadOnlyList<ClusterTopologyNodeDto>? Nodes = null,
    IReadOnlyList<ClusterTopologyEdgeDto>? Edges = null,
    bool HasReliableMachineIds = false)
{
    public IReadOnlyList<ClusterTopologyNodeDto> NodesList => Nodes ?? [];
    public IReadOnlyList<ClusterTopologyEdgeDto> EdgesList => Edges ?? [];
}

public sealed record WorkerDrainPreviewDto(
    string RuntimeId,
    string WorkerId,
    string CurrentState,
    int OwnedPartitionCount,
    int ActiveTaskCount,
    int ActiveBrowserSessions,
    int ActiveDownloads,
    IReadOnlyList<string> AffectedRunIds,
    string Coverage,
    DateTimeOffset AsOfUtc,
    IReadOnlyList<int>? ActivePartitionIds = null)
{
    public IReadOnlyList<string> ActiveRunIds => AffectedRunIds;
    public int InFlightTaskCount => ActiveTaskCount;
    public bool CanDrain => !string.Equals(CurrentState, "Drained", StringComparison.OrdinalIgnoreCase);
}

// ── P08 & P09: Resources Snapshot & Policy Editing ─────────────────────────────
public sealed record ResourceQuotaSnapshotDto(
    string Scope,
    string ScopeId,
    long PolicyRevision,
    int MaxConcurrency,
    int? TargetConcurrency,
    int CurrentGranted,
    int InUse,
    int Available,
    int Frozen,
    long? WaitingCount,
    double? MaxRequestsPerSecond,
    string EnforcementState,
    bool IsConverging);

public sealed record StageHttpMetricsDto(
    long? InUse,
    int? Capacity,
    double? ActualRps,
    double? RpsLimit,
    long? WaitingCount,
    long? FailedCount,
    DateTimeOffset? SampledAtUtc,
    bool RateAvailable);

public sealed record StageBrowserMetricsDto(
    int? ActiveSessions,
    int? SlotsInUse,
    int? SlotsCapacity,
    long? WaitingCount,
    long? FailedCount,
    DateTimeOffset? SampledAtUtc);

public sealed record StageDownloadMetricsDto(
    int? ActiveDownloads,
    int? Capacity,
    double? BytesPerSec,
    long? WaitingCount,
    long? FailedCount,
    DateTimeOffset? SampledAtUtc);

public sealed record StageWorkerBreakdownDto(
    string WorkerId,
    long? Incarnation,
    string? SpiderId,
    string? RunId,
    string Stage,
    int? ActiveSessions,
    int? SlotsInUse,
    int? ActiveCount,
    long? WaitingCount);

public sealed record ResourcesSnapshotResponseDto(
    string RuntimeId,
    DateTimeOffset AsOfUtc,
    string Coverage,
    RuntimeResourcesSnapshotDto? Snapshot,
    IReadOnlyList<AuthorizedDataSource> BoundDataSources,
    IReadOnlyList<RuntimeWorkerActivityResponseDto> WorkerActivities,
    bool HierarchyNoteNonAdditive,
    int? OnlineWorkerCount = null,
    int? ExpectedWorkerCount = null,
    IReadOnlyList<ResourceQuotaSnapshotDto>? Policies = null,
    StageHttpMetricsDto? Http = null,
    StageBrowserMetricsDto? Browser = null,
    StageDownloadMetricsDto? Download = null,
    IReadOnlyList<StageWorkerBreakdownDto>? Breakdowns = null);

public sealed record PatchResourcePolicyRequest(
    int MaxConcurrency,
    double? MaxRequestsPerSecond = null,
    long? MaxBufferedBytes = null,
    long? ExpectedRevision = null);

// ── P12: Incident Lifecycle ────────────────────────────────────────────────────
public sealed record AckAlertIncidentRequest(string? Note = null);
public sealed record ResolveAlertIncidentRequest(string? Note = null);

// ── P13: Multi-Runtime & System Settings ───────────────────────────────────────
public sealed record RuntimeConnectionSummaryDto(
    string RuntimeId,
    string Name,
    string BaseUrl,
    string AuthKind,
    bool HasCredential,
    string? CredentialRef,
    bool IsEnabled,
    bool IsDefault,
    DateTimeOffset? LastTestedAtUtc,
    string? LastHealthState,
    JsonElement? CachedCapabilities,
    DateTimeOffset UpdatedAtUtc)
{
    public bool Enabled => IsEnabled;
    public string? HealthState => LastHealthState;
}

public sealed record CreateRuntimeConnectionRequest(
    string RuntimeId,
    string Name,
    string BaseUrl,
    string AuthKind = "ApiKey",
    string? Credential = null,
    string? CredentialRef = null,
    bool IsEnabled = true);

public sealed record PatchRuntimeConnectionRequest(
    string? Name = null,
    string? BaseUrl = null,
    string? AuthKind = null,
    string? Credential = null,
    string? CredentialRef = null,
    bool? IsEnabled = null);

public sealed record RuntimeTestResultDto(
    string RuntimeId,
    bool Healthy,
    string HealthState,
    HostCapabilitiesDto? Capabilities,
    string? Error,
    DateTimeOffset TestedAtUtc)
{
    public int? SchemaVersion => Capabilities?.SchemaVersion;
    public string? Message => Error;
    public IReadOnlyDictionary<string, bool> CapabilityFlags => Capabilities is null
        ? new Dictionary<string, bool>(StringComparer.Ordinal)
        : new Dictionary<string, bool>(StringComparer.Ordinal)
        {
            ["supportsRunCatalog"] = Capabilities.SupportsRunCatalog,
            ["supportsFailuresCatalog"] = Capabilities.SupportsFailuresCatalog,
            ["supportsPlanExecutions"] = Capabilities.SupportsPlanExecutions,
            ["supportsResourcesSnapshot"] = Capabilities.SupportsResourcesSnapshot,
            ["supportsWorkerRunActivity"] = Capabilities.SupportsWorkerActivity && Capabilities.SupportsRunWorkers,
            ["supportsRunAssets"] = Capabilities.SupportsRunAssets,
            ["supportsPackageUpload"] = Capabilities.SupportsPackageUpload,
        };
}

public sealed record UpdateUserRequest(
    string? DisplayName = null,
    PlatformRole? Role = null,
    string? TenantId = null,
    bool? IsActive = null,
    string? NewPassword = null);

public sealed record MonitoringSettingFlagDto(
    string Key,
    string Value,
    string Source,
    bool ReadOnly,
    string Description)
{
    public string Name => Key;
}

public sealed record MonitoringSettingsDto(
    string RuntimeId,
    bool MetricSamplingEnabled,
    int SamplingIntervalSeconds,
    int MetricRetentionDays,
    int ShortCacheTtlSeconds,
    IReadOnlyList<MonitoringSettingFlagDto> HostReadOnlyFlags,
    DateTimeOffset UpdatedAtUtc)
{
    public int PlatformSamplingIntervalSeconds => SamplingIntervalSeconds;
    public int PlatformRetentionDays => MetricRetentionDays;
    public int PlatformCacheTtlSeconds => ShortCacheTtlSeconds;
}

public sealed record PatchMonitoringSettingsRequest(
    bool? MetricSamplingEnabled = null,
    int? SamplingIntervalSeconds = null,
    int? MetricRetentionDays = null,
    int? ShortCacheTtlSeconds = null,
    int? PlatformSamplingIntervalSeconds = null,
    int? PlatformRetentionDays = null,
    int? PlatformCacheTtlSeconds = null);
