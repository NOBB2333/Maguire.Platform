using System.Text.Json;
using Maguire.Platform.Application.Contracts;
using Maguire.Platform.Domain.Entities;
using Maguire.Platform.Domain.Security;

namespace Maguire.Platform.Application.Ports;

public interface IPasswordHasher
{
    (string Hash, string Salt) HashPassword(string password);
    bool VerifyPassword(string password, string expectedHash, string salt);
}

public interface ITokenService
{
    IssuedTokenResult IssueToken(PlatformPrincipal principal, TimeSpan lifetime);
    bool TryValidateToken(string token, out PlatformPrincipal? principal);
}

public interface IDataSourceSecretService
{
    string ProtectSecret(string plaintext);
    string? ResolveSecret(AuthorizedDataSource dataSource, string? encryptedSecret);
}

public sealed record MonotonicProductUpsertOutcome(
    EcommerceProductSnapshot Snapshot,
    EcommercePriceHistory? PriceChange,
    bool IsStaleOutOfOrder);

public interface IWebhookTransactionContext
{
    Task<bool> TryInsertInboxAsync(string inboxId, string eventId, string eventType, string tenantId, CancellationToken ct = default);

    Task<MonotonicProductUpsertOutcome> UpsertMonotonicProductSnapshotAsync(
        string tenantId,
        string sku,
        string title,
        string category,
        decimal price,
        string currency,
        bool inStock,
        string specAssetSha256,
        string runId,
        string eventId,
        DateTimeOffset collectedAtUtc,
        CancellationToken ct = default);

    Task<IReadOnlyList<AlertRule>> ListAlertRulesAsync(string tenantId, CancellationToken ct = default);

    Task InsertAlertIncidentAsync(AlertIncident incident, CancellationToken ct = default);

    Task<long> RecordAlertWindowEventAndCountDistinctAsync(
        AlertWindowEvent windowEvent,
        DateTimeOffset windowStartUtc,
        bool distinctTargetsOnly,
        CancellationToken ct = default);

    Task<AlertIncident?> FindOpenAlertIncidentAsync(
        string runtimeId,
        string tenantId,
        string ruleId,
        string targetKey,
        CancellationToken ct = default);

    Task UpdateAlertIncidentOccurrenceAsync(
        string incidentId,
        DateTimeOffset lastOccurredAtUtc,
        string message,
        string payloadJson,
        CancellationToken ct = default);
}

public static class PlatformRuntimeContext
{
    private static readonly AsyncLocal<string?> CurrentId = new();

    public const string DefaultRuntimeId = "default";

    public static string CurrentRuntimeId =>
        string.IsNullOrWhiteSpace(CurrentId.Value) ? DefaultRuntimeId : CurrentId.Value.Trim();

    public static IDisposable Push(string? runtimeId)
    {
        string? previous = CurrentId.Value;
        CurrentId.Value = string.IsNullOrWhiteSpace(runtimeId) ? DefaultRuntimeId : runtimeId.Trim();
        return new Scope(previous);
    }

    private sealed class Scope(string? previous) : IDisposable
    {
        public void Dispose() => CurrentId.Value = previous;
    }
}

public interface ICustomerCallMetricsReader
{
    Task<long> CountRequestsSinceAsync(string runtimeId, string? tenantId, DateTimeOffset fromUtc, CancellationToken ct = default);
    Task<long> CountErrorsSinceAsync(string runtimeId, string? tenantId, DateTimeOffset fromUtc, CancellationToken ct = default) =>
        Task.FromResult(0L);
}

public sealed class NullCustomerCallMetricsReader : ICustomerCallMetricsReader
{
    public static readonly NullCustomerCallMetricsReader Instance = new();
    public Task<long> CountRequestsSinceAsync(string runtimeId, string? tenantId, DateTimeOffset fromUtc, CancellationToken ct = default) =>
        Task.FromResult(0L);
}

public interface IPlatformShortCache
{
    Task<T> GetOrCreateAsync<T>(
        string runtimeId,
        string principalScopeKey,
        string? effectiveTenantFilter,
        string endpointAndQueryHash,
        Func<CancellationToken, Task<T>> factory,
        TimeSpan? ttl = null,
        CancellationToken ct = default);

