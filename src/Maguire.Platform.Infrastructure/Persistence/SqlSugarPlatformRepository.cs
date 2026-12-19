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

    public async Task<IReadOnlyList<PlatformRoleRecord>> ListRolesAsync(CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        List<PlatformRoleRow> rows = await context.Db.Queryable<PlatformRoleRow>()
            .OrderBy(r => r.RoleName)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        return rows.Select(static r => new PlatformRoleRecord(
            r.RoleName,
            r.Description,
            JsonSerializer.Deserialize<string[]>(r.PermissionsJson) ?? [],
            AsUtcOffset(r.UpdatedAtUtc))).ToArray();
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
        string runtimeId = NormalizeRuntimeId(reservation.RuntimeId);
        bool createdNew = false;

        await ExecuteInTransactionAsync(async txDb =>
        {
            if (context.Provider == PlatformDbProvider.PostgreSql)
            {
                await txDb.Ado.ExecuteCommandAsync(
                    "SELECT pg_advisory_xact_lock(hashtext(@lockKey));",
                    new SugarParameter[] { new("@lockKey", $"platform.spider_pkg::{runtimeId}::{reservation.PackageId}") }).ConfigureAwait(false);
            }

            List<string> otherTenants = await txDb.Ado.SqlQueryAsync<string>(
                $"SELECT tenantid FROM {table} WHERE runtimeid = @runtimeid AND (packageid = @packageid OR artifactid = @artifactid) AND tenantid <> @tenantid LIMIT 1;",
                new SugarParameter[]
                {
                    new("@runtimeid", runtimeId),
                    new("@packageid", reservation.PackageId),
                    new("@artifactid", reservation.ArtifactId),
                    new("@tenantid", reservation.TenantId),
                }).ConfigureAwait(false);
            if (otherTenants.Count > 0)
            {
                throw new PlatformForbiddenException($"Spider package '{reservation.PackageId}' on runtime '{runtimeId}' belongs to another tenant.");
            }

            int inserted = await txDb.Ado.ExecuteCommandAsync(
                $"""
                INSERT INTO {table} (
                    artifactid, tenantid, packageid, version, contenthash, spiderid, sourcepath,
                    lifecyclestate, isdefaultactive, revision, registeredby, createdatutc, updatedatutc,
                    runtimeid, spideridsjson)
                VALUES (
                    @artifactid, @tenantid, @packageid, @version, @contenthash, @spiderid, @sourcepath,
                    @lifecyclestate, @isdefaultactive, @revision, @registeredby, @createdatutc, @updatedatutc,
                    @runtimeid, @spideridsjson)
                ON CONFLICT (artifactid) DO NOTHING;
                """,
                BuildSpiderArtifactParameters(
                    reservation with
                    {
                        RuntimeId = runtimeId,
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
                    lifecyclestate, isdefaultactive, revision, registeredby, createdatutc, updatedatutc,
                    runtimeid, spideridsjson)
                VALUES (
                    @artifactid, @tenantid, @packageid, @version, @contenthash, @spiderid, @sourcepath,
                    @lifecyclestate, @isdefaultactive, @revision, @registeredby, @createdatutc, @updatedatutc,
                    @runtimeid, @spideridsjson)
                ON CONFLICT (artifactid) DO UPDATE
                SET contenthash = EXCLUDED.contenthash,
                    spiderid = EXCLUDED.spiderid,
                    sourcepath = EXCLUDED.sourcepath,
                    lifecyclestate = EXCLUDED.lifecyclestate,
                    isdefaultactive = EXCLUDED.isdefaultactive,
                    revision = EXCLUDED.revision,
                    registeredby = EXCLUDED.registeredby,
                    updatedatutc = EXCLUDED.updatedatutc,
                    runtimeid = EXCLUDED.runtimeid,
                    spideridsjson = EXCLUDED.spideridsjson
                WHERE {table}.tenantid = EXCLUDED.tenantid;
                """,
                BuildSpiderArtifactParameters(artifact)),
            ct).ConfigureAwait(false);

        if (rows == 0)
        {
            throw new PlatformForbiddenException($"Spider artifact '{artifact.ArtifactId}' belongs to another tenant.");
        }
    }

    public Task<IReadOnlyList<SpiderArtifactRegistration>> ListSpiderArtifactsAsync(string? tenantId, CancellationToken ct = default) =>
        ListSpiderArtifactsForRuntimeAsync(null, tenantId, ct);

    public async Task<IReadOnlyList<SpiderArtifactRegistration>> ListSpiderArtifactsForRuntimeAsync(string? runtimeId, string? tenantId, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        var query = context.Db.Queryable<PlatformSpiderArtifactRow>()
            .Where(s => s.LifecycleState != "Reserving");
        if (!string.IsNullOrWhiteSpace(runtimeId))
        {
            string rt = runtimeId.Trim();
            query = query.Where(s => s.RuntimeId == rt);
        }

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
        string runtimeId = NormalizeRuntimeId(binding.RuntimeId);
        string bindingKey = BuildRuntimeBindingKey(runtimeId, binding.RunId);
        string table = RunRegistryTableName();
        DateTime createdUtc = SqlSugarEcommerceResultRepository.ToStorageUtcTimestamp(binding.CreatedAtUtc);
        DateTime updatedUtc = SqlSugarEcommerceResultRepository.ToStorageUtcTimestamp(binding.UpdatedAtUtc);

        int rows = await ExecuteWriteWithResultAsync(
            () => context.Db.Ado.ExecuteCommandAsync(
                $"""
                INSERT INTO {table} (
                    bindingkey, runid, tenantid, solutionid, spiderid, spiderversion, datasourceid,
                    state, isinputsealed, createdby, createdatutc, updatedatutc, runtimeid, sourcekind, planid)
                VALUES (
                    @bindingkey, @runid, @tenantid, @solutionid, @spiderid, @spiderversion, @datasourceid,
                    @state, @isinputsealed, @createdby, @createdatutc, @updatedatutc, @runtimeid, @sourcekind, @planid)
                ON CONFLICT (bindingkey) DO UPDATE
                SET solutionid = EXCLUDED.solutionid,
                    spiderid = EXCLUDED.spiderid,
                    spiderversion = EXCLUDED.spiderversion,
                    datasourceid = EXCLUDED.datasourceid,
                    state = EXCLUDED.state,
                    isinputsealed = EXCLUDED.isinputsealed,
                    updatedatutc = EXCLUDED.updatedatutc,
                    sourcekind = EXCLUDED.sourcekind,
                    planid = EXCLUDED.planid
                WHERE {table}.tenantid = EXCLUDED.tenantid;
                """,
                new SugarParameter[]
                {
                    new("@bindingkey", bindingKey),
                    new("@runid", binding.RunId.Trim()),
                    new("@tenantid", binding.TenantId),
                    new("@solutionid", binding.SolutionId),
                    new("@spiderid", binding.SpiderId),
                    new("@spiderversion", binding.SpiderVersion),
                    NullableStringParam("@datasourceid", binding.DataSourceId),
                    new("@state", binding.State),
                    new("@isinputsealed", binding.IsInputSealed, System.Data.DbType.Boolean),
                    new("@createdby", binding.CreatedBy),
                    new("@createdatutc", createdUtc),
                    new("@updatedatutc", updatedUtc),
                    new("@runtimeid", runtimeId),
                    NullableStringParam("@sourcekind", binding.SourceKind),
                    NullableStringParam("@planid", binding.PlanId),
                }),
            ct).ConfigureAwait(false);

        if (rows == 0)
        {
            throw new PlatformForbiddenException($"Run '{binding.RunId}' on runtime '{runtimeId}' belongs to another tenant.");
        }
    }

    public Task<ManagedRunBinding?> GetRunBindingAsync(string runId, CancellationToken ct = default) =>
        GetRunBindingAsync(PlatformRuntimeContext.CurrentRuntimeId, runId, ct);

    public async Task<ManagedRunBinding?> GetRunBindingAsync(string runtimeId, string runId, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        string rt = NormalizeRuntimeId(runtimeId);
        string bindingKey = BuildRuntimeBindingKey(rt, runId);
        PlatformRunRegistryRow? row = await context.Db.Queryable<PlatformRunRegistryRow>()
            .Where(r => r.BindingKey == bindingKey || (r.RuntimeId == rt && r.RunId == runId))
            .FirstAsync(ct)
            .ConfigureAwait(false);
        return row is null ? null : ToDomain(row);
    }

    public async Task<IReadOnlyList<ManagedRunBinding>> GetRunBindingsByIdsAsync(string runtimeId, IReadOnlyList<string> runIds, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        if (runIds.Count == 0)
        {
            return [];
        }

        string rt = NormalizeRuntimeId(runtimeId);
        string[] ids = runIds.Distinct(StringComparer.Ordinal).ToArray();
        List<PlatformRunRegistryRow> rows = await context.Db.Queryable<PlatformRunRegistryRow>()
            .Where(r => r.RuntimeId == rt && ids.Contains(r.RunId))
            .ToListAsync(ct)
            .ConfigureAwait(false);
        return rows.Select(ToDomain).ToArray();
    }

    public Task<IReadOnlyList<ManagedRunBinding>> ListRunBindingsAsync(string? tenantId, int limit, CancellationToken ct = default) =>
        ListRunBindingsAsync(null, tenantId, limit, ct);

    public async Task<IReadOnlyList<ManagedRunBinding>> ListRunBindingsAsync(string? runtimeId, string? tenantId, int limit, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        var query = context.Db.Queryable<PlatformRunRegistryRow>();
        if (!string.IsNullOrWhiteSpace(runtimeId))
        {
            string rt = runtimeId.Trim();
            query = query.Where(r => r.RuntimeId == rt);
        }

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
        string runtimeId = NormalizeRuntimeId(binding.RuntimeId);
        string bindingKey = BuildRuntimeBindingKey(runtimeId, binding.PlanId);
        string table = PlanRegistryTableName();
        DateTime createdUtc = SqlSugarEcommerceResultRepository.ToStorageUtcTimestamp(binding.CreatedAtUtc);
        DateTime updatedUtc = SqlSugarEcommerceResultRepository.ToStorageUtcTimestamp(binding.UpdatedAtUtc);

        int rows = await ExecuteWriteWithResultAsync(
            () => context.Db.Ado.ExecuteCommandAsync(
                $"""
                INSERT INTO {table} (
                    bindingkey, planid, tenantid, spiderid, datasourceid, targetoperation,
                    createdby, createdatutc, updatedatutc, runtimeid)
                VALUES (
                    @bindingkey, @planid, @tenantid, @spiderid, @datasourceid, @targetoperation,
                    @createdby, @createdatutc, @updatedatutc, @runtimeid)
                ON CONFLICT (bindingkey) DO UPDATE
                SET spiderid = EXCLUDED.spiderid,
                    datasourceid = EXCLUDED.datasourceid,
                    targetoperation = EXCLUDED.targetoperation,
                    updatedatutc = EXCLUDED.updatedatutc
                WHERE {table}.tenantid = EXCLUDED.tenantid;
                """,
                new SugarParameter[]
                {
                    new("@bindingkey", bindingKey),
                    new("@planid", binding.PlanId.Trim()),
                    new("@tenantid", binding.TenantId),
                    new("@spiderid", binding.SpiderId),
                    NullableStringParam("@datasourceid", binding.DataSourceId),
                    NullableStringParam("@targetoperation", binding.TargetOperation),
                    new("@createdby", binding.CreatedBy),
                    new("@createdatutc", createdUtc),
                    new("@updatedatutc", updatedUtc),
                    new("@runtimeid", runtimeId),
                }),
            ct).ConfigureAwait(false);

        if (rows == 0)
        {
            throw new PlatformForbiddenException($"Plan '{binding.PlanId}' on runtime '{runtimeId}' belongs to another tenant.");
        }
    }

    public Task<ManagedPlanBinding?> GetPlanBindingAsync(string planId, CancellationToken ct = default) =>
        GetPlanBindingAsync(PlatformRuntimeContext.CurrentRuntimeId, planId, ct);

    public async Task<ManagedPlanBinding?> GetPlanBindingAsync(string runtimeId, string planId, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        string rt = NormalizeRuntimeId(runtimeId);
        string bindingKey = BuildRuntimeBindingKey(rt, planId);
        PlatformPlanRegistryRow? row = await context.Db.Queryable<PlatformPlanRegistryRow>()
            .Where(p => p.BindingKey == bindingKey || (p.RuntimeId == rt && p.PlanId == planId))
            .FirstAsync(ct)
            .ConfigureAwait(false);
        return row is null ? null : ToDomain(row);
    }

    public async Task<MonitoringSettingsRecord?> GetMonitoringSettingsAsync(CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        PlatformMonitoringSettingsRow? row = await context.Db.Queryable<PlatformMonitoringSettingsRow>()
            .Where(s => s.SettingsKey == "global")
            .FirstAsync(ct)
            .ConfigureAwait(false);
        return row is null
            ? null
            : new MonitoringSettingsRecord(
                row.MetricSamplingEnabled,
                row.SamplingIntervalSeconds,
                row.MetricRetentionDays,
                row.ShortCacheTtlSeconds,
                AsUtcOffset(row.UpdatedAtUtc));
    }

    public async Task UpsertMonitoringSettingsAsync(MonitoringSettingsRecord settings, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        PlatformMonitoringSettingsRow row = new()
        {
            SettingsKey = "global",
            MetricSamplingEnabled = settings.MetricSamplingEnabled,
            SamplingIntervalSeconds = Math.Clamp(settings.SamplingIntervalSeconds, 10, 3600),
            MetricRetentionDays = Math.Clamp(settings.MetricRetentionDays, 1, 365),
            ShortCacheTtlSeconds = Math.Clamp(settings.ShortCacheTtlSeconds, 1, 10),
            UpdatedAtUtc = SqlSugarEcommerceResultRepository.ToStorageUtcTimestamp(settings.UpdatedAtUtc),
        };
        await ExecuteWriteAsync(
            () => context.Db.Storageable(row).ExecuteCommandAsync(ct),
            ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ManagedPlanBinding>> ListPlanBindingsAsync(string? runtimeId, string? tenantId, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        var query = context.Db.Queryable<PlatformPlanRegistryRow>();
        if (!string.IsNullOrWhiteSpace(runtimeId))
        {
            string rt = runtimeId.Trim();
            query = query.Where(p => p.RuntimeId == rt);
        }

        if (!string.IsNullOrWhiteSpace(tenantId))
        {
            query = query.Where(p => p.TenantId == tenantId);
        }

        List<PlatformPlanRegistryRow> rows = await query
            .OrderByDescending(p => p.UpdatedAtUtc)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        return rows.Select(ToDomain).ToArray();
    }

    public async Task UpsertAlertRuleAsync(AlertRule rule, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        string table = AlertRuleTableName();
        DateTime createdUtc = SqlSugarEcommerceResultRepository.ToStorageUtcTimestamp(rule.CreatedAtUtc);

        int rows = await ExecuteWriteWithResultAsync(
            () => context.Db.Ado.ExecuteCommandAsync(
                $"""
                INSERT INTO {table} (
                    ruleid, tenantid, name, metrickind, thresholdvalue, spiderid, isenabled, createdatutc,
                    runtimeid, windowseconds, distincttargetsonly)
                VALUES (
                    @ruleid, @tenantid, @name, @metrickind, @thresholdvalue, @spiderid, @isenabled, @createdatutc,
                    @runtimeid, @windowseconds, @distincttargetsonly)
                ON CONFLICT (ruleid) DO UPDATE
                SET name = EXCLUDED.name,
                    metrickind = EXCLUDED.metrickind,
                    thresholdvalue = EXCLUDED.thresholdvalue,
                    spiderid = EXCLUDED.spiderid,
                    isenabled = EXCLUDED.isenabled,
                    runtimeid = EXCLUDED.runtimeid,
                    windowseconds = EXCLUDED.windowseconds,
                    distincttargetsonly = EXCLUDED.distincttargetsonly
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
                    NullableStringParam("@runtimeid", rule.RuntimeId),
                    new("@windowseconds", rule.WindowSeconds <= 0 ? 300 : rule.WindowSeconds),
                    new("@distincttargetsonly", rule.DistinctTargetsOnly, System.Data.DbType.Boolean),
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

    public async Task<AlertIncident?> GetAlertIncidentAsync(string incidentId, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        PlatformAlertIncidentRow? row = await context.Db.Queryable<PlatformAlertIncidentRow>()
            .Where(i => i.IncidentId == incidentId)
            .FirstAsync(ct)
            .ConfigureAwait(false);
        return row is null ? null : ToDomain(row);
    }

    public async Task UpdateAlertIncidentAsync(AlertIncident incident, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        await ExecuteWriteAsync(
            () => context.Db.Updateable(ToIncidentRow(incident)).ExecuteCommandAsync(ct),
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
            .OrderByDescending(i => i.LastOccurredAtUtc)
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
            RuntimeId = string.IsNullOrWhiteSpace(entry.RuntimeId) ? "default" : entry.RuntimeId,
        };
        await ExecuteWriteAsync(
            () => context.Db.Insertable(row).ExecuteCommandAsync(ct),
            ct).ConfigureAwait(false);
    }

    public async Task UpsertRuntimeConnectionAsync(RuntimeConnection connection, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        PlatformRuntimeConnectionRow row = new()
        {
            RuntimeId = connection.RuntimeId,
            Name = connection.Name,
            BaseUrl = connection.BaseUrl,
            AuthKind = connection.AuthKind,
            EncryptedCredential = connection.EncryptedCredential,
            CredentialRef = connection.CredentialRef,
            IsEnabled = connection.IsEnabled,
            IsDefault = connection.IsDefault,
            LastTestedAtUtc = connection.LastTestedAtUtc.HasValue
                ? SqlSugarEcommerceResultRepository.ToStorageUtcTimestamp(connection.LastTestedAtUtc.Value)
                : null,
            LastHealthState = connection.LastHealthState,
            CachedCapabilitiesJson = connection.CachedCapabilitiesJson,
            UpdatedAtUtc = SqlSugarEcommerceResultRepository.ToStorageUtcTimestamp(connection.UpdatedAtUtc),
        };
        await ExecuteWriteAsync(
            () => context.Db.Storageable(row).ExecuteCommandAsync(ct),
            ct).ConfigureAwait(false);
    }

    public async Task<RuntimeConnection?> GetRuntimeConnectionAsync(string runtimeId, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        PlatformRuntimeConnectionRow? row = await context.Db.Queryable<PlatformRuntimeConnectionRow>()
            .Where(r => r.RuntimeId == runtimeId)
            .FirstAsync(ct)
            .ConfigureAwait(false);
        return row is null ? null : ToDomain(row);
    }

    public async Task<IReadOnlyList<RuntimeConnection>> ListRuntimeConnectionsAsync(CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        List<PlatformRuntimeConnectionRow> rows = await context.Db.Queryable<PlatformRuntimeConnectionRow>()
            .OrderByDescending(r => r.IsDefault)
            .OrderBy(r => r.RuntimeId)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        return rows.Select(ToDomain).ToArray();
    }

    public async Task UpsertMetricBucketAsync(MetricBucket bucket, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        string table = MetricBucketTableName();
        DateTime bucketStart = SqlSugarEcommerceResultRepository.ToStorageUtcTimestamp(bucket.BucketStartUtc);
        await ExecuteWriteAsync(
            () => context.Db.Ado.ExecuteCommandAsync(
                $"""
                INSERT INTO {table} (
                    bucketid, runtimeid, tenantid, metricname, dimensionkey, bucketstartutc,
                    samplecount, lastvalue, minvalue, maxvalue, deltavalue)
                VALUES (
                    @bucketid, @runtimeid, @tenantid, @metricname, @dimensionkey, @bucketstartutc,
                    @samplecount, @lastvalue, @minvalue, @maxvalue, @deltavalue)
                ON CONFLICT (runtimeid, tenantid, metricname, dimensionkey, bucketstartutc) DO UPDATE
                SET samplecount = {table}.samplecount + EXCLUDED.samplecount,
                    lastvalue = EXCLUDED.lastvalue,
                    minvalue = CASE WHEN EXCLUDED.minvalue < {table}.minvalue THEN EXCLUDED.minvalue ELSE {table}.minvalue END,
                    maxvalue = CASE WHEN EXCLUDED.maxvalue > {table}.maxvalue THEN EXCLUDED.maxvalue ELSE {table}.maxvalue END,
                    deltavalue = CASE
                        WHEN EXCLUDED.deltavalue IS NULL THEN {table}.deltavalue
                        WHEN {table}.deltavalue IS NULL THEN EXCLUDED.deltavalue
                        ELSE {table}.deltavalue + EXCLUDED.deltavalue
                    END;
                """,
                new SugarParameter[]
                {
                    new("@bucketid", bucket.BucketId),
                    new("@runtimeid", bucket.RuntimeId),
                    new("@tenantid", bucket.TenantId),
                    new("@metricname", bucket.MetricName),
                    new("@dimensionkey", bucket.DimensionKey),
                    new("@bucketstartutc", bucketStart),
                    new("@samplecount", bucket.SampleCount),
                    new("@lastvalue", bucket.LastValue),
                    new("@minvalue", bucket.MinValue),
                    new("@maxvalue", bucket.MaxValue),
                    new("@deltavalue", (object?)bucket.DeltaValue ?? DBNull.Value, System.Data.DbType.Double),
                }),
            ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<MetricBucket>> QueryMetricBucketsAsync(
        string runtimeId,
        string? tenantId,
        IReadOnlyList<string>? metricNames,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        string rt = string.IsNullOrWhiteSpace(runtimeId) ? "default" : runtimeId.Trim();
        DateTime fromStorage = SqlSugarEcommerceResultRepository.ToStorageUtcTimestamp(fromUtc);
        DateTime toStorage = SqlSugarEcommerceResultRepository.ToStorageUtcTimestamp(toUtc);

        var query = context.Db.Queryable<PlatformMetricBucketRow>()
            .Where(b => b.RuntimeId == rt && b.BucketStartUtc >= fromStorage && b.BucketStartUtc <= toStorage);

        if (!string.IsNullOrWhiteSpace(tenantId))
        {
            string t = tenantId.Trim();
            query = query.Where(b => b.TenantId == t || b.TenantId == "*");
        }

        if (metricNames is { Count: > 0 })
        {
            string[] names = metricNames.Distinct(StringComparer.Ordinal).ToArray();
            query = query.Where(b => names.Contains(b.MetricName));
        }

        List<PlatformMetricBucketRow> rows = await query
            .OrderBy(b => b.BucketStartUtc)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        return rows.Select(ToDomain).ToArray();
    }

    public async Task<int> PruneMetricBucketsOlderThanAsync(DateTimeOffset cutoffUtc, CancellationToken ct = default)
    {
        await context.EnsureInitializedAsync(ct).ConfigureAwait(false);
        DateTime cutoff = SqlSugarEcommerceResultRepository.ToStorageUtcTimestamp(cutoffUtc);
        return await ExecuteWriteWithResultAsync(
            () => context.Db.Deleteable<PlatformMetricBucketRow>()
                .Where(b => b.BucketStartUtc < cutoff)
                .ExecuteCommandAsync(ct),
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
                await txDb.Ado.CommitTranAsync().ConfigureAwait(false);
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
        CancellationToken ct) =>
        await db.Insertable(ToIncidentRow(incident)).ExecuteCommandAsync(ct).ConfigureAwait(false);

    private static PlatformAlertIncidentRow ToIncidentRow(AlertIncident incident) =>
        new()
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
            RuntimeId = string.IsNullOrWhiteSpace(incident.RuntimeId) ? "default" : incident.RuntimeId,
            TargetKey = incident.TargetKey ?? string.Empty,
            Status = string.IsNullOrWhiteSpace(incident.Status) ? "Open" : incident.Status,
            OccurrenceCount = Math.Max(1, incident.OccurrenceCount),
            FirstOccurredAtUtc = SqlSugarEcommerceResultRepository.ToStorageUtcTimestamp(incident.FirstOccurredAtUtc ?? incident.CreatedAtUtc),
            LastOccurredAtUtc = SqlSugarEcommerceResultRepository.ToStorageUtcTimestamp(incident.LastOccurredAtUtc ?? incident.CreatedAtUtc),
            AcknowledgedBy = incident.AcknowledgedBy,
            AcknowledgedAtUtc = incident.AcknowledgedAtUtc.HasValue
                ? SqlSugarEcommerceResultRepository.ToStorageUtcTimestamp(incident.AcknowledgedAtUtc.Value)
                : null,
            ResolvedAtUtc = incident.ResolvedAtUtc.HasValue
                ? SqlSugarEcommerceResultRepository.ToStorageUtcTimestamp(incident.ResolvedAtUtc.Value)
                : null,
        };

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

    private string RunRegistryTableName() =>
        context.Provider == PlatformDbProvider.PostgreSql ? "platform.run_registry" : "platform_run_registry";

    private string PlanRegistryTableName() =>
        context.Provider == PlatformDbProvider.PostgreSql ? "platform.plan_registry" : "platform_plan_registry";

    private string AlertRuleTableName() =>
        context.Provider == PlatformDbProvider.PostgreSql ? "platform.alert_rules" : "platform_alert_rule";

    private string MetricBucketTableName() =>
        context.Provider == PlatformDbProvider.PostgreSql ? "platform.metric_buckets" : "platform_metric_bucket";

    private static string NormalizeRuntimeId(string? runtimeId) =>
        string.IsNullOrWhiteSpace(runtimeId) ? PlatformRuntimeContext.DefaultRuntimeId : runtimeId.Trim();

    private static string BuildRuntimeBindingKey(string runtimeId, string entityId) =>
        $"{NormalizeRuntimeId(runtimeId)}::{entityId.Trim()}";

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
            new("@runtimeid", NormalizeRuntimeId(artifact.RuntimeId)),
            new("@spideridsjson", JsonSerializer.Serialize(
                artifact.SpiderIds is { Count: > 0 }
                    ? artifact.SpiderIds
                    : new[] { artifact.SpiderId })),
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
        public async Task<bool> TryInsertInboxAsync(
            string inboxId,
            string eventId,
            string eventType,
            string tenantId,
            CancellationToken ct = default)
        {
            DateTime receivedAtUtc = SqlSugarEcommerceResultRepository.ToStorageUtcTimestamp(DateTimeOffset.UtcNow);
            string sql = provider == PlatformDbProvider.PostgreSql
                ? """
                  INSERT INTO platform.webhook_inbox (inboxid, eventid, eventtype, tenantid, receivedatutc)
                  VALUES (@inboxid, @eventid, @eventtype, @tenantid, @receivedatutc)
                  ON CONFLICT (inboxid) DO NOTHING;
                  """
                : """
                  INSERT OR IGNORE INTO platform_webhook_inbox (inboxid, eventid, eventtype, tenantid, receivedatutc)
                  VALUES (@inboxid, @eventid, @eventtype, @tenantid, @receivedatutc);
                  """;

            int affected = await txDb.Ado.ExecuteCommandAsync(
                sql,
                new SugarParameter[]
                {
                    new("@inboxid", inboxId),
                    new("@eventid", eventId),
                    new("@eventtype", eventType),
                    new("@tenantid", tenantId),
                    new("@receivedatutc", receivedAtUtc),
                }).ConfigureAwait(false);
            return affected > 0;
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

        public async Task<long> RecordAlertWindowEventAndCountDistinctAsync(
            AlertWindowEvent windowEvent,
            DateTimeOffset windowStartUtc,
            bool distinctTargetsOnly,
            CancellationToken ct = default)
        {
            string eventTable = provider == PlatformDbProvider.PostgreSql ? "platform.alert_window_events" : "platform_alert_window_event";
            DateTime occurredStorage = SqlSugarEcommerceResultRepository.ToStorageUtcTimestamp(windowEvent.OccurredAtUtc);
            DateTime startStorage = SqlSugarEcommerceResultRepository.ToStorageUtcTimestamp(windowStartUtc);

            await txDb.Ado.ExecuteCommandAsync(
                $"""
                INSERT INTO {eventTable} (eventkey, runtimeid, tenantid, ruleid, groupkey, distinctentityid, eventid, occurredatutc)
                VALUES (@eventkey, @runtimeid, @tenantid, @ruleid, @groupkey, @distinctentityid, @eventid, @occurredatutc)
                ON CONFLICT (eventkey) DO NOTHING;
                """,
                new SugarParameter[]
                {
                    new("@eventkey", windowEvent.EventKey),
                    new("@runtimeid", windowEvent.RuntimeId),
                    new("@tenantid", windowEvent.TenantId),
                    new("@ruleid", windowEvent.RuleId),
                    new("@groupkey", windowEvent.GroupKey),
                    new("@distinctentityid", windowEvent.DistinctEntityId),
                    new("@eventid", windowEvent.EventId),
                    new("@occurredatutc", occurredStorage),
                }).ConfigureAwait(false);

            string countExpr = distinctTargetsOnly ? "COUNT(DISTINCT distinctentityid)" : "COUNT(*)";
            object? scalar = await txDb.Ado.GetScalarAsync(
                $"""
                SELECT {countExpr}
                FROM {eventTable}
                WHERE runtimeid = @runtimeid
                  AND tenantid = @tenantid
                  AND ruleid = @ruleid
                  AND groupkey = @groupkey
                  AND occurredatutc >= @startutc;
                """,
                new SugarParameter[]
                {
                    new("@runtimeid", windowEvent.RuntimeId),
                    new("@tenantid", windowEvent.TenantId),
                    new("@ruleid", windowEvent.RuleId),
                    new("@groupkey", windowEvent.GroupKey),
                    new("@startutc", startStorage),
                }).ConfigureAwait(false);
            return Convert.ToInt64(scalar, System.Globalization.CultureInfo.InvariantCulture);
        }

        public async Task<AlertIncident?> FindOpenAlertIncidentAsync(
            string runtimeId,
            string tenantId,
            string ruleId,
            string targetKey,
            CancellationToken ct = default)
        {
            PlatformAlertIncidentRow? row = await txDb.Queryable<PlatformAlertIncidentRow>()
                .Where(i =>
                    i.RuntimeId == runtimeId &&
                    i.TenantId == tenantId &&
                    i.RuleId == ruleId &&
                    i.TargetKey == targetKey &&
                    (i.Status == "Open" || i.Status == "Acknowledged"))
                .OrderByDescending(i => i.LastOccurredAtUtc)
                .FirstAsync(ct)
                .ConfigureAwait(false);
            return row is null ? null : ToDomain(row);
        }

        public async Task UpdateAlertIncidentOccurrenceAsync(
            string incidentId,
            DateTimeOffset lastOccurredAtUtc,
            string message,
            string payloadJson,
            CancellationToken ct = default)
        {
            string incidentTable = provider == PlatformDbProvider.PostgreSql ? "platform.alert_incidents" : "platform_alert_incident";
            DateTime lastStorage = SqlSugarEcommerceResultRepository.ToStorageUtcTimestamp(lastOccurredAtUtc);
            await txDb.Ado.ExecuteCommandAsync(
                $"""
                UPDATE {incidentTable}
                SET occurrencecount = occurrencecount + 1,
                    lastoccurredatutc = CASE WHEN @lastutc > lastoccurredatutc THEN @lastutc ELSE lastoccurredatutc END,
                    message = @message,
                    payloadjson = @payloadjson
                WHERE incidentid = @incidentid;
                """,
                new SugarParameter[]
                {
                    new("@lastutc", lastStorage),
                    new("@message", message),
                    new("@payloadjson", payloadJson),
                    new("@incidentid", incidentId),
                }).ConfigureAwait(false);
        }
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

    private static SpiderArtifactRegistration ToDomain(PlatformSpiderArtifactRow row)
    {
        string[]? spiderIds = null;
        if (!string.IsNullOrWhiteSpace(row.SpiderIdsJson))
        {
            try
            {
                spiderIds = JsonSerializer.Deserialize<string[]>(row.SpiderIdsJson);
            }
            catch (JsonException)
            {
            }
        }

        return new SpiderArtifactRegistration(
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
            AsUtcOffset(row.UpdatedAtUtc),
            string.IsNullOrWhiteSpace(row.RuntimeId) ? "default" : row.RuntimeId,
            spiderIds is { Length: > 0 } ? spiderIds : [row.SpiderId]);
    }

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
            AsUtcOffset(row.UpdatedAtUtc),
            string.IsNullOrWhiteSpace(row.RuntimeId) ? "default" : row.RuntimeId,
            row.SourceKind,
            row.PlanId);

    private static ManagedPlanBinding ToDomain(PlatformPlanRegistryRow row) =>
        new(
            row.PlanId,
            row.TenantId,
            row.SpiderId,
            row.DataSourceId,
            row.TargetOperation,
            row.CreatedBy,
            AsUtcOffset(row.CreatedAtUtc),
            AsUtcOffset(row.UpdatedAtUtc),
            string.IsNullOrWhiteSpace(row.RuntimeId) ? "default" : row.RuntimeId);

    private static AlertRule ToDomain(PlatformAlertRuleRow row) =>
        new(
            row.RuleId,
            row.TenantId,
            row.Name,
            Enum.Parse<AlertMetricKind>(row.MetricKind, ignoreCase: true),
            row.ThresholdValue,
            row.SpiderId,
            row.IsEnabled,
            AsUtcOffset(row.CreatedAtUtc),
            row.RuntimeId,
            row.WindowSeconds <= 0 ? 300 : row.WindowSeconds,
            row.DistinctTargetsOnly);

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
            AsUtcOffset(row.CreatedAtUtc),
            string.IsNullOrWhiteSpace(row.RuntimeId) ? "default" : row.RuntimeId,
            row.TargetKey ?? string.Empty,
            string.IsNullOrWhiteSpace(row.Status) ? "Open" : row.Status,
            Math.Max(1, row.OccurrenceCount),
            AsUtcOffset(row.FirstOccurredAtUtc),
            AsUtcOffset(row.LastOccurredAtUtc),
            row.AcknowledgedBy,
            row.AcknowledgedAtUtc.HasValue ? AsUtcOffset(row.AcknowledgedAtUtc.Value) : null,
            row.ResolvedAtUtc.HasValue ? AsUtcOffset(row.ResolvedAtUtc.Value) : null);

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
            AsUtcOffset(row.OccurredAtUtc),
            string.IsNullOrWhiteSpace(row.RuntimeId) ? "default" : row.RuntimeId);

    private static RuntimeConnection ToDomain(PlatformRuntimeConnectionRow row) =>
        new(
            row.RuntimeId,
            row.Name,
            row.BaseUrl,
            row.AuthKind,
            row.EncryptedCredential,
            row.CredentialRef,
            row.IsEnabled,
            row.IsDefault,
            row.LastTestedAtUtc.HasValue ? AsUtcOffset(row.LastTestedAtUtc.Value) : null,
            row.LastHealthState,
            row.CachedCapabilitiesJson,
            AsUtcOffset(row.UpdatedAtUtc));

    private static MetricBucket ToDomain(PlatformMetricBucketRow row) =>
        new(
            row.BucketId,
            row.RuntimeId,
            row.TenantId,
            row.MetricName,
            row.DimensionKey,
            AsUtcOffset(row.BucketStartUtc),
            row.SampleCount,
            row.LastValue,
            row.MinValue,
            row.MaxValue,
            row.DeltaValue);
}
