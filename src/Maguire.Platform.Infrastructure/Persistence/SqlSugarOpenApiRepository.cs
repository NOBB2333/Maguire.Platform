using System.Globalization;
using System.Text;
using System.Text.Json;
using Maguire.Platform.Application.Ports;
using Maguire.Platform.Application.Services;
using Maguire.Platform.Domain.Entities;
using Maguire.Platform.Domain.Exceptions;
using SqlSugar;

namespace Maguire.Platform.Infrastructure.Persistence;

public sealed class SqlSugarOpenApiRepository(SqlSugarPlatformDbContext context) : IOpenApiRepository
{
    public async Task UpsertClientAsync(ApiClient client, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        PlatformApiClientRow row = new()
        {
            ClientId = client.ClientId,
            Name = client.Name,
            ContactEmail = client.ContactEmail,
            TenantId = client.TenantId,
            IsActive = client.IsActive,
            Notes = client.Notes,
            CreatedAtUtc = ToStorage(client.CreatedAtUtc),
            UpdatedAtUtc = ToStorage(client.UpdatedAtUtc),
        };
        await WriteAsync(() => context.Db.Storageable(row).ExecuteCommandAsync(ct), ct).ConfigureAwait(false);
    }

    public async Task<ApiClient?> GetClientAsync(string clientId, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        PlatformApiClientRow? row = await context.Db.Queryable<PlatformApiClientRow>()
            .Where(c => c.ClientId == clientId)
            .FirstAsync(ct)
            .ConfigureAwait(false);
        return row is null ? null : ToDomain(row);
    }

    public async Task<IReadOnlyList<ApiClient>> ListClientsAsync(string? tenantId = null, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        var query = context.Db.Queryable<PlatformApiClientRow>();
        if (!string.IsNullOrWhiteSpace(tenantId))
        {
            query = query.Where(c => c.TenantId == tenantId);
        }

        List<PlatformApiClientRow> rows = await query.OrderByDescending(c => c.CreatedAtUtc).ToListAsync(ct).ConfigureAwait(false);
        return rows.Select(ToDomain).ToArray();
    }

    public async Task UpsertAppAsync(ApiApplication app, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        PlatformApiAppRow row = new()
        {
            AppId = app.AppId,
            ClientId = app.ClientId,
            Name = app.Name,
            Description = app.Description,
            TenantId = app.TenantId,
            RuntimeId = string.IsNullOrWhiteSpace(app.RuntimeId) ? "default" : app.RuntimeId,
            IsActive = app.IsActive,
            CreatedAtUtc = ToStorage(app.CreatedAtUtc),
            UpdatedAtUtc = ToStorage(app.UpdatedAtUtc),
        };
        await WriteAsync(() => context.Db.Storageable(row).ExecuteCommandAsync(ct), ct).ConfigureAwait(false);
    }

    public async Task<ApiApplication?> GetAppAsync(string appId, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        PlatformApiAppRow? row = await context.Db.Queryable<PlatformApiAppRow>()
            .Where(a => a.AppId == appId)
            .FirstAsync(ct)
            .ConfigureAwait(false);
        return row is null ? null : ToDomain(row);
    }

    public async Task<IReadOnlyList<ApiApplication>> ListAppsAsync(string? clientId = null, string? tenantId = null, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        var query = context.Db.Queryable<PlatformApiAppRow>();
        if (!string.IsNullOrWhiteSpace(clientId))
        {
            query = query.Where(a => a.ClientId == clientId);
        }

        if (!string.IsNullOrWhiteSpace(tenantId))
        {
            query = query.Where(a => a.TenantId == tenantId);
        }

        List<PlatformApiAppRow> rows = await query.OrderByDescending(a => a.CreatedAtUtc).ToListAsync(ct).ConfigureAwait(false);
        return rows.Select(ToDomain).ToArray();
    }

