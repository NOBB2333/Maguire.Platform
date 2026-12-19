using System.Text.Json;

namespace Maguire.Platform.Application.Contracts;

public sealed record OpenApiEndpointDto(
    string EndpointId,
    string Version,
    string HttpMethod,
    string RouteTemplate,
    string Summary,
    string Mode,
    IReadOnlyList<string> LinkedSpiderIds,
    bool RequiresIdempotencyKey,
    int? DefaultDailyQuota,
    int? DefaultMonthlyQuota,
    int DefaultRateLimitPerMinute = 60);

public sealed record CreateApiClientRequest(
    string Name,
    string? ClientId = null,
    string? ContactEmail = null,
    string? TenantId = null,
    string? Notes = null);

public sealed record ApiClientDto(
    string ClientId,
    string Name,
    string? ContactEmail,
    string? TenantId,
    bool IsActive,
    string? Notes,
    DateTimeOffset CreatedAtUtc);

public sealed record CreateApiAppRequest(
    string ClientId,
    string Name,
    string? AppId = null,
    string? Description = null,
    string? TenantId = null,
    string? RuntimeId = null);

public sealed record ApiApplicationDto(
    string AppId,
    string ClientId,
    string Name,
    string? Description,
    string TenantId,
    string RuntimeId,
    bool IsActive,
    int ActiveKeyCount,
    int GrantCount,
    DateTimeOffset CreatedAtUtc);

public sealed record CreateApiKeyRequest(
    string Label,
    DateTimeOffset? ExpiresAtUtc = null);

public sealed record ApiKeyDto(
    string KeyId,
    string AppId,
    string Label,
    string KeyPrefix,
    string Status,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? ExpiresAtUtc,
    DateTimeOffset? RevokedAtUtc,
    DateTimeOffset? LastUsedAtUtc);

public sealed record CreatedApiKeyResultDto(
    ApiKeyDto Key,
    string PlainSecretOnce,
    string Warning);

public sealed record ApiGrantDto(
    string EndpointId,
    string Version,
    bool Enabled,
    int? RateLimitPerMinute = null,
    int? DailyQuota = null,
    int? MonthlyQuota = null,
    IReadOnlyList<string>? AllowedTenants = null,
    string? TimeZoneId = null,
    bool BillOnFailure = false);

public sealed record PutApiGrantsRequest(
    IReadOnlyList<ApiGrantDto> Grants);

public sealed record ApiCallLogEntryDto(
    string RequestId,
    string ClientId,
    string AppId,
    string KeyId,
    string EndpointId,
    string EndpointVersion,
    int HttpStatus,
    string BusinessStatus,
    int DurationMs,
    DateTimeOffset OccurredAtUtc,
    string? RunId = null,
    string? InvocationId = null,
    bool IsAcceptedAsync = false,
    DateTimeOffset? CompletedAtUtc = null,
    IReadOnlyList<string>? SecondaryRunIds = null);

public sealed record ApiCallsCursorPageDto(
    IReadOnlyList<ApiCallLogEntryDto> Items,
    string? NextCursor,
    bool HasMore,
    string Coverage,
    DateTimeOffset AsOfUtc);

public sealed record ApiCallSummaryBucketDto(
    DateTimeOffset BucketUtc,
    long TotalCalls,
    long Status2xx,
    long Status202,
    long Status4xx,
    long Status429,
    long Status5xx,
    double? AvgLatencyMs,
    double? P95LatencyMs);

public sealed record ApiCallSummaryResponseDto(
    DateTimeOffset FromUtc,
    DateTimeOffset ToUtc,
    long TotalCalls,
    long Accepted202Count,
    long CompletedCount,
    long Error4xxCount,
    long RateLimited429Count,
    long Error5xxCount,
    IReadOnlyList<ApiCallSummaryBucketDto> Buckets,
    DateTimeOffset AsOfUtc);

// Customer Data API (/api/data/v1/*) contracts
public sealed record DataCatalogItemDto(
    string ItemId,
    string Kind,
    string Name,
    string Version,
    string State,
    string? PackageId,
    DateTimeOffset UpdatedAtUtc);

public sealed record DataCatalogQueryResponseDto(
    string RequestId,
    string Dataset,
    int ReturnedCount,
    IReadOnlyList<DataCatalogItemDto> Items,
    DateTimeOffset AsOfUtc);

public sealed record RealtimeExtractRequest(
    string Query,
    bool IncludeEnrichment = true,
    string? Category = null,
    int? MaxItems = null);

public sealed record RealtimeSpiderStepResultDto(
    string StepName,
    string SpiderId,
    string Status,
    JsonElement Data);

public sealed record RealtimeExtractResponseDto(
    string RequestId,
    string InvocationId,
    int SpiderInvocationsCount,
    string Status,
    IReadOnlyList<RealtimeSpiderStepResultDto> Results,
    IReadOnlyList<string> Warnings,
    DateTimeOffset OccurredAtUtc);

public sealed record AsyncJobSubmitRequest(
    string? Dataset = null,
    string? Operation = null,
    string? ReferenceCode = null,
    JsonElement? Parameters = null);

public sealed record AsyncJobAcceptedResponseDto(
    string RequestId,
    string Status,
    string StatusUrl,
    DateTimeOffset OccurredAtUtc);

public sealed record AsyncJobAssetSummaryDto(
    long ReferenceId,
    string SafeFileName,
    string ContentType,
    long LengthBytes,
    string Sha256Digest,
    string DownloadPath);

public sealed record AsyncJobStatusResponseDto(
    string RequestId,
    string Status,
    bool IsCompleted,
    DateTimeOffset SubmittedAtUtc,
    DateTimeOffset? CompletedAtUtc,
    JsonElement? Progress,
    JsonElement? Results,
    IReadOnlyList<AsyncJobAssetSummaryDto> Assets,
    DateTimeOffset AsOfUtc);