    void Invalidate(string runtimeId, string? tenantId = null);
    int CurrentTtlSeconds { get; set; }
}

public interface IRuntimeGatewayProvider
{
    IRuntimeControlGateway GetGateway(string runtimeId);
    IRuntimeControlGateway CurrentGateway => GetGateway(PlatformRuntimeContext.CurrentRuntimeId);
    Task<IRuntimeControlGateway> GetGatewayAsync(string runtimeId, CancellationToken ct = default) =>
        Task.FromResult(GetGateway(runtimeId));
    Task<IRuntimeControlGateway> GetCurrentGatewayAsync(CancellationToken ct = default) =>
        GetGatewayAsync(PlatformRuntimeContext.CurrentRuntimeId, ct);
    void Invalidate(string runtimeId);
    Task<IReadOnlyList<string>> ListEnabledRuntimeIdsAsync(CancellationToken ct = default);
}

public interface IMonitoringSettingsProvider
{
    MonitoringSettingsDto GetSettings(string runtimeId, HostCapabilitiesDto? capabilities = null);
    MonitoringSettingsDto UpdateSettings(PatchMonitoringSettingsRequest request);
    void ApplyPersistedSettings(MonitoringSettingsRecord record) { }
    bool MetricSamplingEnabled { get; }
    int SamplingIntervalSeconds { get; }
    int MetricRetentionDays { get; }
    int ShortCacheTtlSeconds { get; }
}

public interface IPlatformRepository
{
    Task EnsureInitializedAsync(CancellationToken ct = default);

    Task<PlatformUser?> GetUserByUsernameAsync(string username, CancellationToken ct = default);
    Task<PlatformUser?> GetUserByIdAsync(string userId, CancellationToken ct = default);
    Task<IReadOnlyList<PlatformUser>> ListUsersAsync(string? tenantId, CancellationToken ct = default);
    Task UpsertUserAsync(PlatformUser user, CancellationToken ct = default);
    Task<IReadOnlyList<PlatformRoleRecord>> ListRolesAsync(CancellationToken ct = default);

    Task<bool> TryReserveDataSourceOwnershipAsync(string dataSourceId, string tenantId, CancellationToken ct = default);
    Task ReleaseDataSourceReservationIfUncommittedAsync(string dataSourceId, string tenantId, CancellationToken ct = default);
    Task UpsertDataSourceAsync(AuthorizedDataSource dataSource, string? encryptedSigningSecret = null, CancellationToken ct = default);
    Task<AuthorizedDataSource?> GetDataSourceAsync(string dataSourceId, CancellationToken ct = default);
    Task<(AuthorizedDataSource DataSource, string? EncryptedSigningSecret)?> GetDataSourceWithSecretAsync(string dataSourceId, CancellationToken ct = default);
    Task<IReadOnlyList<AuthorizedDataSource>> ListDataSourcesAsync(string? tenantId, CancellationToken ct = default);

    Task<bool> ReserveSpiderPackageVersionAsync(SpiderArtifactRegistration reservation, CancellationToken ct = default);
    Task RollbackSpiderReservationIfPendingAsync(string artifactId, string tenantId, CancellationToken ct = default);
    Task UpsertSpiderArtifactAsync(SpiderArtifactRegistration artifact, CancellationToken ct = default);
    Task<IReadOnlyList<SpiderArtifactRegistration>> ListSpiderArtifactsAsync(string? tenantId, CancellationToken ct = default);
    Task<IReadOnlyList<SpiderArtifactRegistration>> ListSpiderArtifactsForRuntimeAsync(string? runtimeId, string? tenantId, CancellationToken ct = default);

