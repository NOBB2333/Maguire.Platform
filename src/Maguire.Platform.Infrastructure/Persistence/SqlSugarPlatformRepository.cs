using System.Text.Json;
using Maguire.Platform.Application.Ports;
using Maguire.Platform.Domain.Entities;
using Maguire.Platform.Domain.Exceptions;
using Maguire.Platform.Domain.Security;
using Microsoft.Data.Sqlite;
using Npgsql;
using SqlSugar;

namespace Maguire.Platform.Infrastructure.Persistence;

public sealed class SqlSugarPlatformRepository(SqlSugarPlatformDbContext context) : IPlatformRepository
{
    public Task EnsureInitializedAsync(CancellationToken ct = default) =>
        context.EnsureInitializedAsync(ct);

    public async Task<PlatformUser?> GetUserByUsernameAsync(string username, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        string normalized = username.Trim().ToLowerInvariant();
        PlatformUserRow? row = await context.Db.Queryable<PlatformUserRow>()
            .Where("LOWER(username) = @uname", new { uname = normalized })
            .FirstAsync(ct)
            .ConfigureAwait(false);
        return row is null ? null : ToDomain(row);
    }

    public async Task<PlatformUser?> GetUserByIdAsync(string userId, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        PlatformUserRow? row = await context.Db.Queryable<PlatformUserRow>()
            .Where(u => u.UserId == userId)
            .FirstAsync(ct)
            .ConfigureAwait(false);
        return row is null ? null : ToDomain(row);
    }

    public async Task<IReadOnlyList<PlatformUser>> ListUsersAsync(string? tenantId, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        var query = context.Db.Queryable<PlatformUserRow>();
        if (!string.IsNullOrWhiteSpace(tenantId))
        {
            query = query.Where(u => u.TenantId == tenantId);
        }

        List<PlatformUserRow> rows = await query
            .OrderBy(u => u.CreatedAtUtc)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        return rows.Select(ToDomain).ToArray();
    }

    public async Task UpsertUserAsync(PlatformUser user, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        PlatformUserRow row = new()
        {
            UserId = user.UserId,
            Username = user.Username,
            DisplayName = user.DisplayName,
            PasswordHash = user.PasswordHash,
            PasswordSalt = user.PasswordSalt,
            Role = user.Role.ToString(),
            TenantId = user.TenantId,
            IsActive = user.IsActive,
            CreatedAtUtc = SqlSugarEcommerceResultRepository.ToStorageUtcTimestamp(user.CreatedAtUtc),
        };
        await ExecuteWriteAsync(async () =>
        {
            try
            {
                await context.Db.Storageable(row).ExecuteCommandAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (IsUniqueConstraintViolation(ex))
            {
                throw new PlatformConflictException($"User '{user.Username}' already exists.");
            }
        }, ct).ConfigureAwait(false);
    }

    public async Task<bool> TryReserveDataSourceOwnershipAsync(string dataSourceId, string tenantId, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        string table = DataSourceTableName();
        DateTime nowUtc = SqlSugarEcommerceResultRepository.ToStorageUtcTimestamp(DateTimeOffset.UtcNow);

        bool reserved = false;
        await ExecuteInTransactionAsync(async txDb =>
        {
            if (context.Provider == PlatformDbProvider.PostgreSql)
            {
                await txDb.Ado.ExecuteCommandAsync(
                    "SELECT pg_advisory_xact_lock(hashtext(@lockKey));",
                    new SugarParameter[] { new("@lockKey", $"platform.ds::{dataSourceId}") }).ConfigureAwait(false);
            }

            List<string> owners = await txDb.Ado.SqlQueryAsync<string>(
                $"SELECT tenantid FROM {table} WHERE datasourceid = @datasourceid LIMIT 1;",
                new SugarParameter[] { new("@datasourceid", dataSourceId) }).ConfigureAwait(false);
            string? existingTenant = owners.FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(existingTenant))
            {
                if (!string.Equals(existingTenant, tenantId, StringComparison.Ordinal))
                {
                    throw new PlatformForbiddenException($"DataSource '{dataSourceId}' belongs to another tenant.");
                }

                reserved = false;
                return;
            }

            int inserted = await txDb.Ado.ExecuteCommandAsync(
                $"""
                INSERT INTO {table} (
                    datasourceid, tenantid, name, alloweddomainsjson, maxconcurrency, maxrequestspersecond,
                    protocolauthorizationnote, policyrevision, isactive, secretref, encryptedsigningsecret,
                    createdatutc, updatedatutc)
                VALUES (
                    @datasourceid, @tenantid, @name, '[]', 1, 1.0,
                    '', 0, @isactive, @secretref, @encryptedsigningsecret,
                    @createdatutc, @updatedatutc)
                ON CONFLICT (datasourceid) DO NOTHING;
                """,
                new SugarParameter[]
                {
                    new("@datasourceid", dataSourceId),
                    new("@tenantid", tenantId),
                    new("@name", "__reserving__"),
                    new("@isactive", false, System.Data.DbType.Boolean),
                    NullableStringParam("@secretref", null),
                    NullableStringParam("@encryptedsigningsecret", null),
                    new("@createdatutc", nowUtc),
                    new("@updatedatutc", nowUtc),
                }).ConfigureAwait(false);

            if (inserted == 0)
            {
                List<string> postOwners = await txDb.Ado.SqlQueryAsync<string>(
                    $"SELECT tenantid FROM {table} WHERE datasourceid = @datasourceid LIMIT 1;",
                    new SugarParameter[] { new("@datasourceid", dataSourceId) }).ConfigureAwait(false);
                string? postTenant = postOwners.FirstOrDefault();
                if (!string.Equals(postTenant, tenantId, StringComparison.Ordinal))
                {
                    throw new PlatformForbiddenException($"DataSource '{dataSourceId}' belongs to another tenant.");
                }

                reserved = false;
                return;
            }

            reserved = true;
        }, ct).ConfigureAwait(false);

        return reserved;
    }

