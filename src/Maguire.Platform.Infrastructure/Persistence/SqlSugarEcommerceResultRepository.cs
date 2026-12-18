using System.Runtime.CompilerServices;
using Maguire.Platform.Application.Contracts;
using Maguire.Platform.Application.Ports;
using Maguire.Platform.Domain.Entities;
using SqlSugar;

namespace Maguire.Platform.Infrastructure.Persistence;

public sealed class SqlSugarEcommerceResultRepository(SqlSugarPlatformDbContext context) : IEcommerceResultRepository
{
    public async Task<(EcommerceProductSnapshot Snapshot, EcommercePriceHistory? PriceChange)> UpsertProductSnapshotAsync(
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
        CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);

        if (context.SqliteWriteGate is not null)
        {
            await context.SqliteWriteGate.WaitAsync(ct).ConfigureAwait(false);
        }

        try
        {
            using SqlSugarClient txDb = context.CreateTransactionalClient();
            if (context.Provider == PlatformDbProvider.Sqlite)
            {
                await txDb.Ado.ExecuteCommandAsync("PRAGMA busy_timeout=5000;", Array.Empty<SugarParameter>()).ConfigureAwait(false);
            }

            await txDb.Ado.BeginTranAsync().ConfigureAwait(false);
            try
            {
                MonotonicProductUpsertOutcome outcome = await UpsertMonotonicProductSnapshotCoreAsync(
                    txDb,
                    context.Provider,
                    tenantId,
                    sku,
                    title,
                    category,
                    price,
                    currency,
                    inStock,
                    specAssetSha256,
                    runId,
                    eventId,
                    collectedAtUtc,
                    ct).ConfigureAwait(false);

                await txDb.Ado.CommitTranAsync().ConfigureAwait(false);
                return (outcome.Snapshot, outcome.PriceChange);
            }
            catch
            {
                try
                {
                    await txDb.Ado.RollbackTranAsync().ConfigureAwait(false);
                }
                catch
                {
                }

                throw;
            }
        }
        finally
        {
            context.SqliteWriteGate?.Release();
        }
    }

    internal static async Task<MonotonicProductUpsertOutcome> UpsertMonotonicProductSnapshotCoreAsync(
        ISqlSugarClient db,
        PlatformDbProvider provider,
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
        CancellationToken ct)
    {
        string snapshotId = $"{tenantId}::{sku}";
        DateTime nowStorageUtc = ToStorageUtcTimestamp(DateTimeOffset.UtcNow);
        DateTime incomingStorageUtc = ToStorageUtcTimestamp(collectedAtUtc);

        if (provider == PlatformDbProvider.PostgreSql)
        {
            await db.Ado.ExecuteCommandAsync(
                "SELECT pg_advisory_xact_lock(hashtext(@k));",
                new SugarParameter("@k", $"ecommerce.product::{tenantId}::{sku}")).ConfigureAwait(false);
        }

        ISugarQueryable<EcommerceProductSnapshotRow> query = db.Queryable<EcommerceProductSnapshotRow>()
            .Where(p => p.SnapshotId == snapshotId);
        if (provider == PlatformDbProvider.PostgreSql)
        {
            query = query.TranLock(DbLockType.Wait);
        }

        EcommerceProductSnapshotRow? existing = await query.FirstAsync(ct).ConfigureAwait(false);

        if (existing is null)
        {
            EcommerceProductSnapshotRow nextRow = new()
            {
                SnapshotId = snapshotId,
                TenantId = tenantId,
                Sku = sku,
                Title = title,
                Category = category,
                Price = price,
                Currency = currency,
                InStock = inStock,
                SpecAssetSha256 = specAssetSha256,
                LastRunId = runId,
                LastEventId = eventId,
                Revision = 1,
                CollectedAtUtc = incomingStorageUtc,
                UpdatedAtUtc = nowStorageUtc,
            };

            await db.Insertable(nextRow).ExecuteCommandAsync(ct).ConfigureAwait(false);

            EcommercePriceHistoryRow firstHistory = new()
            {
                HistoryId = $"ph-{Guid.NewGuid():N}",
                TenantId = tenantId,
                Sku = sku,
                PreviousPrice = null,
                NewPrice = price,
                Currency = currency,
                RunId = runId,
                EventId = eventId,
                ChangedAtUtc = incomingStorageUtc,
            };

            await db.Insertable(firstHistory).ExecuteCommandAsync(ct).ConfigureAwait(false);
            return new MonotonicProductUpsertOutcome(ToDomain(nextRow), ToDomain(firstHistory), IsStaleOutOfOrder: false);
        }

        DateTime existingStorageUtc = ToStorageUtcTimestamp(existing.CollectedAtUtc);
        bool isStrictlyNewer = incomingStorageUtc > existingStorageUtc ||
                               (incomingStorageUtc == existingStorageUtc && string.CompareOrdinal(eventId, existing.LastEventId) > 0);

        if (isStrictlyNewer)
        {
            EcommerceProductSnapshotRow nextRow = new()
            {
                SnapshotId = snapshotId,
                TenantId = tenantId,
                Sku = sku,
                Title = title,
                Category = category,
                Price = price,
                Currency = currency,
                InStock = inStock,
                SpecAssetSha256 = specAssetSha256,
                LastRunId = runId,
                LastEventId = eventId,
                Revision = existing.Revision + 1,
                CollectedAtUtc = incomingStorageUtc,
                UpdatedAtUtc = nowStorageUtc,
            };

            await db.Updateable(nextRow).ExecuteCommandAsync(ct).ConfigureAwait(false);

            EcommercePriceHistory? historyRecord = null;
            if (existing.Price != price)
            {
                EcommercePriceHistoryRow changed = new()
                {
                    HistoryId = $"ph-{Guid.NewGuid():N}",
                    TenantId = tenantId,
                    Sku = sku,
                    PreviousPrice = existing.Price,
                    NewPrice = price,
                    Currency = currency,
                    RunId = runId,
                    EventId = eventId,
                    ChangedAtUtc = incomingStorageUtc,
                };
                await db.Insertable(changed).ExecuteCommandAsync(ct).ConfigureAwait(false);
                historyRecord = ToDomain(changed);
            }

            return new MonotonicProductUpsertOutcome(ToDomain(nextRow), historyRecord, IsStaleOutOfOrder: false);
        }

        // Older / out-of-order observation: record historical observation without reverting current snapshot or raising false alerts
        EcommercePriceHistoryRow outOfOrderHistory = new()
        {
            HistoryId = $"ph-{Guid.NewGuid():N}",
            TenantId = tenantId,
            Sku = sku,
            PreviousPrice = null,
            NewPrice = price,
            Currency = currency,
            RunId = runId,
            EventId = eventId,
            ChangedAtUtc = incomingStorageUtc,
        };
        await db.Insertable(outOfOrderHistory).ExecuteCommandAsync(ct).ConfigureAwait(false);
        return new MonotonicProductUpsertOutcome(ToDomain(existing), null, IsStaleOutOfOrder: true);
    }

    public async Task<PagedPlatformResult<EcommerceProductSnapshot>> QueryProductsAsync(
        ProductQueryFilter filter,
        CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        ISugarQueryable<EcommerceProductSnapshotRow> query = BuildProductQuery(filter);

        RefAsync<int> totalCount = new(0);
        List<EcommerceProductSnapshotRow> rows = await query
            .OrderBy(p => p.Sku)
            .ToPageListAsync(filter.Page, filter.PageSize, totalCount, ct)
            .ConfigureAwait(false);

        return new PagedPlatformResult<EcommerceProductSnapshot>(
            rows.Select(ToDomain).ToArray(),
            totalCount.Value,
            filter.Page,
            filter.PageSize);
    }

    public async Task<IReadOnlyList<EcommercePriceHistory>> ListPriceHistoryAsync(
        string tenantId,
        string sku,
        CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        List<EcommercePriceHistoryRow> rows = await context.Db.Queryable<EcommercePriceHistoryRow>()
            .Where(h => h.TenantId == tenantId && h.Sku == sku)
            .OrderByDescending(h => h.ChangedAtUtc)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        return rows.Select(ToDomain).ToArray();
    }

    public async IAsyncEnumerable<EcommerceProductSnapshot> StreamProductsForExportAsync(
        ProductQueryFilter filter,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        string? lastSku = null;
        const int batchSize = 200;
        while (!ct.IsCancellationRequested)
        {
            ISugarQueryable<EcommerceProductSnapshotRow> query = BuildProductQuery(filter);
            if (lastSku is not null)
            {
                query = query.Where("sku > @lastSku", new { lastSku });
            }

            List<EcommerceProductSnapshotRow> batch = await query
                .OrderBy(p => p.Sku)
                .Take(batchSize)
                .ToListAsync(ct)
                .ConfigureAwait(false);
            if (batch.Count == 0)
            {
                yield break;
            }

            foreach (EcommerceProductSnapshotRow row in batch)
            {
                yield return ToDomain(row);
            }

            lastSku = batch[^1].Sku;
            if (batch.Count < batchSize)
            {
                yield break;
            }
        }
    }

    private ISugarQueryable<EcommerceProductSnapshotRow> BuildProductQuery(ProductQueryFilter filter)
    {
        var query = context.Db.Queryable<EcommerceProductSnapshotRow>()
            .Where(p => p.TenantId == filter.TenantId);

        if (!string.IsNullOrWhiteSpace(filter.Category))
        {
            query = query.Where(p => p.Category == filter.Category);
        }

        if (!string.IsNullOrWhiteSpace(filter.Sku))
        {
            query = query.Where(p => p.Sku.Contains(filter.Sku));
        }

        if (filter.MinPrice.HasValue)
        {
            decimal min = filter.MinPrice.Value;
            query = query.Where(p => p.Price >= min);
        }

        if (filter.MaxPrice.HasValue)
        {
            decimal max = filter.MaxPrice.Value;
            query = query.Where(p => p.Price <= max);
        }

        if (filter.InStock.HasValue)
        {
            bool stock = filter.InStock.Value;
            query = query.Where(p => p.InStock == stock);
        }

        return query;
    }

    internal static DateTime NormalizeToUtc(DateTime dt) =>
        dt.Kind switch
        {
            DateTimeKind.Utc => dt,
            DateTimeKind.Local => dt.ToUniversalTime(),
            _ => DateTime.SpecifyKind(dt, DateTimeKind.Utc),
        };

    internal static DateTimeOffset AsUtcOffset(DateTime dt) =>
        new(NormalizeToUtc(dt), TimeSpan.Zero);

    // PostgreSQL columns mapped to CLR DateTime use `timestamp(6) without time zone` storing UTC wall-clock.
    // Always pass DateTimeKind.Unspecified on write so Npgsql sends wire OID 1114 (timestamp without time zone)
    // in BOTH EnableLegacyTimestampBehavior=false and true, preventing PG session TimeZone implicit-cast shifts.
    internal static DateTime ToStorageUtcTimestamp(DateTimeOffset value)
    {
        DateTime utc = value.UtcDateTime;
        long ticks = utc.Ticks - (utc.Ticks % 10);
        return new DateTime(ticks, DateTimeKind.Unspecified);
    }

    internal static DateTime ToStorageUtcTimestamp(DateTime value)
    {
        DateTime utc = NormalizeToUtc(value);
        long ticks = utc.Ticks - (utc.Ticks % 10);
        return new DateTime(ticks, DateTimeKind.Unspecified);
    }

    private static EcommerceProductSnapshot ToDomain(EcommerceProductSnapshotRow row) =>
        new(
            row.SnapshotId,
            row.TenantId,
            row.Sku,
            row.Title,
            row.Category,
            row.Price,
            row.Currency,
            row.InStock,
            row.SpecAssetSha256,
            row.LastRunId,
            row.LastEventId,
            row.Revision,
            AsUtcOffset(row.CollectedAtUtc),
            AsUtcOffset(row.UpdatedAtUtc));

    private static EcommercePriceHistory ToDomain(EcommercePriceHistoryRow row) =>
        new(
            row.HistoryId,
            row.TenantId,
            row.Sku,
            row.PreviousPrice,
            row.NewPrice,
            row.Currency,
            row.RunId,
            row.EventId,
            AsUtcOffset(row.ChangedAtUtc));
}
