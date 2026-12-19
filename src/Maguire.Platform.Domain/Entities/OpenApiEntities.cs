namespace Maguire.Platform.Domain.Entities;

public sealed record ApiClient(
    string ClientId,
    string Name,
    string? ContactEmail,
    string? TenantId,
    bool IsActive,
    string? Notes,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc);

public sealed record ApiApplication(
    string AppId,
    string ClientId,
    string Name,
    string? Description,
    string TenantId,
    string RuntimeId,
    bool IsActive,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc);

public sealed record ApiKey(
    string KeyId,
    string AppId,
    string Label,
    string KeyPrefix,
    string SecretSha256,
    string Status,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? ExpiresAtUtc,
    DateTimeOffset? RevokedAtUtc,
    DateTimeOffset? LastUsedAtUtc);

public sealed record ApiEndpointDescriptor(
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

public sealed record ApiGrant(
    string GrantKey,
    string AppId,
    string EndpointId,
    string Version,
    bool Enabled,
    int? RateLimitPerMinute,
    int? DailyQuota,
    int? MonthlyQuota,
    IReadOnlyList<string> AllowedTenants,
    string TimeZoneId,
    bool BillOnFailure,
    DateTimeOffset UpdatedAtUtc)
{
    public static string BuildKey(string appId, string endpointId, string version) =>
        $"{appId}::{endpointId}::{version}";
}

public sealed record ApiQuotaUsage(
    string UsageKey,
    string AppId,
    string EndpointId,
    string PeriodKind,
    string PeriodBucket,
    long UsedCount,
    DateTimeOffset UpdatedAtUtc)
{
    public static string BuildKey(string appId, string endpointId, string periodKind, string periodBucket) =>
        $"{appId}::{endpointId}::{periodKind}::{periodBucket}";
}

public sealed record ApiIdempotencyRecord(
    string IdemKey,
    string AppId,
    string EndpointId,
    string IdempotencyKey,
    string RequestSha256,
    string RequestId,
    int HttpStatus,
    string ResponseJson,
    DateTimeOffset CreatedAtUtc)
{
    public static string BuildKey(string appId, string endpointId, string idempotencyKey) =>
        $"{appId}::{endpointId}::{idempotencyKey}";
}

public sealed record ApiCallLog(
    string CallLogId,
    string RequestId,
    string ClientId,
    string AppId,
    string KeyId,
    string RuntimeId,
    string TenantId,
    string EndpointId,
    string EndpointVersion,
    int HttpStatus,
    string BusinessStatus,
    int DurationMs,
    DateTimeOffset OccurredAtUtc,
    string? RunId = null,
    IReadOnlyList<string>? SecondaryRunIds = null,
    string? InvocationId = null,
    bool IsAcceptedAsync = false,
    DateTimeOffset? CompletedAtUtc = null);