    Task UpsertRunBindingAsync(ManagedRunBinding binding, CancellationToken ct = default);
    Task<ManagedRunBinding?> GetRunBindingAsync(string runtimeId, string runId, CancellationToken ct = default);
    Task<ManagedRunBinding?> GetRunBindingAsync(string runId, CancellationToken ct = default) =>
        GetRunBindingAsync(PlatformRuntimeContext.CurrentRuntimeId, runId, ct);
    Task<IReadOnlyList<ManagedRunBinding>> GetRunBindingsByIdsAsync(string runtimeId, IReadOnlyList<string> runIds, CancellationToken ct = default);
    Task<IReadOnlyList<ManagedRunBinding>> ListRunBindingsAsync(string? runtimeId, string? tenantId, int limit, CancellationToken ct = default);
    Task<IReadOnlyList<ManagedRunBinding>> ListRunBindingsAsync(string? tenantId, int limit, CancellationToken ct = default) =>
        ListRunBindingsAsync(null, tenantId, limit, ct);

    Task UpsertPlanBindingAsync(ManagedPlanBinding binding, CancellationToken ct = default);
    Task<ManagedPlanBinding?> GetPlanBindingAsync(string runtimeId, string planId, CancellationToken ct = default);
    Task<ManagedPlanBinding?> GetPlanBindingAsync(string planId, CancellationToken ct = default) =>
        GetPlanBindingAsync(PlatformRuntimeContext.CurrentRuntimeId, planId, ct);
    Task<IReadOnlyList<ManagedPlanBinding>> ListPlanBindingsAsync(string? runtimeId, string? tenantId, CancellationToken ct = default);

    Task<MonitoringSettingsRecord?> GetMonitoringSettingsAsync(CancellationToken ct = default);
    Task UpsertMonitoringSettingsAsync(MonitoringSettingsRecord settings, CancellationToken ct = default);

    Task UpsertAlertRuleAsync(AlertRule rule, CancellationToken ct = default);
    Task<AlertRule?> GetAlertRuleAsync(string ruleId, CancellationToken ct = default);
    Task<IReadOnlyList<AlertRule>> ListAlertRulesAsync(string? tenantId, CancellationToken ct = default);
    Task InsertAlertIncidentAsync(AlertIncident incident, CancellationToken ct = default);
    Task<AlertIncident?> GetAlertIncidentAsync(string incidentId, CancellationToken ct = default);
    Task UpdateAlertIncidentAsync(AlertIncident incident, CancellationToken ct = default);
    Task<IReadOnlyList<AlertIncident>> ListAlertIncidentsAsync(string? tenantId, int limit, CancellationToken ct = default);

    Task InsertAuditEntryAsync(OperationAuditEntry entry, CancellationToken ct = default);
    Task<IReadOnlyList<OperationAuditEntry>> ListAuditEntriesAsync(string? tenantId, int limit, CancellationToken ct = default);

    Task UpsertRuntimeConnectionAsync(RuntimeConnection connection, CancellationToken ct = default);
    Task<RuntimeConnection?> GetRuntimeConnectionAsync(string runtimeId, CancellationToken ct = default);
    Task<IReadOnlyList<RuntimeConnection>> ListRuntimeConnectionsAsync(CancellationToken ct = default);

    Task UpsertMetricBucketAsync(MetricBucket bucket, CancellationToken ct = default);
    Task<IReadOnlyList<MetricBucket>> QueryMetricBucketsAsync(
        string runtimeId,
        string? tenantId,
        IReadOnlyList<string>? metricNames,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        CancellationToken ct = default);
    Task<int> PruneMetricBucketsOlderThanAsync(DateTimeOffset cutoffUtc, CancellationToken ct = default);

    Task<T> ExecuteWebhookTransactionAsync<T>(
        Func<IWebhookTransactionContext, Task<T>> action,
        CancellationToken ct = default);
}

public interface IEcommerceResultRepository
{
    Task<(EcommerceProductSnapshot Snapshot, EcommercePriceHistory? PriceChange)> UpsertProductSnapshotAsync(
        string tenantId,
        string sku,
        string title,
        string category,
        decimal price,
        string currency,
        bool inStock,
        string specAssetSha256,
        string runId,
        string eventId,
        DateTimeOffset collectedAtUtc,
        CancellationToken ct = default);

    Task<PagedPlatformResult<EcommerceProductSnapshot>> QueryProductsAsync(
        ProductQueryFilter filter,
        CancellationToken ct = default);

    Task<IReadOnlyList<EcommercePriceHistory>> ListPriceHistoryAsync(
        string tenantId,
        string sku,
        CancellationToken ct = default);