    public async Task ReleaseDataSourceReservationIfUncommittedAsync(string dataSourceId, string tenantId, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        string table = DataSourceTableName();
        await ExecuteWriteAsync(
            () => context.Db.Ado.ExecuteCommandAsync(
                $"""
                DELETE FROM {table}
                WHERE datasourceid = @datasourceid
                  AND tenantid = @tenantid
                  AND policyrevision = 0
                  AND isactive = @isactive
                  AND name = '__reserving__';
                """,
                new SugarParameter[]
                {
                    new("@datasourceid", dataSourceId),
                    new("@tenantid", tenantId),
                    new("@isactive", false, System.Data.DbType.Boolean),
                }),
            ct).ConfigureAwait(false);
    }

    public async Task UpsertDataSourceAsync(AuthorizedDataSource dataSource, string? encryptedSigningSecret = null, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        string table = DataSourceTableName();
        string allowedDomainsJson = JsonSerializer.Serialize(dataSource.AllowedDomains);
        DateTime createdUtc = SqlSugarEcommerceResultRepository.ToStorageUtcTimestamp(dataSource.CreatedAtUtc);
        DateTime updatedUtc = SqlSugarEcommerceResultRepository.ToStorageUtcTimestamp(dataSource.UpdatedAtUtc);

        int rows = await ExecuteWriteWithResultAsync(
            () => context.Db.Ado.ExecuteCommandAsync(
                $"""
                INSERT INTO {table} (
                    datasourceid, tenantid, name, alloweddomainsjson, maxconcurrency, maxrequestspersecond,
                    protocolauthorizationnote, policyrevision, isactive, secretref, encryptedsigningsecret,
                    createdatutc, updatedatutc)
                VALUES (
                    @datasourceid, @tenantid, @name, @alloweddomainsjson, @maxconcurrency, @maxrequestspersecond,
                    @protocolauthorizationnote, @policyrevision, @isactive, @secretref, @encryptedsigningsecret,
                    @createdatutc, @updatedatutc)
                ON CONFLICT (datasourceid) DO UPDATE
                SET name = EXCLUDED.name,
                    alloweddomainsjson = EXCLUDED.alloweddomainsjson,
                    maxconcurrency = EXCLUDED.maxconcurrency,
                    maxrequestspersecond = EXCLUDED.maxrequestspersecond,
                    protocolauthorizationnote = EXCLUDED.protocolauthorizationnote,
                    policyrevision = EXCLUDED.policyrevision,
                    isactive = EXCLUDED.isactive,
                    secretref = EXCLUDED.secretref,
                    encryptedsigningsecret = EXCLUDED.encryptedsigningsecret,
                    updatedatutc = EXCLUDED.updatedatutc
                WHERE {table}.tenantid = EXCLUDED.tenantid;
                """,
                new SugarParameter[]
                {
                    new("@datasourceid", dataSource.DataSourceId),
                    new("@tenantid", dataSource.TenantId),
                    new("@name", dataSource.Name),
                    new("@alloweddomainsjson", allowedDomainsJson),
                    new("@maxconcurrency", dataSource.MaxConcurrency),
                    new("@maxrequestspersecond", dataSource.MaxRequestsPerSecond),
                    new("@protocolauthorizationnote", dataSource.ProtocolAuthorizationNote),
                    new("@policyrevision", dataSource.PolicyRevision),
                    new("@isactive", dataSource.IsActive, System.Data.DbType.Boolean),
                    NullableStringParam("@secretref", dataSource.SecretRef),
                    NullableStringParam("@encryptedsigningsecret", encryptedSigningSecret),
                    new("@createdatutc", createdUtc),
                    new("@updatedatutc", updatedUtc),
                }),
            ct).ConfigureAwait(false);

        if (rows == 0)
        {
            throw new PlatformForbiddenException($"DataSource '{dataSource.DataSourceId}' belongs to another tenant.");
        }
    }

