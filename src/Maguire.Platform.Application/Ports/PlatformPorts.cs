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
}

public interface IPlatformRepository
{
    Task EnsureInitializedAsync(CancellationToken ct = default);

    Task<PlatformUser?> GetUserByUsernameAsync(string username, CancellationToken ct = default);
    Task<PlatformUser?> GetUserByIdAsync(string userId, CancellationToken ct = default);
    Task<IReadOnlyList<PlatformUser>> ListUsersAsync(string? tenantId, CancellationToken ct = default);
    Task UpsertUserAsync(PlatformUser user, CancellationToken ct = default);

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

    Task UpsertRunBindingAsync(ManagedRunBinding binding, CancellationToken ct = default);
    Task<ManagedRunBinding?> GetRunBindingAsync(string runId, CancellationToken ct = default);
    Task<IReadOnlyList<ManagedRunBinding>> ListRunBindingsAsync(string? tenantId, int limit, CancellationToken ct = default);

    Task UpsertPlanBindingAsync(ManagedPlanBinding binding, CancellationToken ct = default);
    Task<ManagedPlanBinding?> GetPlanBindingAsync(string planId, CancellationToken ct = default);

    Task UpsertAlertRuleAsync(AlertRule rule, CancellationToken ct = default);
    Task<AlertRule?> GetAlertRuleAsync(string ruleId, CancellationToken ct = default);
    Task<IReadOnlyList<AlertRule>> ListAlertRulesAsync(string? tenantId, CancellationToken ct = default);
    Task InsertAlertIncidentAsync(AlertIncident incident, CancellationToken ct = default);
    Task<IReadOnlyList<AlertIncident>> ListAlertIncidentsAsync(string? tenantId, int limit, CancellationToken ct = default);

    Task InsertAuditEntryAsync(OperationAuditEntry entry, CancellationToken ct = default);
    Task<IReadOnlyList<OperationAuditEntry>> ListAuditEntriesAsync(string? tenantId, int limit, CancellationToken ct = default);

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
}
