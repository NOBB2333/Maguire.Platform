using System.Text.Json;
using Maguire.Platform.Application.Contracts;
using Maguire.Platform.Domain.Entities;

namespace Maguire.Platform.Application.Ports;

public sealed record QuotaReservationResult(
    bool Allowed,
    string? DeniedReason,
    IReadOnlyList<string> ReservedUsageKeys);

public sealed record CustomerAuthContext(
    ApiClient Client,
    ApiApplication App,
    ApiKey Key);

public sealed record RealtimeSpiderInvocationOutcome(
    string InvocationId,
    IReadOnlyList<string> SpiderRunIds,
    IReadOnlyList<RealtimeSpiderStepResultDto> Steps,
    IReadOnlyList<string> Warnings);

public interface ICustomerRateLimiter
{
    bool TryAcquire(string appId, string endpointId, int permitsPerMinute);
}

public sealed class AllowAllCustomerRateLimiter : ICustomerRateLimiter
{
    public static readonly AllowAllCustomerRateLimiter Instance = new();
    public bool TryAcquire(string appId, string endpointId, int permitsPerMinute) => true;
}

public interface IRealtimeSpiderInvoker
{
    Task<RealtimeSpiderInvocationOutcome> InvokeAsync(
        CustomerAuthContext caller,
        RealtimeExtractRequest request,
        CancellationToken ct = default);
}

public interface IOpenApiRepository
{
    Task UpsertClientAsync(ApiClient client, CancellationToken ct = default);
    Task<ApiClient?> GetClientAsync(string clientId, CancellationToken ct = default);
    Task<IReadOnlyList<ApiClient>> ListClientsAsync(string? tenantId = null, CancellationToken ct = default);

    Task UpsertAppAsync(ApiApplication app, CancellationToken ct = default);
    Task<ApiApplication?> GetAppAsync(string appId, CancellationToken ct = default);
    Task<IReadOnlyList<ApiApplication>> ListAppsAsync(string? clientId = null, string? tenantId = null, CancellationToken ct = default);

    Task InsertKeyAsync(ApiKey key, CancellationToken ct = default);
    Task<ApiKey?> GetKeyByIdAsync(string keyId, CancellationToken ct = default);
    Task<ApiKey?> GetKeyByPrefixAsync(string keyPrefix, CancellationToken ct = default);
    Task<IReadOnlyList<ApiKey>> ListKeysByAppAsync(string appId, CancellationToken ct = default);
    Task UpdateKeyStatusAsync(string keyId, string status, DateTimeOffset? revokedAtUtc, CancellationToken ct = default);
    Task TouchKeyLastUsedAsync(string keyId, DateTimeOffset lastUsedAtUtc, CancellationToken ct = default);

    Task<IReadOnlyList<ApiGrant>> ListGrantsByAppAsync(string appId, CancellationToken ct = default);
    Task ReplaceAppGrantsAsync(string appId, IReadOnlyList<ApiGrant> grants, CancellationToken ct = default);

    Task<QuotaReservationResult> TryReserveQuotaAsync(
        string appId,
        string endpointId,
        int? dailyLimit,
        int? monthlyLimit,
        string timeZoneId,
        DateTimeOffset nowUtc,
        CancellationToken ct = default);

    Task RefundQuotaAsync(IReadOnlyList<string> reservedUsageKeys, DateTimeOffset nowUtc, CancellationToken ct = default);

    Task<ApiIdempotencyRecord?> GetIdempotencyAsync(string idemKey, CancellationToken ct = default);
    Task<bool> TryInsertIdempotencyAsync(ApiIdempotencyRecord record, CancellationToken ct = default);
    Task UpdateIdempotencyResponseAsync(string idemKey, string requestId, int httpStatus, string responseJson, CancellationToken ct = default);
    Task DeletePendingIdempotencyAsync(string idemKey, string requestId, CancellationToken ct = default);

    Task InsertCallLogAsync(ApiCallLog entry, CancellationToken ct = default);
    Task<ApiCallLog?> GetCallLogByRequestIdAsync(string requestId, CancellationToken ct = default);
    Task UpdateCallLogCompletionAsync(string requestId, string businessStatus, DateTimeOffset completedAtUtc, CancellationToken ct = default);

    Task<(IReadOnlyList<ApiCallLog> Items, string? NextCursor, bool HasMore)> QueryCallLogsAsync(
        string? clientId = null,
        string? appId = null,
        string? endpointId = null,
        int? httpStatus = null,
        DateTimeOffset? fromUtc = null,
        DateTimeOffset? toUtc = null,
        string? cursor = null,
        int limit = 50,
        CancellationToken ct = default,
        string? tenantId = null);

    Task<IReadOnlyList<ApiCallLog>> ListCallLogsInWindowAsync(
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        string? clientId = null,
        string? appId = null,
        string? endpointId = null,
        CancellationToken ct = default,
        string? tenantId = null);

    Task<long> CountRequestsSinceAsync(string runtimeId, string? tenantId, DateTimeOffset fromUtc, CancellationToken ct = default);
    Task<long> CountErrorsSinceAsync(string runtimeId, string? tenantId, DateTimeOffset fromUtc, CancellationToken ct = default);
}

public sealed record OpenApiAsyncJobBindingOptions
{
    public string? DefaultSpiderId { get; init; }
    public string? DefaultSpiderVersion { get; init; }
    public string? DefaultOperation { get; init; }
    public string? DefaultDataSourceId { get; init; }
    public string? DefaultSolutionId { get; init; }
    public Func<CustomerAuthContext, AsyncJobSubmitRequest, JsonElement>? DefaultInputBuilder { get; init; }
}