    public async Task<AuthorizedDataSource?> GetDataSourceAsync(string dataSourceId, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        PlatformDataSourceRow? row = await context.Db.Queryable<PlatformDataSourceRow>()
            .Where(d => d.DataSourceId == dataSourceId)
            .FirstAsync(ct)
            .ConfigureAwait(false);
        return row is null || IsUncommittedDataSourceReservation(row) ? null : ToDomain(row);
    }

    public async Task<(AuthorizedDataSource DataSource, string? EncryptedSigningSecret)?> GetDataSourceWithSecretAsync(
        string dataSourceId,
        CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        PlatformDataSourceRow? row = await context.Db.Queryable<PlatformDataSourceRow>()
            .Where(d => d.DataSourceId == dataSourceId)
            .FirstAsync(ct)
            .ConfigureAwait(false);
        return row is null || IsUncommittedDataSourceReservation(row) ? null : (ToDomain(row), row.EncryptedSigningSecret);
    }

    public async Task<IReadOnlyList<AuthorizedDataSource>> ListDataSourcesAsync(string? tenantId, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        var query = context.Db.Queryable<PlatformDataSourceRow>();
        if (!string.IsNullOrWhiteSpace(tenantId))
        {
            query = query.Where(d => d.TenantId == tenantId);
        }

        List<PlatformDataSourceRow> rows = await query
            .OrderByDescending(d => d.UpdatedAtUtc)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        return rows.Where(static r => !IsUncommittedDataSourceReservation(r)).Select(ToDomain).ToArray();
    }

    public async Task<bool> ReserveSpiderPackageVersionAsync(SpiderArtifactRegistration reservation, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        string table = SpiderArtifactTableName();
        bool createdNew = false;

        await ExecuteInTransactionAsync(async txDb =>
        {
            if (context.Provider == PlatformDbProvider.PostgreSql)
            {
                await txDb.Ado.ExecuteCommandAsync(
                    "SELECT pg_advisory_xact_lock(hashtext(@lockKey));",
                    new SugarParameter[] { new("@lockKey", $"platform.spider_pkg::{reservation.PackageId}") }).ConfigureAwait(false);
            }

            List<string> otherTenants = await txDb.Ado.SqlQueryAsync<string>(
                $"SELECT tenantid FROM {table} WHERE (packageid = @packageid OR artifactid = @artifactid) AND tenantid <> @tenantid LIMIT 1;",
                new SugarParameter[]
                {
                    new("@packageid", reservation.PackageId),
                    new("@artifactid", reservation.ArtifactId),
                    new("@tenantid", reservation.TenantId),
                }).ConfigureAwait(false);
            if (otherTenants.Count > 0)
            {
                throw new PlatformForbiddenException($"Spider package '{reservation.PackageId}' belongs to another tenant.");
            }

            int inserted = await txDb.Ado.ExecuteCommandAsync(
                $"""
                INSERT INTO {table} (
                    artifactid, tenantid, packageid, version, contenthash, spiderid, sourcepath,
                    lifecyclestate, isdefaultactive, revision, registeredby, createdatutc, updatedatutc)
                VALUES (
                    @artifactid, @tenantid, @packageid, @version, @contenthash, @spiderid, @sourcepath,
                    @lifecyclestate, @isdefaultactive, @revision, @registeredby, @createdatutc, @updatedatutc)
                ON CONFLICT (artifactid) DO NOTHING;
                """,
                BuildSpiderArtifactParameters(
                    reservation with
                    {
                        LifecycleState = "Reserving",
                        IsDefaultActive = false,
                        Revision = 0,
                    })).ConfigureAwait(false);

            createdNew = inserted > 0;
        }, ct).ConfigureAwait(false);

        return createdNew;
    }