    public async Task InsertKeyAsync(ApiKey key, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        PlatformApiKeyRow row = new()
        {
            KeyId = key.KeyId,
            AppId = key.AppId,
            Label = key.Label,
            KeyPrefix = key.KeyPrefix,
            SecretSha256 = key.SecretSha256,
            Status = key.Status,
            CreatedAtUtc = ToStorage(key.CreatedAtUtc),
            ExpiresAtUtc = key.ExpiresAtUtc.HasValue ? ToStorage(key.ExpiresAtUtc.Value) : null,
            RevokedAtUtc = key.RevokedAtUtc.HasValue ? ToStorage(key.RevokedAtUtc.Value) : null,
            LastUsedAtUtc = key.LastUsedAtUtc.HasValue ? ToStorage(key.LastUsedAtUtc.Value) : null,
        };
        await WriteAsync(async () =>
        {
            try
            {
                await context.Db.Insertable(row).ExecuteCommandAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (SqlSugarPlatformRepository.IsUniqueConstraintViolation(ex))
            {
                throw new PlatformConflictException("API key prefix or digest collision occurred; please retry.");
            }
        }, ct).ConfigureAwait(false);
    }

    public async Task<ApiKey?> GetKeyByIdAsync(string keyId, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        PlatformApiKeyRow? row = await context.Db.Queryable<PlatformApiKeyRow>()
            .Where(k => k.KeyId == keyId)
            .FirstAsync(ct)
            .ConfigureAwait(false);
        return row is null ? null : ToDomain(row);
    }

    public async Task<ApiKey?> GetKeyByPrefixAsync(string keyPrefix, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        PlatformApiKeyRow? row = await context.Db.Queryable<PlatformApiKeyRow>()
            .Where(k => k.KeyPrefix == keyPrefix)
            .FirstAsync(ct)
            .ConfigureAwait(false);
        return row is null ? null : ToDomain(row);
    }

    public async Task<IReadOnlyList<ApiKey>> ListKeysByAppAsync(string appId, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        List<PlatformApiKeyRow> rows = await context.Db.Queryable<PlatformApiKeyRow>()
            .Where(k => k.AppId == appId)
            .OrderByDescending(k => k.CreatedAtUtc)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        return rows.Select(ToDomain).ToArray();
    }

    public async Task UpdateKeyStatusAsync(string keyId, string status, DateTimeOffset? revokedAtUtc, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        DateTime? revokedStorage = revokedAtUtc.HasValue ? ToStorage(revokedAtUtc.Value) : null;
        await WriteAsync(() => context.Db.Updateable<PlatformApiKeyRow>()
            .SetColumns(k => k.Status == status)
            .SetColumns(k => k.RevokedAtUtc == revokedStorage)
            .Where(k => k.KeyId == keyId)
            .ExecuteCommandAsync(ct), ct).ConfigureAwait(false);
    }

    public async Task TouchKeyLastUsedAsync(string keyId, DateTimeOffset lastUsedAtUtc, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        DateTime ts = ToStorage(lastUsedAtUtc);
        await WriteAsync(() => context.Db.Updateable<PlatformApiKeyRow>()
            .SetColumns(k => k.LastUsedAtUtc == ts)
            .Where(k => k.KeyId == keyId)
            .ExecuteCommandAsync(ct), ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ApiGrant>> ListGrantsByAppAsync(string appId, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        List<PlatformApiGrantRow> rows = await context.Db.Queryable<PlatformApiGrantRow>()
            .Where(g => g.AppId == appId)
            .OrderBy(g => g.EndpointId)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        return rows.Select(ToDomain).ToArray();
    }

    public async Task ReplaceAppGrantsAsync(string appId, IReadOnlyList<ApiGrant> grants, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        await ExecuteInTransactionAsync(async txDb =>
        {
            await txDb.Deleteable<PlatformApiGrantRow>()
                .Where(g => g.AppId == appId)
                .ExecuteCommandAsync(ct)
                .ConfigureAwait(false);

            foreach (ApiGrant g in grants)
            {
                await txDb.Insertable(new PlatformApiGrantRow
                {
                    GrantKey = g.GrantKey,
                    AppId = g.AppId,
                    EndpointId = g.EndpointId,
                    Version = g.Version,
                    Enabled = g.Enabled,
                    RateLimitPerMinute = g.RateLimitPerMinute,
                    DailyQuota = g.DailyQuota,
                    MonthlyQuota = g.MonthlyQuota,
                    AllowedTenantsJson = JsonSerializer.Serialize(g.AllowedTenants),
                    TimeZoneId = string.IsNullOrWhiteSpace(g.TimeZoneId) ? "UTC" : g.TimeZoneId,
                    BillOnFailure = g.BillOnFailure,
                    UpdatedAtUtc = ToStorage(g.UpdatedAtUtc),
                }).ExecuteCommandAsync(ct).ConfigureAwait(false);
            }
        }, ct).ConfigureAwait(false);
    }

    public async Task<QuotaReservationResult> TryReserveQuotaAsync(
        string appId,
        string endpointId,
        int? dailyLimit,
        int? monthlyLimit,
        string timeZoneId,
        DateTimeOffset nowUtc,
        CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        bool checkDaily = dailyLimit is > 0;
        bool checkMonthly = monthlyLimit is > 0;
        if (!checkDaily && !checkMonthly)
        {
            return new QuotaReservationResult(true, null, []);
        }

        TimeZoneInfo tz = CustomerOpenApiService.ResolveTimeZoneOrThrow(string.IsNullOrWhiteSpace(timeZoneId) ? "UTC" : timeZoneId);
        DateTimeOffset localNow = TimeZoneInfo.ConvertTime(nowUtc, tz);
        string dayBucket = localNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string monthBucket = localNow.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        DateTime nowStorage = ToStorage(nowUtc);
        string table = QuotaTableName();

        QuotaReservationResult result = new(false, null, []);
        await ExecuteInTransactionAsync(async txDb =>
        {
            List<string> reservedKeys = [];
            if (checkDaily)
            {
                string dayKey = ApiQuotaUsage.BuildKey(appId, endpointId, "Day", dayBucket);
                int affected = await txDb.Ado.ExecuteCommandAsync(
                    $"""
                    INSERT INTO {table} (usagekey, appid, endpointid, periodkind, periodbucket, usedcount, updatedatutc)
                    VALUES (@usagekey, @appid, @endpointid, 'Day', @periodbucket, 1, @updatedatutc)
                    ON CONFLICT (usagekey) DO UPDATE
                    SET usedcount = {table}.usedcount + 1,
                        updatedatutc = EXCLUDED.updatedatutc
                    WHERE {table}.usedcount < @limit;
                    """,
                    new SugarParameter[]
                    {
                        new("@usagekey", dayKey),
                        new("@appid", appId),
                        new("@endpointid", endpointId),
                        new("@periodbucket", dayBucket),
                        new("@updatedatutc", nowStorage),
                        new("@limit", (long)dailyLimit!.Value),
                    }).ConfigureAwait(false);

                if (affected == 0)
                {
                    result = new QuotaReservationResult(false, "DailyQuotaExceeded", []);
                    return;
                }

                reservedKeys.Add(dayKey);
            }

            if (checkMonthly)
            {
                string monthKey = ApiQuotaUsage.BuildKey(appId, endpointId, "Month", monthBucket);
                int affected = await txDb.Ado.ExecuteCommandAsync(
                    $"""
                    INSERT INTO {table} (usagekey, appid, endpointid, periodkind, periodbucket, usedcount, updatedatutc)
                    VALUES (@usagekey, @appid, @endpointid, 'Month', @periodbucket, 1, @updatedatutc)
                    ON CONFLICT (usagekey) DO UPDATE
                    SET usedcount = {table}.usedcount + 1,
                        updatedatutc = EXCLUDED.updatedatutc
                    WHERE {table}.usedcount < @limit;
                    """,
                    new SugarParameter[]
                    {
                        new("@usagekey", monthKey),
                        new("@appid", appId),
                        new("@endpointid", endpointId),
                        new("@periodbucket", monthBucket),
                        new("@updatedatutc", nowStorage),
                        new("@limit", (long)monthlyLimit!.Value),
                    }).ConfigureAwait(false);

                if (affected == 0)
                {
                    // Explicitly deny BEFORE throwing rollback sentinel so daily usage is rolled back AND Allowed == false!
                    result = new QuotaReservationResult(false, "MonthlyQuotaExceeded", []);
                    throw new MonthlyQuotaRollbackException();
                }

                reservedKeys.Add(monthKey);
            }

            result = new QuotaReservationResult(true, null, reservedKeys);
        }, ct, swallowMonthlyRollback: true).ConfigureAwait(false);

        if (!result.Allowed && result.DeniedReason is null)
        {
            return new QuotaReservationResult(false, "MonthlyQuotaExceeded", []);
        }

        return result;
    }

    public async Task RefundQuotaAsync(IReadOnlyList<string> reservedUsageKeys, DateTimeOffset nowUtc, CancellationToken ct = default)
    {
        if (reservedUsageKeys.Count == 0)
        {
            return;
        }

        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        string table = QuotaTableName();
        DateTime nowStorage = ToStorage(nowUtc);

        await ExecuteInTransactionAsync(async txDb =>
        {
            foreach (string key in reservedUsageKeys)
            {
                await txDb.Ado.ExecuteCommandAsync(
                    $"""
                    UPDATE {table}
                    SET usedcount = CASE WHEN usedcount > 0 THEN usedcount - 1 ELSE 0 END,
                        updatedatutc = @updatedatutc
                    WHERE usagekey = @usagekey;
                    """,
                    new SugarParameter[]
                    {
                        new("@usagekey", key),
                        new("@updatedatutc", nowStorage),
                    }).ConfigureAwait(false);
            }
        }, ct).ConfigureAwait(false);
    }

    public async Task<ApiIdempotencyRecord?> GetIdempotencyAsync(string idemKey, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        PlatformApiIdempotencyRow? row = await context.Db.Queryable<PlatformApiIdempotencyRow>()
            .Where(r => r.IdemKey == idemKey)
            .FirstAsync(ct)
            .ConfigureAwait(false);
        return row is null
            ? null
            : new ApiIdempotencyRecord(row.IdemKey, row.AppId, row.EndpointId, row.IdempotencyKey, row.RequestSha256, row.RequestId, row.HttpStatus, row.ResponseJson, AsUtcOffset(row.CreatedAtUtc));
    }

    public async Task<bool> TryInsertIdempotencyAsync(ApiIdempotencyRecord record, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        string table = IdempotencyTableName();
        int rows = 0;
        await WriteAsync(async () =>
        {
            rows = await context.Db.Ado.ExecuteCommandAsync(
                $"""
                INSERT INTO {table} (idemkey, appid, endpointid, idempotencykey, requestsha256, requestid, httpstatus, responsejson, createdatutc)
                VALUES (@idemkey, @appid, @endpointid, @idempotencykey, @requestsha256, @requestid, @httpstatus, @responsejson, @createdatutc)
                ON CONFLICT (idemkey) DO NOTHING;
                """,
                new SugarParameter[]
                {
                    new("@idemkey", record.IdemKey),
                    new("@appid", record.AppId),
                    new("@endpointid", record.EndpointId),
                    new("@idempotencykey", record.IdempotencyKey),
                    new("@requestsha256", record.RequestSha256),
                    new("@requestid", record.RequestId),
                    new("@httpstatus", record.HttpStatus),
                    new("@responsejson", record.ResponseJson),
                    new("@createdatutc", ToStorage(record.CreatedAtUtc)),
                }).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
        return rows > 0;
    }

    public async Task UpdateIdempotencyResponseAsync(
        string idemKey,
        string requestId,
        int httpStatus,
        string responseJson,
        CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        await WriteAsync(() => context.Db.Updateable<PlatformApiIdempotencyRow>()
            .SetColumns(r => r.HttpStatus == httpStatus)
            .SetColumns(r => r.ResponseJson == responseJson)
            .Where(r => r.IdemKey == idemKey && r.RequestId == requestId)
            .ExecuteCommandAsync(ct), ct).ConfigureAwait(false);
    }

    public async Task DeletePendingIdempotencyAsync(
        string idemKey,
        string requestId,
        CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        await WriteAsync(() => context.Db.Deleteable<PlatformApiIdempotencyRow>()
            .Where(r => r.IdemKey == idemKey && r.RequestId == requestId && r.HttpStatus == 0)
            .ExecuteCommandAsync(ct), ct).ConfigureAwait(false);
    }

    public async Task InsertCallLogAsync(ApiCallLog entry, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        PlatformApiCallLogRow row = new()
        {
            CallLogId = entry.CallLogId,
            RequestId = entry.RequestId,
            ClientId = entry.ClientId,
            AppId = entry.AppId,
            KeyId = entry.KeyId,
            RuntimeId = string.IsNullOrWhiteSpace(entry.RuntimeId) ? "default" : entry.RuntimeId,
            TenantId = entry.TenantId,
            EndpointId = entry.EndpointId,
            EndpointVersion = entry.EndpointVersion,
            HttpStatus = entry.HttpStatus,
            BusinessStatus = entry.BusinessStatus,
            DurationMs = entry.DurationMs,
            OccurredAtUtc = ToStorage(entry.OccurredAtUtc),
            RunId = entry.RunId,
            SecondaryRunIdsJson = entry.SecondaryRunIds is { Count: > 0 } ? JsonSerializer.Serialize(entry.SecondaryRunIds) : null,
            InvocationId = entry.InvocationId,
            IsAcceptedAsync = entry.IsAcceptedAsync,
            CompletedAtUtc = entry.CompletedAtUtc.HasValue ? ToStorage(entry.CompletedAtUtc.Value) : null,
        };
        await WriteAsync(() => context.Db.Insertable(row).ExecuteCommandAsync(ct), ct).ConfigureAwait(false);
    }

    public async Task<ApiCallLog?> GetCallLogByRequestIdAsync(string requestId, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        PlatformApiCallLogRow? row = await context.Db.Queryable<PlatformApiCallLogRow>()
            .Where(l => l.RequestId == requestId)
            .FirstAsync(ct)
            .ConfigureAwait(false);
        return row is null ? null : ToDomain(row);
    }

    public async Task UpdateCallLogCompletionAsync(string requestId, string businessStatus, DateTimeOffset completedAtUtc, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        DateTime completedStorage = ToStorage(completedAtUtc);
        await WriteAsync(() => context.Db.Updateable<PlatformApiCallLogRow>()
            .SetColumns(l => l.BusinessStatus == businessStatus)
            .SetColumns(l => l.CompletedAtUtc == completedStorage)
            .Where(l => l.RequestId == requestId)
            .ExecuteCommandAsync(ct), ct).ConfigureAwait(false);
    }

    public async Task<(IReadOnlyList<ApiCallLog> Items, string? NextCursor, bool HasMore)> QueryCallLogsAsync(
        string? clientId = null,
        string? appId = null,
        string? endpointId = null,
        int? httpStatus = null,
        DateTimeOffset? fromUtc = null,
        DateTimeOffset? toUtc = null,
        string? cursor = null,
        int limit = 50,
        CancellationToken ct = default,
        string? tenantId = null)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        int bounded = Math.Clamp(limit, 1, 200);
        (DateTimeOffset? cursorOccurredAt, string? cursorCallLogId) = DecodeKeysetCursor(cursor);

        var query = context.Db.Queryable<PlatformApiCallLogRow>();
        if (!string.IsNullOrWhiteSpace(tenantId))
        {
            query = query.Where(l => l.TenantId == tenantId.Trim());
        }

        if (!string.IsNullOrWhiteSpace(clientId))
        {
            query = query.Where(l => l.ClientId == clientId.Trim());
        }

        if (!string.IsNullOrWhiteSpace(appId))
        {
            query = query.Where(l => l.AppId == appId.Trim());
        }

        if (!string.IsNullOrWhiteSpace(endpointId))
        {
            query = query.Where(l => l.EndpointId == endpointId.Trim());
        }

        if (httpStatus.HasValue)
        {
            query = query.Where(l => l.HttpStatus == httpStatus.Value);
        }

        if (fromUtc.HasValue)
        {
            DateTime fromStorage = ToStorage(fromUtc.Value);
            query = query.Where(l => l.OccurredAtUtc >= fromStorage);
        }

        if (toUtc.HasValue)
        {
            DateTime toStorage = ToStorage(toUtc.Value);
            query = query.Where(l => l.OccurredAtUtc < toStorage);
        }

        if (cursorOccurredAt.HasValue && !string.IsNullOrEmpty(cursorCallLogId))
        {
            DateTime cursorStorage = ToStorage(cursorOccurredAt.Value);
            string cid = cursorCallLogId;
            query = query.Where(
                "(occurredatutc < @cursorTime OR (occurredatutc = @cursorTime AND calllogid < @cursorId))",
                new { cursorTime = cursorStorage, cursorId = cid });
        }

        List<PlatformApiCallLogRow> rows = await query
            .OrderByDescending(l => l.OccurredAtUtc)
            .OrderByDescending(l => l.CallLogId)
            .Take(bounded + 1)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        bool hasMore = rows.Count > bounded;
        ApiCallLog[] items = rows.Take(bounded).Select(ToDomain).ToArray();
        string? nextCursor = hasMore && items.Length > 0
            ? EncodeKeysetCursor(items[^1].OccurredAtUtc, items[^1].CallLogId)
            : null;
        return (items, nextCursor, hasMore);
    }

    public async Task<IReadOnlyList<ApiCallLog>> ListCallLogsInWindowAsync(
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        string? clientId = null,
        string? appId = null,
        string? endpointId = null,
        CancellationToken ct = default,
        string? tenantId = null)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        DateTime fromStorage = ToStorage(fromUtc);
        DateTime toStorage = ToStorage(toUtc);
        var query = context.Db.Queryable<PlatformApiCallLogRow>()
            .Where(l => l.OccurredAtUtc >= fromStorage && l.OccurredAtUtc < toStorage);

        if (!string.IsNullOrWhiteSpace(tenantId))
        {
            query = query.Where(l => l.TenantId == tenantId.Trim());
        }

        if (!string.IsNullOrWhiteSpace(clientId))
        {
            query = query.Where(l => l.ClientId == clientId.Trim());
        }

        if (!string.IsNullOrWhiteSpace(appId))
        {
            query = query.Where(l => l.AppId == appId.Trim());
        }

        if (!string.IsNullOrWhiteSpace(endpointId))
        {
            query = query.Where(l => l.EndpointId == endpointId.Trim());
        }

        List<PlatformApiCallLogRow> rows = await query.OrderBy(l => l.OccurredAtUtc).ToListAsync(ct).ConfigureAwait(false);
        return rows.Select(ToDomain).ToArray();
    }

    public async Task<long> CountRequestsSinceAsync(string runtimeId, string? tenantId, DateTimeOffset fromUtc, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        DateTime fromStorage = ToStorage(fromUtc);
        var query = context.Db.Queryable<PlatformApiCallLogRow>()
            .Where(l => l.RuntimeId == runtimeId && l.OccurredAtUtc >= fromStorage);
        if (!string.IsNullOrWhiteSpace(tenantId))
        {
            query = query.Where(l => l.TenantId == tenantId);
        }

        return await query.CountAsync(ct).ConfigureAwait(false);
    }

    public async Task<long> CountErrorsSinceAsync(string runtimeId, string? tenantId, DateTimeOffset fromUtc, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        DateTime fromStorage = ToStorage(fromUtc);
        var query = context.Db.Queryable<PlatformApiCallLogRow>()
            .Where(l => l.RuntimeId == runtimeId && l.OccurredAtUtc >= fromStorage && l.HttpStatus >= 400);
        if (!string.IsNullOrWhiteSpace(tenantId))
        {
            query = query.Where(l => l.TenantId == tenantId);
        }

        return await query.CountAsync(ct).ConfigureAwait(false);
    }

    private string QuotaTableName() =>
        context.Provider == PlatformDbProvider.PostgreSql ? "platform.api_quota_usage" : "platform_api_quota_usage";

    private string IdempotencyTableName() =>
        context.Provider == PlatformDbProvider.PostgreSql ? "platform.api_idempotency" : "platform_api_idempotency";

    private async Task WriteAsync(Func<Task> action, CancellationToken ct)
    {
        if (context.SqliteWriteGate is not null)
        {
            await context.SqliteWriteGate.WaitAsync(ct).ConfigureAwait(false);
        }

        try
        {
            await action().ConfigureAwait(false);
        }
        finally
        {
            context.SqliteWriteGate?.Release();
        }
    }

    private async Task ExecuteInTransactionAsync(Func<ISqlSugarClient, Task> action, CancellationToken ct, bool swallowMonthlyRollback = false)
    {
        if (context.SqliteWriteGate is not null)
        {
            await context.SqliteWriteGate.WaitAsync(ct).ConfigureAwait(false);
        }

        try
        {
            using SqlSugarClient txDb = context.CreateTransactionalClient();
            await txDb.Ado.BeginTranAsync().ConfigureAwait(false);
            try
            {
                await action(txDb).ConfigureAwait(false);
                await txDb.Ado.CommitTranAsync().ConfigureAwait(false);
            }
            catch (MonthlyQuotaRollbackException) when (swallowMonthlyRollback)
            {
                try
                {
                    await txDb.Ado.RollbackTranAsync().ConfigureAwait(false);
                }
                catch
                {
                }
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

    private sealed class MonthlyQuotaRollbackException : Exception;

    private static DateTime ToStorage(DateTimeOffset utc) =>
        SqlSugarEcommerceResultRepository.ToStorageUtcTimestamp(utc);

    private static DateTimeOffset AsUtcOffset(DateTime dt) =>
        SqlSugarEcommerceResultRepository.AsUtcOffset(dt);

    private static string EncodeKeysetCursor(DateTimeOffset occurredAtUtc, string callLogId) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(
            $"ks:{occurredAtUtc.UtcDateTime.Ticks.ToString(CultureInfo.InvariantCulture)}:{callLogId}"));

    private static (DateTimeOffset? OccurredAtUtc, string? CallLogId) DecodeKeysetCursor(string? cursor)
    {
        if (string.IsNullOrWhiteSpace(cursor))
        {
            return (null, null);
        }

        try
        {
            string raw = Encoding.UTF8.GetString(Convert.FromBase64String(cursor.Trim()));
            if (raw.StartsWith("ks:", StringComparison.Ordinal))
            {
                int secondColon = raw.IndexOf(':', 3);
                if (secondColon > 3 &&
                    long.TryParse(raw[3..secondColon], NumberStyles.Integer, CultureInfo.InvariantCulture, out long ticks) &&
                    ticks >= DateTime.MinValue.Ticks &&
                    ticks <= DateTime.MaxValue.Ticks)
                {
                    string id = raw[(secondColon + 1)..];
                    if (!string.IsNullOrWhiteSpace(id))
                    {
                        return (new DateTimeOffset(ticks, TimeSpan.Zero), id);
                    }
                }
            }
        }
        catch (FormatException)
        {
        }

        throw new PlatformValidationException("Invalid pagination cursor.");
    }

    private static ApiClient ToDomain(PlatformApiClientRow r) =>
        new(r.ClientId, r.Name, r.ContactEmail, r.TenantId, r.IsActive, r.Notes, AsUtcOffset(r.CreatedAtUtc), AsUtcOffset(r.UpdatedAtUtc));

    private static ApiApplication ToDomain(PlatformApiAppRow r) =>
        new(r.AppId, r.ClientId, r.Name, r.Description, r.TenantId, string.IsNullOrWhiteSpace(r.RuntimeId) ? "default" : r.RuntimeId, r.IsActive, AsUtcOffset(r.CreatedAtUtc), AsUtcOffset(r.UpdatedAtUtc));

    private static ApiKey ToDomain(PlatformApiKeyRow r) =>
        new(
            r.KeyId, r.AppId, r.Label, r.KeyPrefix, r.SecretSha256, r.Status,
            AsUtcOffset(r.CreatedAtUtc),
            r.ExpiresAtUtc.HasValue ? AsUtcOffset(r.ExpiresAtUtc.Value) : null,
            r.RevokedAtUtc.HasValue ? AsUtcOffset(r.RevokedAtUtc.Value) : null,
            r.LastUsedAtUtc.HasValue ? AsUtcOffset(r.LastUsedAtUtc.Value) : null);

    private static ApiGrant ToDomain(PlatformApiGrantRow r) =>
        new(
            r.GrantKey, r.AppId, r.EndpointId, r.Version, r.Enabled,
            r.RateLimitPerMinute, r.DailyQuota, r.MonthlyQuota,
            JsonSerializer.Deserialize<string[]>(r.AllowedTenantsJson) ?? [],
            string.IsNullOrWhiteSpace(r.TimeZoneId) ? "UTC" : r.TimeZoneId,
            r.BillOnFailure,
            AsUtcOffset(r.UpdatedAtUtc));

    private static ApiCallLog ToDomain(PlatformApiCallLogRow r) =>
        new(
            r.CallLogId, r.RequestId, r.ClientId, r.AppId, r.KeyId,
            string.IsNullOrWhiteSpace(r.RuntimeId) ? "default" : r.RuntimeId,
            r.TenantId, r.EndpointId, r.EndpointVersion,
            r.HttpStatus, r.BusinessStatus, r.DurationMs,
            AsUtcOffset(r.OccurredAtUtc),
            r.RunId,
            string.IsNullOrWhiteSpace(r.SecondaryRunIdsJson) ? null : JsonSerializer.Deserialize<string[]>(r.SecondaryRunIdsJson),
            r.InvocationId,
            r.IsAcceptedAsync,
            r.CompletedAtUtc.HasValue ? AsUtcOffset(r.CompletedAtUtc.Value) : null);
}