    IAsyncEnumerable<EcommerceProductSnapshot> StreamProductsForExportAsync(
        ProductQueryFilter filter,
        CancellationToken ct = default);
}

public interface IRuntimeControlGateway
{
    Task<RuntimeResourcePolicyDto> UpsertResourcePolicyAsync(
        string scope,
        string scopeId,
        int maxConcurrency,
        double? maxRequestsPerSecond,
        long? maxBufferedBytes,
        long? expectedRevision,
        CancellationToken ct = default);

    Task<RuntimeSpiderVersionDto> InstallSpiderAsync(
        string sourcePath,
        bool activate,
        string? activationMode,
        CancellationToken ct = default);

    Task<IReadOnlyList<RuntimeSpiderVersionDto>> ListSpidersAsync(string? packageId, CancellationToken ct = default);

    Task<RuntimeSpiderOperationsDto> GetSpiderOperationsAsync(string spiderId, string? version, CancellationToken ct = default);

    Task<RuntimeSpiderVersionControlResultDto> ControlSpiderVersionAsync(
        string spiderId,
        string version,
        string action,
        string? activationMode,
        string? reason,
        CancellationToken ct = default);

    Task<RuntimeRunDto> CreateRunAsync(
        string tenantId,
        string solutionId,
        string spiderId,
        string? spiderVersion,
        bool sealInput,
        string? idempotencyKey,
        IReadOnlyList<RuntimeTaskSubmissionDto>? tasks,
        CancellationToken ct = default);

    Task<JsonElement> SubmitRunTasksAsync(
        string runId,
        IReadOnlyList<RuntimeTaskSubmissionDto> tasks,
        bool seal,
        CancellationToken ct = default);

    Task<RuntimeRunDto?> GetRunAsync(string runId, CancellationToken ct = default);

    Task<RuntimeRunProgressDto?> GetRunProgressAsync(string runId, CancellationToken ct = default);

    Task<JsonElement> GetRunTasksAsync(
        string runId,
        string? cursor,
        int limit,
        string? state,
        string? businessKey,
        CancellationToken ct = default);

    Task<JsonElement> GetRunResultsAsync(
        string runId,
        string? cursor,
        int limit,
        string? businessKey,
        CancellationToken ct = default);

    Task<JsonElement> ControlRunAsync(
        string runId,
        string action,
        string? mode,
        long? expectedRevision,
        string? idempotencyKey,
        CancellationToken ct = default);

    IAsyncEnumerable<RuntimeSseEventDto> StreamRunEventsAsync(
        string runId,
        long? lastEventId,
        bool once,
        CancellationToken ct = default);

    Task<IReadOnlyList<RuntimeTaskAttemptDto>> GetTaskAttemptsAsync(string taskId, CancellationToken ct = default);

    Task<RuntimeTaskReplayDto> ReplayTaskAsync(string taskId, string? reason, CancellationToken ct = default);

    Task<JsonElement> CreatePlanAsync(CreateRuntimePlanRequest request, CancellationToken ct = default);

    Task<JsonElement> PatchPlanAsync(string planId, PatchRuntimePlanRequest request, CancellationToken ct = default);

    Task<JsonElement?> GetPlanAsync(string planId, CancellationToken ct = default);

    Task<RuntimeMonitoringOverviewDto> GetMonitoringOverviewAsync(CancellationToken ct = default);

    Task<JsonElement> DrainWorkerAsync(string workerId, CancellationToken ct = default);

    Task<JsonElement> CreateSubscriptionAsync(
        string subscriptionId,
        string tenantId,
        string kind,
        string destination,
        string? secretRef,
        string? eventTypeFilter,
        bool isActive,
        CancellationToken ct = default);

    Task PutTenantSecretAsync(
        string tenantId,
        string secretRef,
        string secretValue,
        CancellationToken ct = default);

    // ── F01–F06 & Capabilities ─────────────────────────────────────────────────
    Task<HostCapabilitiesDto> GetCapabilitiesAsync(CancellationToken ct = default);