    public async Task RollbackSpiderReservationIfPendingAsync(string artifactId, string tenantId, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        string table = SpiderArtifactTableName();
        await ExecuteWriteAsync(
            () => context.Db.Ado.ExecuteCommandAsync(
                $"DELETE FROM {table} WHERE artifactid = @artifactid AND tenantid = @tenantid AND lifecyclestate = 'Reserving';",
                new SugarParameter[]
                {
                    new("@artifactid", artifactId),
                    new("@tenantid", tenantId),
                }),
            ct).ConfigureAwait(false);
    }

    public async Task UpsertSpiderArtifactAsync(SpiderArtifactRegistration artifact, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        string table = SpiderArtifactTableName();
        int rows = await ExecuteWriteWithResultAsync(
            () => context.Db.Ado.ExecuteCommandAsync(
                $"""
                INSERT INTO {table} (
                    artifactid, tenantid, packageid, version, contenthash, spiderid, sourcepath,
                    lifecyclestate, isdefaultactive, revision, registeredby, createdatutc, updatedatutc)
                VALUES (
                    @artifactid, @tenantid, @packageid, @version, @contenthash, @spiderid, @sourcepath,
                    @lifecyclestate, @isdefaultactive, @revision, @registeredby, @createdatutc, @updatedatutc)
                ON CONFLICT (artifactid) DO UPDATE
                SET contenthash = EXCLUDED.contenthash,
                    spiderid = EXCLUDED.spiderid,
                    sourcepath = EXCLUDED.sourcepath,
                    lifecyclestate = EXCLUDED.lifecyclestate,
                    isdefaultactive = EXCLUDED.isdefaultactive,
                    revision = EXCLUDED.revision,
                    registeredby = EXCLUDED.registeredby,
                    updatedatutc = EXCLUDED.updatedatutc
                WHERE {table}.tenantid = EXCLUDED.tenantid;
                """,
                BuildSpiderArtifactParameters(artifact)),
            ct).ConfigureAwait(false);

        if (rows == 0)
        {
            throw new PlatformForbiddenException($"Spider artifact '{artifact.ArtifactId}' belongs to another tenant.");
        }
    }

    public async Task<IReadOnlyList<SpiderArtifactRegistration>> ListSpiderArtifactsAsync(string? tenantId, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        var query = context.Db.Queryable<PlatformSpiderArtifactRow>()
            .Where(s => s.LifecycleState != "Reserving");
        if (!string.IsNullOrWhiteSpace(tenantId))
        {
            query = query.Where(s => s.TenantId == tenantId);
        }

        List<PlatformSpiderArtifactRow> rows = await query
            .OrderByDescending(s => s.UpdatedAtUtc)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        return rows.Select(ToDomain).ToArray();
    }

    public async Task UpsertRunBindingAsync(ManagedRunBinding binding, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        PlatformRunRegistryRow row = new()
        {
            RunId = binding.RunId,
            TenantId = binding.TenantId,
            SolutionId = binding.SolutionId,
            SpiderId = binding.SpiderId,
            SpiderVersion = binding.SpiderVersion,
            DataSourceId = binding.DataSourceId,
            State = binding.State,
            IsInputSealed = binding.IsInputSealed,
            CreatedBy = binding.CreatedBy,
            CreatedAtUtc = SqlSugarEcommerceResultRepository.ToStorageUtcTimestamp(binding.CreatedAtUtc),
            UpdatedAtUtc = SqlSugarEcommerceResultRepository.ToStorageUtcTimestamp(binding.UpdatedAtUtc),
        };
        await ExecuteWriteAsync(
            () => context.Db.Storageable(row).ExecuteCommandAsync(ct),
            ct).ConfigureAwait(false);
    }

    public async Task<ManagedRunBinding?> GetRunBindingAsync(string runId, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        PlatformRunRegistryRow? row = await context.Db.Queryable<PlatformRunRegistryRow>()
            .Where(r => r.RunId == runId)
            .FirstAsync(ct)
            .ConfigureAwait(false);
        return row is null ? null : ToDomain(row);
    }

