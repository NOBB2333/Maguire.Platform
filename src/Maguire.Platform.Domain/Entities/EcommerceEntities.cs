namespace Maguire.Platform.Domain.Entities;

public sealed record EcommerceProductSnapshot(
    string SnapshotId,
    string TenantId,
    string Sku,
    string Title,
    string Category,
    decimal Price,
    string Currency,
    bool InStock,
    string SpecAssetSha256,
    string LastRunId,
    string LastEventId,
    long Revision,
    DateTimeOffset CollectedAtUtc,
    DateTimeOffset UpdatedAtUtc);

public sealed record EcommercePriceHistory(
    string HistoryId,
    string TenantId,
    string Sku,
    decimal? PreviousPrice,
    decimal NewPrice,
    string Currency,
    string RunId,
    string EventId,
    DateTimeOffset ChangedAtUtc);