    Task<RuntimeRunDto> CreateRunWithSourceAsync(
        string tenantId,
        string solutionId,
        string spiderId,
        string? spiderVersion,
        bool sealInput,
        string? idempotencyKey,
        IReadOnlyList<RuntimeTaskSubmissionDto>? tasks,
        string? sourceKind,
        string? planId,
        CancellationToken ct = default) =>
        CreateRunAsync(tenantId, solutionId, spiderId, spiderVersion, sealInput, idempotencyKey, tasks, ct);

    Task<RuntimeRunsCatalogPageDto> QueryRunsAsync(
        string? tenantId = null,
        string? spiderId = null,
        string? spiderVersion = null,
        IReadOnlyList<string>? states = null,
        string? sourceKind = null,
        string? planId = null,
        DateTimeOffset? createdFromUtc = null,
        DateTimeOffset? createdToUtc = null,
        string? cursor = null,
        int limit = 50,
        CancellationToken ct = default);

    Task<RuntimeRunsSummaryDto> GetRunsSummaryAsync(
        string? tenantId = null,
        string? spiderId = null,
        string? spiderVersion = null,
        IReadOnlyList<string>? states = null,
        string? sourceKind = null,
        string? planId = null,
        DateTimeOffset? createdFromUtc = null,
        DateTimeOffset? createdToUtc = null,
        IReadOnlyList<string>? spiderIds = null,
        CancellationToken ct = default);

    Task<RuntimeFailuresCatalogPageDto> QueryFailuresAsync(
        string mode = "current",
        string? tenantId = null,
        string? runId = null,
        string? spiderId = null,
        string? businessKey = null,
        string? eventKind = null,
        DateTimeOffset? fromUtc = null,
        DateTimeOffset? toUtc = null,
        string? cursor = null,
        int limit = 50,
        bool includeSummary = true,
        CancellationToken ct = default);

    Task<RuntimePlansCatalogPageDto> QueryPlansAsync(
        string? tenantId = null,
        string? spiderId = null,
        bool? enabled = null,
        string? cursor = null,
        int limit = 50,
        CancellationToken ct = default);

    Task<RuntimePlanExecutionsPageDto> GetPlanExecutionsAsync(
        string planId,
        DateTimeOffset? fromUtc = null,
        DateTimeOffset? toUtc = null,
        string? cursor = null,
        int limit = 50,
        CancellationToken ct = default);

    Task<RuntimeResourcesSnapshotDto> GetResourcesSnapshotAsync(
        string? scope = null,
        string? scopeId = null,
        string? tenantId = null,
        string? workerId = null,
        string? runId = null,
        string? stage = null,
        CancellationToken ct = default);

    Task<RuntimeWorkerActivityResponseDto?> GetWorkerActivityAsync(
        string workerId,
        string? stage = null,
        string? spiderId = null,
        CancellationToken ct = default);

    Task<RuntimeRunWorkersResponseDto> GetRunWorkersAsync(
        string runId,
        string? stage = null,
        string? spiderId = null,
        CancellationToken ct = default);

    Task<RuntimeRunAssetsPageDto> GetRunAssetsAsync(
        string runId,
        string? cursor = null,
        int limit = 50,
        CancellationToken ct = default);

    Task<RuntimeAssetContentHandle?> OpenRunAssetContentAsync(
        string runId,
        long referenceId,
        CancellationToken ct = default);

    Task<RuntimeSpiderVersionDto> UploadSpiderPackageAsync(
        Stream packageStream,
        string fileName,
        bool activate = false,
        string? activationMode = null,
        CancellationToken ct = default);

    Task<RuntimeSpiderInvocationResultDto> InvokeSpiderOperationAsync(
        string spiderId,
        string operationId,
        JsonElement input,
        string? businessKey = null,
        int? waitTimeoutMs = null,
        string? solutionId = null,
        string? tenantId = null,
        string? spiderVersion = null,
        string? sourceId = null,
        string? authorizationScope = null,
        string? idempotencyKey = null,
        CancellationToken ct = default) =>
        Task.FromException<RuntimeSpiderInvocationResultDto>(
            new NotSupportedException("InvokeSpiderOperationAsync is not implemented by this gateway."));
}