    public async Task<IReadOnlyList<ManagedRunBinding>> ListRunBindingsAsync(string? tenantId, int limit, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        var query = context.Db.Queryable<PlatformRunRegistryRow>();
        if (!string.IsNullOrWhiteSpace(tenantId))
        {
            query = query.Where(r => r.TenantId == tenantId);
        }

        List<PlatformRunRegistryRow> rows = await query
            .OrderByDescending(r => r.CreatedAtUtc)
            .Take(Math.Clamp(limit, 1, 500))
            .ToListAsync(ct)
            .ConfigureAwait(false);
        return rows.Select(ToDomain).ToArray();
    }

    public async Task UpsertPlanBindingAsync(ManagedPlanBinding binding, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        PlatformPlanRegistryRow row = new()
        {
            PlanId = binding.PlanId,
            TenantId = binding.TenantId,
            SpiderId = binding.SpiderId,
            DataSourceId = binding.DataSourceId,
            TargetOperation = binding.TargetOperation,
            CreatedBy = binding.CreatedBy,
            CreatedAtUtc = SqlSugarEcommerceResultRepository.ToStorageUtcTimestamp(binding.CreatedAtUtc),
            UpdatedAtUtc = SqlSugarEcommerceResultRepository.ToStorageUtcTimestamp(binding.UpdatedAtUtc),
        };
        await ExecuteWriteAsync(
            () => context.Db.Storageable(row).ExecuteCommandAsync(ct),
            ct).ConfigureAwait(false);
    }

    public async Task<ManagedPlanBinding?> GetPlanBindingAsync(string planId, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        PlatformPlanRegistryRow? row = await context.Db.Queryable<PlatformPlanRegistryRow>()
            .Where(p => p.PlanId == planId)
            .FirstAsync(ct)
            .ConfigureAwait(false);
        return row is null ? null : ToDomain(row);
    }

    public async Task UpsertAlertRuleAsync(AlertRule rule, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        string table = AlertRuleTableName();
        DateTime createdUtc = SqlSugarEcommerceResultRepository.ToStorageUtcTimestamp(rule.CreatedAtUtc);

        int rows = await ExecuteWriteWithResultAsync(
            () => context.Db.Ado.ExecuteCommandAsync(
                $"""
                INSERT INTO {table} (ruleid, tenantid, name, metrickind, thresholdvalue, spiderid, isenabled, createdatutc)
                VALUES (@ruleid, @tenantid, @name, @metrickind, @thresholdvalue, @spiderid, @isenabled, @createdatutc)
                ON CONFLICT (ruleid) DO UPDATE
                SET name = EXCLUDED.name,
                    metrickind = EXCLUDED.metrickind,
                    thresholdvalue = EXCLUDED.thresholdvalue,
                    spiderid = EXCLUDED.spiderid,
                    isenabled = EXCLUDED.isenabled
                WHERE {table}.tenantid = EXCLUDED.tenantid;
                """,
                new SugarParameter[]
                {
                    new("@ruleid", rule.RuleId),
                    new("@tenantid", rule.TenantId),
                    new("@name", rule.Name),
                    new("@metrickind", rule.MetricKind.ToString()),
                    new("@thresholdvalue", rule.ThresholdValue),
                    NullableStringParam("@spiderid", rule.SpiderId),
                    new("@isenabled", rule.IsEnabled, System.Data.DbType.Boolean),
                    new("@createdatutc", createdUtc),
                }),
            ct).ConfigureAwait(false);

        if (rows == 0)
        {
            throw new PlatformForbiddenException($"AlertRule '{rule.RuleId}' belongs to another tenant.");
        }
    }

    public async Task<AlertRule?> GetAlertRuleAsync(string ruleId, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        PlatformAlertRuleRow? row = await context.Db.Queryable<PlatformAlertRuleRow>()
            .Where(r => r.RuleId == ruleId)
            .FirstAsync(ct)
            .ConfigureAwait(false);
        return row is null ? null : ToDomain(row);
    }

    public async Task<IReadOnlyList<AlertRule>> ListAlertRulesAsync(string? tenantId, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        return await ListAlertRulesCoreAsync(context.Db, tenantId, ct).ConfigureAwait(false);
    }

    public async Task InsertAlertIncidentAsync(AlertIncident incident, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        await ExecuteWriteAsync(
            () => InsertAlertIncidentCoreAsync(context.Db, incident, ct),
            ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<AlertIncident>> ListAlertIncidentsAsync(string? tenantId, int limit, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        var query = context.Db.Queryable<PlatformAlertIncidentRow>();
        if (!string.IsNullOrWhiteSpace(tenantId))
        {
            query = query.Where(i => i.TenantId == tenantId);
        }

        List<PlatformAlertIncidentRow> rows = await query
            .OrderByDescending(i => i.CreatedAtUtc)
            .Take(Math.Clamp(limit, 1, 500))
            .ToListAsync(ct)
            .ConfigureAwait(false);
        return rows.Select(ToDomain).ToArray();
    }

    public async Task InsertAuditEntryAsync(OperationAuditEntry entry, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        PlatformAuditLogRow row = new()
        {
            AuditId = entry.AuditId,
            TenantId = entry.TenantId,
            ActorUserId = entry.ActorUserId,
            ActorUsername = entry.ActorUsername,
            Action = entry.Action,
            ResourceType = entry.ResourceType,
            ResourceId = entry.ResourceId,
            DetailJson = entry.DetailJson,
            Succeeded = entry.Succeeded,
            OccurredAtUtc = SqlSugarEcommerceResultRepository.ToStorageUtcTimestamp(entry.OccurredAtUtc),
        };
        await ExecuteWriteAsync(
            () => context.Db.Insertable(row).ExecuteCommandAsync(ct),
            ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<OperationAuditEntry>> ListAuditEntriesAsync(string? tenantId, int limit, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        var query = context.Db.Queryable<PlatformAuditLogRow>();
        if (!string.IsNullOrWhiteSpace(tenantId))
        {
            query = query.Where(a => a.TenantId == tenantId);
        }

        List<PlatformAuditLogRow> rows = await query
            .OrderByDescending(a => a.OccurredAtUtc)
            .Take(Math.Clamp(limit, 1, 500))
            .ToListAsync(ct)
            .ConfigureAwait(false);
        return rows.Select(ToDomain).ToArray();
    }

    public async Task<T> ExecuteWebhookTransactionAsync<T>(
        Func<IWebhookTransactionContext, Task<T>> action,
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
            SqlSugarWebhookTransactionContext txContext = new(txDb, context.Provider);
            try
            {
                T result = await action(txContext).ConfigureAwait(false);
                if (txContext.AbortedByDuplicateInbox)
                {
                    await txDb.Ado.RollbackTranAsync().ConfigureAwait(false);
                }
                else
                {
                    await txDb.Ado.CommitTranAsync().ConfigureAwait(false);
                }

                return result;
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

    private static async Task<IReadOnlyList<AlertRule>> ListAlertRulesCoreAsync(
        ISqlSugarClient db,
        string? tenantId,
        CancellationToken ct)
    {
        var query = db.Queryable<PlatformAlertRuleRow>();
        if (!string.IsNullOrWhiteSpace(tenantId))
        {
            query = query.Where(r => r.TenantId == tenantId);
        }

        List<PlatformAlertRuleRow> rows = await query
            .OrderByDescending(r => r.CreatedAtUtc)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        return rows.Select(ToDomain).ToArray();
    }

    private static async Task InsertAlertIncidentCoreAsync(
        ISqlSugarClient db,
        AlertIncident incident,
        CancellationToken ct)
    {
        PlatformAlertIncidentRow row = new()
        {
            IncidentId = incident.IncidentId,
            RuleId = incident.RuleId,
            TenantId = incident.TenantId,
            RunId = incident.RunId,
            TaskId = incident.TaskId,
            Severity = incident.Severity,
            Message = incident.Message,
            PayloadJson = incident.PayloadJson,
            Acknowledged = incident.Acknowledged,
            CreatedAtUtc = SqlSugarEcommerceResultRepository.ToStorageUtcTimestamp(incident.CreatedAtUtc),
        };
        await db.Insertable(row).ExecuteCommandAsync(ct).ConfigureAwait(false);
    }

    private async Task ExecuteWriteAsync(Func<Task> action, CancellationToken ct)
    {
        if (context.SqliteWriteGate is not null)
        {
            await context.SqliteWriteGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await action().ConfigureAwait(false);
            }
            finally
            {
                context.SqliteWriteGate.Release();
            }
        }
        else
        {
            await action().ConfigureAwait(false);
        }
    }

    private async Task<T> ExecuteWriteWithResultAsync<T>(Func<Task<T>> action, CancellationToken ct)
    {
        if (context.SqliteWriteGate is not null)
        {
            await context.SqliteWriteGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                return await action().ConfigureAwait(false);
            }
            finally
            {
                context.SqliteWriteGate.Release();
            }
        }

        return await action().ConfigureAwait(false);
    }

    private async Task ExecuteInTransactionAsync(Func<SqlSugarClient, Task> action, CancellationToken ct)
    {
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
                await action(txDb).ConfigureAwait(false);
                await txDb.Ado.CommitTranAsync().ConfigureAwait(false);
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

    private string DataSourceTableName() =>
        context.Provider == PlatformDbProvider.PostgreSql ? "platform.datasources" : "platform_datasource";

    private string SpiderArtifactTableName() =>
        context.Provider == PlatformDbProvider.PostgreSql ? "platform.spider_artifacts" : "platform_spider_artifact";

    private string AlertRuleTableName() =>
        context.Provider == PlatformDbProvider.PostgreSql ? "platform.alert_rules" : "platform_alert_rule";

    private static bool IsUncommittedDataSourceReservation(PlatformDataSourceRow row) =>
        row.PolicyRevision == 0 && !row.IsActive && string.Equals(row.Name, "__reserving__", StringComparison.Ordinal);

    private static SugarParameter NullableStringParam(string name, string? value) =>
        new(name, (object?)value ?? DBNull.Value, System.Data.DbType.String);

    private static SugarParameter[] BuildSpiderArtifactParameters(SpiderArtifactRegistration artifact) =>
        [
            new("@artifactid", artifact.ArtifactId),
            new("@tenantid", artifact.TenantId),
            new("@packageid", artifact.PackageId),
            new("@version", artifact.Version),
            new("@contenthash", artifact.ContentHash),
            new("@spiderid", artifact.SpiderId),
            new("@sourcepath", artifact.SourcePath),
            new("@lifecyclestate", artifact.LifecycleState),
            new("@isdefaultactive", artifact.IsDefaultActive, System.Data.DbType.Boolean),
            new("@revision", artifact.Revision),
            new("@registeredby", artifact.RegisteredBy),
            new("@createdatutc", SqlSugarEcommerceResultRepository.ToStorageUtcTimestamp(artifact.CreatedAtUtc)),
            new("@updatedatutc", SqlSugarEcommerceResultRepository.ToStorageUtcTimestamp(artifact.UpdatedAtUtc)),
        ];

    internal static bool IsUniqueConstraintViolation(Exception ex)
    {
        for (Exception? cur = ex; cur is not null; cur = cur.InnerException)
        {
            if (cur is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                return true;
            }

            if (cur is SqliteException sqlEx &&
                (sqlEx.SqliteExtendedErrorCode is 1555 or 2067 ||
                 (sqlEx.SqliteErrorCode == 19 && sqlEx.Message.Contains("UNIQUE", StringComparison.OrdinalIgnoreCase))))
            {
                return true;
            }
        }

        return false;
    }

    private sealed class SqlSugarWebhookTransactionContext(ISqlSugarClient txDb, PlatformDbProvider provider) : IWebhookTransactionContext
    {
        public bool AbortedByDuplicateInbox { get; private set; }

        public async Task<bool> TryInsertInboxAsync(
            string inboxId,
            string eventId,
            string eventType,
            string tenantId,
            CancellationToken ct = default)
        {
            bool exists = await txDb.Queryable<PlatformWebhookInboxRow>()
                .Where(w => w.InboxId == inboxId)
                .AnyAsync(ct)
                .ConfigureAwait(false);
            if (exists)
            {
                return false;
            }

            try
            {
                await txDb.Insertable(new PlatformWebhookInboxRow
                {
                    InboxId = inboxId,
                    EventId = eventId,
                    EventType = eventType,
                    TenantId = tenantId,
                    ReceivedAtUtc = SqlSugarEcommerceResultRepository.ToStorageUtcTimestamp(DateTimeOffset.UtcNow),
                }).ExecuteCommandAsync(ct).ConfigureAwait(false);
                return true;
            }
            catch (Exception ex) when (IsUniqueConstraintViolation(ex))
            {
                AbortedByDuplicateInbox = true;
                return false;
            }
        }

        public Task<MonotonicProductUpsertOutcome> UpsertMonotonicProductSnapshotAsync(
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
            CancellationToken ct = default) =>
            SqlSugarEcommerceResultRepository.UpsertMonotonicProductSnapshotCoreAsync(
                txDb,
                provider,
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
                ct);

        public Task<IReadOnlyList<AlertRule>> ListAlertRulesAsync(string tenantId, CancellationToken ct = default) =>
            ListAlertRulesCoreAsync(txDb, tenantId, ct);

        public Task InsertAlertIncidentAsync(AlertIncident incident, CancellationToken ct = default) =>
            InsertAlertIncidentCoreAsync(txDb, incident, ct);
    }

    private static DateTimeOffset AsUtcOffset(DateTime dt) =>
        SqlSugarEcommerceResultRepository.AsUtcOffset(dt);

    private static PlatformUser ToDomain(PlatformUserRow row) =>
        new(
            row.UserId,
            row.Username,
            row.DisplayName,
            row.PasswordHash,
            row.PasswordSalt,
            Enum.Parse<PlatformRole>(row.Role, ignoreCase: true),
            row.TenantId,
            row.IsActive,
            AsUtcOffset(row.CreatedAtUtc));

    private static AuthorizedDataSource ToDomain(PlatformDataSourceRow row) =>
        new(
            row.DataSourceId,
            row.TenantId,
            row.Name,
            JsonSerializer.Deserialize<string[]>(row.AllowedDomainsJson) ?? [],
            row.MaxConcurrency,
            row.MaxRequestsPerSecond,
            row.ProtocolAuthorizationNote,
            row.PolicyRevision,
            row.IsActive,
            AsUtcOffset(row.CreatedAtUtc),
            AsUtcOffset(row.UpdatedAtUtc),
            row.SecretRef,
            !string.IsNullOrWhiteSpace(row.EncryptedSigningSecret) || !string.IsNullOrWhiteSpace(row.SecretRef));

    private static SpiderArtifactRegistration ToDomain(PlatformSpiderArtifactRow row) =>
        new(
            row.ArtifactId,
            row.TenantId,
            row.PackageId,
            row.Version,
            row.ContentHash,
            row.SpiderId,
            row.SourcePath,
            row.LifecycleState,
            row.IsDefaultActive,
            row.Revision,
            row.RegisteredBy,
            AsUtcOffset(row.CreatedAtUtc),
            AsUtcOffset(row.UpdatedAtUtc));

    private static ManagedRunBinding ToDomain(PlatformRunRegistryRow row) =>
        new(
            row.RunId,
            row.TenantId,
            row.SolutionId,
            row.SpiderId,
            row.SpiderVersion,
            row.DataSourceId,
            row.State,
            row.IsInputSealed,
            row.CreatedBy,
            AsUtcOffset(row.CreatedAtUtc),
            AsUtcOffset(row.UpdatedAtUtc));

    private static ManagedPlanBinding ToDomain(PlatformPlanRegistryRow row) =>
        new(
            row.PlanId,
            row.TenantId,
            row.SpiderId,
            row.DataSourceId,
            row.TargetOperation,
            row.CreatedBy,
            AsUtcOffset(row.CreatedAtUtc),
            AsUtcOffset(row.UpdatedAtUtc));

    private static AlertRule ToDomain(PlatformAlertRuleRow row) =>
        new(
            row.RuleId,
            row.TenantId,
            row.Name,
            Enum.Parse<AlertMetricKind>(row.MetricKind, ignoreCase: true),
            row.ThresholdValue,
            row.SpiderId,
            row.IsEnabled,
            AsUtcOffset(row.CreatedAtUtc));

    private static AlertIncident ToDomain(PlatformAlertIncidentRow row) =>
        new(
            row.IncidentId,
            row.RuleId,
            row.TenantId,
            row.RunId,
            row.TaskId,
            row.Severity,
            row.Message,
            row.PayloadJson,
            row.Acknowledged,
            AsUtcOffset(row.CreatedAtUtc));

    private static OperationAuditEntry ToDomain(PlatformAuditLogRow row) =>
        new(
            row.AuditId,
            row.TenantId,
            row.ActorUserId,
            row.ActorUsername,
            row.Action,
            row.ResourceType,
            row.ResourceId,
            row.DetailJson,
            row.Succeeded,
            AsUtcOffset(row.OccurredAtUtc));
}
