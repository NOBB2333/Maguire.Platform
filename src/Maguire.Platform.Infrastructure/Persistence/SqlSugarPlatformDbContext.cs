using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Maguire.Platform.Domain.Security;
using SqlSugar;

namespace Maguire.Platform.Infrastructure.Persistence;

public enum PlatformDbProvider
{
    PostgreSql = 0,
    Sqlite = 1,
}

public sealed class PlatformDatabaseOptions
{
    public PlatformDbProvider Provider { get; init; } = PlatformDbProvider.PostgreSql;
    public required string ConnectionString { get; init; }
    public bool EcommerceEnabled { get; init; }
}

public sealed class SqlSugarPlatformDbContext : IDisposable
{
    private static readonly Type[] CorePlatformEntityTypes =
    [
        typeof(PlatformUserRow),
        typeof(PlatformRoleRow),
        typeof(PlatformDataSourceRow),
        typeof(PlatformSpiderArtifactRow),
        typeof(PlatformRunRegistryRow),
        typeof(PlatformPlanRegistryRow),
        typeof(PlatformAlertRuleRow),
        typeof(PlatformAlertIncidentRow),
        typeof(PlatformAuditLogRow),
        typeof(PlatformWebhookInboxRow),
        typeof(PlatformRuntimeConnectionRow),
        typeof(PlatformMetricBucketRow),
        typeof(PlatformAlertWindowEventRow),
        typeof(PlatformApiClientRow),
        typeof(PlatformApiAppRow),
        typeof(PlatformApiKeyRow),
        typeof(PlatformApiGrantRow),
        typeof(PlatformApiQuotaUsageRow),
        typeof(PlatformApiIdempotencyRow),
        typeof(PlatformApiCallLogRow),
        typeof(PlatformMonitoringSettingsRow),
    ];

    private static readonly Type[] EcommerceEntityTypes =
    [
        typeof(EcommerceProductSnapshotRow),
        typeof(EcommercePriceHistoryRow),
    ];

    // Columns added incrementally after V7 baseline — ignored during legacy public.* table compatibility checks
    // and ensured via idempotent ALTER TABLE ... ADD COLUMN IF NOT EXISTS (PG) / PRAGMA table_info (SQLite).
    private static readonly IReadOnlyDictionary<string, HashSet<string>> AdditiveLegacyColumns =
        new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["platform_spider_artifact"] = new(StringComparer.OrdinalIgnoreCase) { "runtimeid", "spideridsjson" },
            ["platform_run_registry"] = new(StringComparer.OrdinalIgnoreCase) { "bindingkey", "runtimeid", "sourcekind", "planid" },
            ["platform_plan_registry"] = new(StringComparer.OrdinalIgnoreCase) { "bindingkey", "runtimeid" },
            ["platform_alert_rule"] = new(StringComparer.OrdinalIgnoreCase) { "runtimeid", "windowseconds", "distincttargetsonly" },
            ["platform_alert_incident"] = new(StringComparer.OrdinalIgnoreCase) { "runtimeid", "targetkey", "status", "occurrencecount", "firstoccurredatutc", "lastoccurredatutc", "acknowledgedby", "acknowledgedatutc", "resolvedatutc" },
            ["platform_audit_log"] = new(StringComparer.OrdinalIgnoreCase) { "runtimeid" },
        };

    // Legacy single-runtime primary keys before surrogate BindingKey (RuntimeId::EntityId) upgrade.
    private static readonly IReadOnlyDictionary<string, string[]> LegacyPrimaryKeyFallback =
        new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["platform_run_registry"] = ["runid"],
            ["platform_plan_registry"] = ["planid"],
        };

    private static readonly IReadOnlyDictionary<string, string> PgSchemaTableMap = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["platform_user"] = "platform.users",
        ["platform_role"] = "platform.roles",
        ["platform_datasource"] = "platform.datasources",
        ["platform_spider_artifact"] = "platform.spider_artifacts",
        ["platform_run_registry"] = "platform.run_registry",
        ["platform_plan_registry"] = "platform.plan_registry",
        ["platform_alert_rule"] = "platform.alert_rules",
        ["platform_alert_incident"] = "platform.alert_incidents",
        ["platform_audit_log"] = "platform.audit_logs",
        ["platform_webhook_inbox"] = "platform.webhook_inbox",
        ["platform_runtime_connection"] = "platform.runtime_connections",
        ["platform_metric_bucket"] = "platform.metric_buckets",
        ["platform_alert_window_event"] = "platform.alert_window_events",
        ["platform_api_client"] = "platform.api_clients",
        ["platform_api_app"] = "platform.api_apps",
        ["platform_api_key"] = "platform.api_keys",
        ["platform_api_grant"] = "platform.api_grants",
        ["platform_api_quota_usage"] = "platform.api_quota_usage",
        ["platform_api_idempotency"] = "platform.api_idempotency",
        ["platform_api_call_log"] = "platform.api_call_logs",
        ["platform_monitoring_settings"] = "platform.monitoring_settings",
        ["ecommerce_product_snapshot"] = "ecommerce.product_snapshot",
        ["ecommerce_price_history"] = "ecommerce.price_history",
    };

    private static readonly (string PgTable, string SqliteTable, string Column, string PgDef, string SqliteDef)[] AdditiveColumnDefinitions =
    [
        ("platform.spider_artifacts", "platform_spider_artifact", "runtimeid", "VARCHAR(64) NOT NULL DEFAULT 'default'", "TEXT NOT NULL DEFAULT 'default'"),
        ("platform.spider_artifacts", "platform_spider_artifact", "spideridsjson", "TEXT NOT NULL DEFAULT '[]'", "TEXT NOT NULL DEFAULT '[]'"),
        ("platform.run_registry", "platform_run_registry", "runtimeid", "VARCHAR(64) NOT NULL DEFAULT 'default'", "TEXT NOT NULL DEFAULT 'default'"),
        ("platform.run_registry", "platform_run_registry", "sourcekind", "VARCHAR(64) NULL", "TEXT NULL"),
        ("platform.run_registry", "platform_run_registry", "planid", "VARCHAR(128) NULL", "TEXT NULL"),
        ("platform.plan_registry", "platform_plan_registry", "runtimeid", "VARCHAR(64) NOT NULL DEFAULT 'default'", "TEXT NOT NULL DEFAULT 'default'"),
        ("platform.alert_rules", "platform_alert_rule", "runtimeid", "VARCHAR(64) NULL", "TEXT NULL"),
        ("platform.alert_rules", "platform_alert_rule", "windowseconds", "INTEGER NOT NULL DEFAULT 300", "INTEGER NOT NULL DEFAULT 300"),
        ("platform.alert_rules", "platform_alert_rule", "distincttargetsonly", "BOOLEAN NOT NULL DEFAULT TRUE", "INTEGER NOT NULL DEFAULT 1"),
        ("platform.alert_incidents", "platform_alert_incident", "runtimeid", "VARCHAR(64) NOT NULL DEFAULT 'default'", "TEXT NOT NULL DEFAULT 'default'"),
        ("platform.alert_incidents", "platform_alert_incident", "targetkey", "VARCHAR(256) NOT NULL DEFAULT ''", "TEXT NOT NULL DEFAULT ''"),
        ("platform.alert_incidents", "platform_alert_incident", "status", "VARCHAR(32) NOT NULL DEFAULT 'Open'", "TEXT NOT NULL DEFAULT 'Open'"),
        ("platform.alert_incidents", "platform_alert_incident", "occurrencecount", "INTEGER NOT NULL DEFAULT 1", "INTEGER NOT NULL DEFAULT 1"),
        ("platform.alert_incidents", "platform_alert_incident", "firstoccurredatutc", "TIMESTAMP(6) WITHOUT TIME ZONE NOT NULL DEFAULT (NOW() AT TIME ZONE 'UTC')", "TEXT NOT NULL DEFAULT '1970-01-01 00:00:00'"),
        ("platform.alert_incidents", "platform_alert_incident", "lastoccurredatutc", "TIMESTAMP(6) WITHOUT TIME ZONE NOT NULL DEFAULT (NOW() AT TIME ZONE 'UTC')", "TEXT NOT NULL DEFAULT '1970-01-01 00:00:00'"),
        ("platform.alert_incidents", "platform_alert_incident", "acknowledgedby", "VARCHAR(128) NULL", "TEXT NULL"),
        ("platform.alert_incidents", "platform_alert_incident", "acknowledgedatutc", "TIMESTAMP(6) WITHOUT TIME ZONE NULL", "TEXT NULL"),
        ("platform.alert_incidents", "platform_alert_incident", "resolvedatutc", "TIMESTAMP(6) WITHOUT TIME ZONE NULL", "TEXT NULL"),
        ("platform.audit_logs", "platform_audit_log", "runtimeid", "VARCHAR(64) NOT NULL DEFAULT 'default'", "TEXT NOT NULL DEFAULT 'default'"),
    ];

    private Type[] ActiveEntityTypes =>
        _options.EcommerceEnabled
            ? [.. CorePlatformEntityTypes, .. EcommerceEntityTypes]
            : CorePlatformEntityTypes;

    private readonly PlatformDatabaseOptions _options;
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private bool _initialized;

    public SqlSugarPlatformDbContext(PlatformDatabaseOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.ConnectionString);

        _options = options;
        Db = new SqlSugarScope(CreateConnectionConfig(isAutoCloseConnection: true));
        SqliteWriteGate = options.Provider == PlatformDbProvider.Sqlite ? new SemaphoreSlim(1, 1) : null;
    }

    public PlatformDbProvider Provider => _options.Provider;
    public SqlSugarScope Db { get; }
    internal SemaphoreSlim? SqliteWriteGate { get; }

    public SqlSugarClient CreateTransactionalClient() =>
        new(CreateConnectionConfig(isAutoCloseConnection: false));

    private ConnectionConfig CreateConnectionConfig(bool isAutoCloseConnection)
    {
        DbType dbType = _options.Provider == PlatformDbProvider.PostgreSql
            ? DbType.PostgreSQL
            : DbType.Sqlite;

        ConnectionConfig config = new()
        {
            ConfigId = $"maguire-platform-{_options.Provider}",
            DbType = dbType,
            ConnectionString = _options.ConnectionString,
            IsAutoCloseConnection = isAutoCloseConnection,
            InitKeyType = InitKeyType.Attribute,
            MoreSettings = new ConnMoreSettings
            {
                PgSqlIsAutoToLower = true,
            },
        };

        if (_options.Provider == PlatformDbProvider.PostgreSql)
        {
            config.ConfigureExternalServices = new ConfigureExternalServices
            {
                EntityNameService = (_, entity) =>
                {
                    if (entity.DbTableName is not null &&
                        PgSchemaTableMap.TryGetValue(entity.DbTableName, out string? mapped))
                    {
                        entity.DbTableName = mapped;
                    }
                },
            };

            // Normalize every PostgreSQL DateTime/DateTimeOffset parameter to microsecond UTC (DateTimeKind.Unspecified)
            // with DbType.DateTime2 -> NpgsqlDbType.Timestamp (OID 1114, timestamp without time zone) so both
            // EnableLegacyTimestampBehavior=false and true write exact UTC wall-clock without PG TimeZone shift.
            config.AopEvents = new AopEvents
            {
                OnExecutingChangeSql = static (sql, pars) =>
                {
                    if (pars is not null)
                    {
                        foreach (SugarParameter p in pars)
                        {
                            if (p.Value is DateTime dt)
                            {
                                p.Value = SqlSugarEcommerceResultRepository.ToStorageUtcTimestamp(dt);
                                p.DbType = System.Data.DbType.DateTime2;
                            }
                            else if (p.Value is DateTimeOffset dto)
                            {
                                p.Value = SqlSugarEcommerceResultRepository.ToStorageUtcTimestamp(dto);
                                p.DbType = System.Data.DbType.DateTime2;
                            }
                        }
                    }

                    return new KeyValuePair<string, SugarParameter[]>(sql, pars!);
                },
            };
        }

        return config;
    }

    public async Task EnsureInitializedAsync(CancellationToken ct = default)
    {
        if (_initialized)
        {
            return;
        }

        await _initLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_initialized)
            {
                return;
            }

            if (_options.Provider == PlatformDbProvider.PostgreSql)
            {
                using (SqlSugarClient migrationTx = CreateTransactionalClient())
                {
                    await migrationTx.Ado.BeginTranAsync().ConfigureAwait(false);
                    try
                    {
                        // Step 1: Cluster-wide migrator serialization lock
                        await migrationTx.Ado.ExecuteCommandAsync(
                            "SELECT pg_advisory_xact_lock(hashtext('maguire.platform.schema_migration.v2'));",
                            Array.Empty<SugarParameter>()).ConfigureAwait(false);

                        string createSchemasSql = _options.EcommerceEnabled
                            ? "CREATE SCHEMA IF NOT EXISTS platform; CREATE SCHEMA IF NOT EXISTS ecommerce;"
                            : "CREATE SCHEMA IF NOT EXISTS platform;";
                        await migrationTx.Ado.ExecuteCommandAsync(
                            createSchemasSql,
                            Array.Empty<SugarParameter>()).ConfigureAwait(false);

                        // Step 2: Discover legacy public tables and all existing mapped target tables, and acquire
                        // deterministic ACCESS EXCLUSIVE locks BEFORE any COUNT(*), column query, EXCEPT, or DDL.
                        List<string> candidatePublicTables = await migrationTx.Ado.SqlQueryAsync<string>(
                            "SELECT table_name FROM information_schema.tables WHERE table_type = 'BASE TABLE' AND table_schema = 'public' ORDER BY table_name;",
                            Array.Empty<SugarParameter>()).ConfigureAwait(false);
                        HashSet<string> publicTableSet = new(candidatePublicTables, StringComparer.OrdinalIgnoreCase);

                        List<(string LegacyTable, string TargetSchema, string TargetTable, string TargetQualified)> mappedPairs = [];
                        foreach ((string legacyTable, string targetQualified) in PgSchemaTableMap)
                        {
                            if (!_options.EcommerceEnabled && targetQualified.StartsWith("ecommerce.", StringComparison.Ordinal))
                            {
                                continue;
                            }

                            int dotIdx = targetQualified.IndexOf('.');
                            string targetSchema = targetQualified[..dotIdx];
                            string targetTable = targetQualified[(dotIdx + 1)..];
                            mappedPairs.Add((legacyTable, targetSchema, targetTable, targetQualified));
                        }

                        List<(string Schema, string Table)> relationsToLock = [];
                        foreach ((string legacyTable, string targetSchema, string targetTable, _) in mappedPairs)
                        {
                            if (publicTableSet.Contains(legacyTable) &&
                                await RelationExistsAsync(migrationTx, "public", legacyTable).ConfigureAwait(false))
                            {
                                relationsToLock.Add(("public", legacyTable));
                            }

                            if (await RelationExistsAsync(migrationTx, targetSchema, targetTable).ConfigureAwait(false))
                            {
                                relationsToLock.Add((targetSchema, targetTable));
                            }
                        }

                        if (relationsToLock.Count > 0)
                        {
                            relationsToLock.Sort(static (a, b) =>
                            {
                                int schemaCmp = string.CompareOrdinal(a.Schema, b.Schema);
                                return schemaCmp != 0 ? schemaCmp : string.CompareOrdinal(a.Table, b.Table);
                            });

                            foreach ((string schema, string table) in relationsToLock)
                            {
                                await migrationTx.Ado.ExecuteCommandAsync(
                                    $"LOCK TABLE {QuoteIdent(schema)}.{QuoteIdent(table)} IN ACCESS EXCLUSIVE MODE;",
                                    Array.Empty<SugarParameter>()).ConfigureAwait(false);
                            }
                        }

                        // Step 3: Under AccessExclusiveLock, verify target-only tables (fail-closed on precision < 6,
                        // normalize any pre-existing TIMESTAMPTZ -> timestamp(6) without time zone) and reconcile/merge legacy pairs.
                        foreach ((string legacyTable, string targetSchema, string targetTable, string targetQualified) in mappedPairs)
                        {
                            bool legacyExists = await RelationExistsAsync(migrationTx, "public", legacyTable).ConfigureAwait(false);
                            bool targetExists = await RelationExistsAsync(migrationTx, targetSchema, targetTable).ConfigureAwait(false);

                            if (!legacyExists)
                            {
                                if (targetExists)
                                {
                                    List<string> targetTimestamptzCols = await VerifyTargetOnlyTableCompatibilityAsync(
                                        migrationTx,
                                        legacyTable,
                                        targetSchema,
                                        targetTable,
                                        targetQualified).ConfigureAwait(false);
                                    await NormalizeTargetTimestamptzColumnsAsync(
                                        migrationTx,
                                        targetSchema,
                                        targetTable,
                                        targetTimestamptzCols).ConfigureAwait(false);
                                }

                                continue;
                            }

                            if (!targetExists)
                            {
                                (List<MatchedColumnProjection> matchedCols, _) = await VerifyLegacyTableAndTargetCompatibilityAsync(
                                    migrationTx,
                                    legacyTable,
                                    targetSchema,
                                    targetTable,
                                    targetQualified,
                                    targetExists: false,
                                    oldCount: 0,
                                    newCount: 0).ConfigureAwait(false);
                                await MovePublicTableToTargetAsync(migrationTx, legacyTable, targetSchema, targetTable).ConfigureAwait(false);
                                await NormalizeTargetTimestamptzColumnsAsync(
                                    migrationTx,
                                    targetSchema,
                                    targetTable,
                                    matchedCols.Where(static c => c.LegacyIsTimestamptz).Select(static c => c.ColumnName).ToList()).ConfigureAwait(false);
                                continue;
                            }

                            long oldCount = await ExecuteCountAsync(
                                migrationTx,
                                $"SELECT COUNT(*) FROM public.{QuoteIdent(legacyTable)};").ConfigureAwait(false);
                            long newCount = await ExecuteCountAsync(
                                migrationTx,
                                $"SELECT COUNT(*) FROM {QuoteIdent(targetSchema)}.{QuoteIdent(targetTable)};").ConfigureAwait(false);

                            if (oldCount == 0)
                            {
                                List<string> targetTimestamptzCols = await VerifyTargetOnlyTableCompatibilityAsync(
                                    migrationTx,
                                    legacyTable,
                                    targetSchema,
                                    targetTable,
                                    targetQualified).ConfigureAwait(false);
                                await migrationTx.Ado.ExecuteCommandAsync(
                                    $"DROP TABLE public.{QuoteIdent(legacyTable)};",
                                    Array.Empty<SugarParameter>()).ConfigureAwait(false);
                                await NormalizeTargetTimestamptzColumnsAsync(
                                    migrationTx,
                                    targetSchema,
                                    targetTable,
                                    targetTimestamptzCols).ConfigureAwait(false);
                            }
                            else if (newCount == 0)
                            {
                                (List<MatchedColumnProjection> matchedCols, _) = await VerifyLegacyTableAndTargetCompatibilityAsync(
                                    migrationTx,
                                    legacyTable,
                                    targetSchema,
                                    targetTable,
                                    targetQualified,
                                    targetExists: true,
                                    oldCount,
                                    newCount).ConfigureAwait(false);

                                string targetColsSql = BuildTargetColumnListSql(matchedCols);
                                string legacySelectSql = BuildLegacySelectProjectionSql(matchedCols);
                                string legacyRel = $"public.{QuoteIdent(legacyTable)}";
                                string targetRel = $"{QuoteIdent(targetSchema)}.{QuoteIdent(targetTable)}";

                                await migrationTx.Ado.ExecuteCommandAsync(
                                    $"INSERT INTO {targetRel} ({targetColsSql}) SELECT {legacySelectSql} FROM {legacyRel};",
                                    Array.Empty<SugarParameter>()).ConfigureAwait(false);

                                long copiedCount = await ExecuteCountAsync(
                                    migrationTx,
                                    $"SELECT COUNT(*) FROM {targetRel};").ConfigureAwait(false);
                                if (copiedCount != oldCount)
                                {
                                    throw new InvalidOperationException(
                                        $"Cannot drop legacy table 'public.{legacyTable}' after copying into '{targetQualified}': copiedCount={copiedCount}, oldCount={oldCount}.");
                                }

                                await migrationTx.Ado.ExecuteCommandAsync(
                                    $"DROP TABLE {legacyRel};",
                                    Array.Empty<SugarParameter>()).ConfigureAwait(false);
                                await NormalizeTargetTimestamptzColumnsAsync(
                                    migrationTx,
                                    targetSchema,
                                    targetTable,
                                    matchedCols.Where(static c => c.TargetIsTimestamptz).Select(static c => c.ColumnName).ToList()).ConfigureAwait(false);
                            }
                            else
                            {
                                await VerifyAndMergeOrRejectCoexistingTablesAsync(
                                    migrationTx,
                                    legacyTable,
                                    targetSchema,
                                    targetTable,
                                    targetQualified,
                                    oldCount,
                                    newCount).ConfigureAwait(false);
                            }
                        }

                        await migrationTx.Ado.CommitTranAsync().ConfigureAwait(false);
                    }
                    catch
                    {
                        try
                        {
                            await migrationTx.Ado.RollbackTranAsync().ConfigureAwait(false);
                        }
                        catch
                        {
                        }

                        throw;
                    }
                }

                using (SqlSugarClient bootstrapTx = CreateTransactionalClient())
                {
                    await bootstrapTx.Ado.BeginTranAsync().ConfigureAwait(false);
                    try
                    {
                        await bootstrapTx.Ado.ExecuteCommandAsync(
                            "SELECT pg_advisory_xact_lock(hashtext('maguire.platform.schema_bootstrap.v2'));",
                            Array.Empty<SugarParameter>()).ConfigureAwait(false);

                        string schemaFilter = _options.EcommerceEnabled
                            ? "('platform', 'ecommerce')"
                            : "('platform')";
                        List<string> currentTables = await bootstrapTx.Ado.SqlQueryAsync<string>(
                            $"SELECT table_schema || '.' || table_name FROM information_schema.tables WHERE table_type = 'BASE TABLE' AND table_schema IN {schemaFilter};",
                            Array.Empty<SugarParameter>()).ConfigureAwait(false);
                        HashSet<string> existingSet = new(currentTables, StringComparer.OrdinalIgnoreCase);

                        List<Type> missingTypes = [];
                        foreach (Type entityType in ActiveEntityTypes)
                        {
                            string? mappedName = ResolvePgTableName(entityType);
                            if (mappedName is null || !existingSet.Contains(mappedName))
                            {
                                missingTypes.Add(entityType);
                            }
                        }

                        if (missingTypes.Count > 0)
                        {
                            bootstrapTx.CodeFirst.InitTables([.. missingTypes]);
                        }

                        await EnsurePgAdditiveColumnsAndIndexesAsync(bootstrapTx).ConfigureAwait(false);

                        await bootstrapTx.Ado.ExecuteCommandAsync(
                            "CREATE UNIQUE INDEX IF NOT EXISTS ux_platform_users_username_lower ON platform.users (LOWER(username));",
                            Array.Empty<SugarParameter>()).ConfigureAwait(false);

                        await SeedRolesAsync(bootstrapTx, ct).ConfigureAwait(false);
                        await bootstrapTx.Ado.CommitTranAsync().ConfigureAwait(false);
                    }
                    catch
                    {
                        try
                        {
                            await bootstrapTx.Ado.RollbackTranAsync().ConfigureAwait(false);
                        }
                        catch
                        {
                        }

                        throw;
                    }
                }
            }
            else
            {
                if (SqliteWriteGate is not null)
                {
                    await SqliteWriteGate.WaitAsync(ct).ConfigureAwait(false);
                }

                try
                {
                    await Db.Ado.ExecuteCommandAsync(
                        "PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000;",
                        Array.Empty<SugarParameter>()).ConfigureAwait(false);
                    // Upgrade legacy SQLite run/plan registry tables BEFORE InitTables so SqlSugar never attempts an unsupported ALTER TABLE ADD PRIMARY KEY!
                    await UpgradeSqliteRunRegistryToBindingKeyIfLegacyAsync(Db).ConfigureAwait(false);
                    await UpgradeSqlitePlanRegistryToBindingKeyIfLegacyAsync(Db).ConfigureAwait(false);
                    Db.CodeFirst.InitTables(ActiveEntityTypes);
                    await EnsureSqliteAdditiveColumnsAndIndexesAsync(Db).ConfigureAwait(false);
                    await Db.Ado.ExecuteCommandAsync(
                        "CREATE UNIQUE INDEX IF NOT EXISTS ux_platform_user_username_lower ON platform_user (LOWER(username));",
                        Array.Empty<SugarParameter>()).ConfigureAwait(false);
                    await SeedRolesAsync(Db, ct).ConfigureAwait(false);
                }
                finally
                {
                    SqliteWriteGate?.Release();
                }
            }

            _initialized = true;
        }
        finally
        {
            _initLock.Release();
        }
    }

    private static async Task SeedRolesAsync(ISqlSugarClient client, CancellationToken ct)
    {
        DateTime now = SqlSugarEcommerceResultRepository.ToStorageUtcTimestamp(DateTimeOffset.UtcNow);
        PlatformRoleRow[] roles =
        [
            new()
            {
                RoleName = nameof(PlatformRole.PlatformAdmin),
                Description = "Full cross-tenant platform governance and user administration.",
                PermissionsJson = JsonSerializer.Serialize(PlatformRolePermissions.GetPermissions(PlatformRole.PlatformAdmin)),
                UpdatedAtUtc = now,
            },
            new()
            {
                RoleName = nameof(PlatformRole.TenantOperator),
                Description = "Tenant-scoped data source, spider deployment, run control, replay, and alert operator.",
                PermissionsJson = JsonSerializer.Serialize(PlatformRolePermissions.GetPermissions(PlatformRole.TenantOperator)),
                UpdatedAtUtc = now,
            },
            new()
            {
                RoleName = nameof(PlatformRole.BusinessAnalyst),
                Description = "Read-only tenant-scoped business product query and CSV/NDJSON export analyst.",
                PermissionsJson = JsonSerializer.Serialize(PlatformRolePermissions.GetPermissions(PlatformRole.BusinessAnalyst)),
                UpdatedAtUtc = now,
            },
        ];

        foreach (PlatformRoleRow role in roles)
        {
            await client.Storageable(role).ExecuteCommandAsync(ct).ConfigureAwait(false);
        }
    }

    private static async Task<bool> RelationExistsAsync(SqlSugarClient tx, string schema, string table)
    {
        object? reg = await tx.Ado.GetScalarAsync(
            "SELECT to_regclass(@qual)::text;",
            new SugarParameter[] { new("@qual", $"{QuoteIdent(schema)}.{QuoteIdent(table)}") }).ConfigureAwait(false);
        return reg is not null && reg is not DBNull && !string.IsNullOrWhiteSpace(Convert.ToString(reg, CultureInfo.InvariantCulture));
    }

    private static async Task MovePublicTableToTargetAsync(
        SqlSugarClient migrationTx,
        string legacyTable,
        string targetSchema,
        string targetTable)
    {
        await migrationTx.Ado.ExecuteCommandAsync(
            $"ALTER TABLE public.{QuoteIdent(legacyTable)} SET SCHEMA {QuoteIdent(targetSchema)};",
            Array.Empty<SugarParameter>()).ConfigureAwait(false);

        if (!string.Equals(legacyTable, targetTable, StringComparison.Ordinal))
        {
            await migrationTx.Ado.ExecuteCommandAsync(
                $"ALTER TABLE {QuoteIdent(targetSchema)}.{QuoteIdent(legacyTable)} RENAME TO {QuoteIdent(targetTable)};",
                Array.Empty<SugarParameter>()).ConfigureAwait(false);
        }
    }

    private sealed record EntityColumnExpectation(
        string ColumnName,
        bool IsPrimaryKey,
        bool IsNullable,
        string[] ExpectedPgDataTypes,
        int? VarcharLength,
        int? NumericPrecision,
        int? NumericScale,
        int? MinDateTimePrecision);

    private sealed record PgColumnInfo(
        string ColumnName,
        string DataType,
        string IsNullable,
        int? CharacterMaximumLength,
        int? NumericPrecision,
        int? NumericScale,
        int? DateTimePrecision);

    private sealed record MatchedColumnProjection(
        string ColumnName,
        bool LegacyIsTimestamptz,
        bool TargetIsTimestamptz);

    private static async Task EnsurePgAdditiveColumnsAndIndexesAsync(SqlSugarClient tx)
    {
        foreach ((string pgTable, _, string column, string pgDef, _) in AdditiveColumnDefinitions)
        {
            await tx.Ado.ExecuteCommandAsync(
                $"ALTER TABLE {pgTable} ADD COLUMN IF NOT EXISTS {column} {pgDef};",
                Array.Empty<SugarParameter>()).ConfigureAwait(false);
        }

        await UpgradePgTableToRuntimeBindingKeyAsync(tx, "platform", "run_registry", "runid").ConfigureAwait(false);
        await UpgradePgTableToRuntimeBindingKeyAsync(tx, "platform", "plan_registry", "planid").ConfigureAwait(false);

        await tx.Ado.ExecuteCommandAsync(
            """
            CREATE UNIQUE INDEX IF NOT EXISTS ux_platform_run_registry_runtime_run
                ON platform.run_registry (runtimeid, runid);
            CREATE UNIQUE INDEX IF NOT EXISTS ux_platform_plan_registry_runtime_plan
                ON platform.plan_registry (runtimeid, planid);
            CREATE UNIQUE INDEX IF NOT EXISTS ux_platform_metric_buckets_key
                ON platform.metric_buckets (runtimeid, tenantid, metricname, dimensionkey, bucketstartutc);
            CREATE INDEX IF NOT EXISTS ix_platform_alert_window_events_lookup
                ON platform.alert_window_events (runtimeid, tenantid, ruleid, groupkey, occurredatutc);
            CREATE UNIQUE INDEX IF NOT EXISTS ux_platform_api_keys_secret_sha256
                ON platform.api_keys (secretsha256);
            CREATE UNIQUE INDEX IF NOT EXISTS ux_platform_api_keys_prefix
                ON platform.api_keys (keyprefix);
            CREATE INDEX IF NOT EXISTS ix_platform_api_keys_app
                ON platform.api_keys (appid);
            CREATE INDEX IF NOT EXISTS ix_platform_api_apps_client
                ON platform.api_apps (clientid);
            CREATE INDEX IF NOT EXISTS ix_platform_api_grants_app
                ON platform.api_grants (appid);
            CREATE INDEX IF NOT EXISTS ix_platform_api_call_logs_lookup
                ON platform.api_call_logs (occurredatutc, appid, endpointid);
            CREATE INDEX IF NOT EXISTS ix_platform_api_call_logs_keyset
                ON platform.api_call_logs (occurredatutc DESC, calllogid DESC);
            CREATE INDEX IF NOT EXISTS ix_platform_api_call_logs_req
                ON platform.api_call_logs (requestid);
            CREATE INDEX IF NOT EXISTS ix_platform_api_call_logs_runtime_tenant
                ON platform.api_call_logs (runtimeid, tenantid, occurredatutc);
            """,
            Array.Empty<SugarParameter>()).ConfigureAwait(false);
    }

    private static async Task UpgradePgTableToRuntimeBindingKeyAsync(
        SqlSugarClient tx,
        string schema,
        string table,
        string entityIdColumn)
    {
        string qualified = $"{QuoteIdent(schema)}.{QuoteIdent(table)}";
        List<PgColumnInfo> cols = await QueryPgColumnsAsync(tx, schema, table).ConfigureAwait(false);
        bool hasBindingKey = cols.Any(static c => string.Equals(c.ColumnName, "bindingkey", StringComparison.OrdinalIgnoreCase));
        if (!hasBindingKey)
        {
            await tx.Ado.ExecuteCommandAsync(
                $"ALTER TABLE {qualified} ADD COLUMN IF NOT EXISTS bindingkey VARCHAR(200);",
                Array.Empty<SugarParameter>()).ConfigureAwait(false);
            await tx.Ado.ExecuteCommandAsync(
                $"UPDATE {qualified} SET bindingkey = COALESCE(NULLIF(TRIM(runtimeid), ''), 'default') || '::' || {QuoteIdent(entityIdColumn)} WHERE bindingkey IS NULL OR bindingkey = '';",
                Array.Empty<SugarParameter>()).ConfigureAwait(false);
            await tx.Ado.ExecuteCommandAsync(
                $"ALTER TABLE {qualified} ALTER COLUMN bindingkey SET NOT NULL;",
                Array.Empty<SugarParameter>()).ConfigureAwait(false);
        }

        List<string> currentPk = await QueryPrimaryKeyColumnsAsync(tx, schema, table).ConfigureAwait(false);
        if (!currentPk.SequenceEqual(["bindingkey"], StringComparer.OrdinalIgnoreCase))
        {
            List<string> pkNames = await tx.Ado.SqlQueryAsync<string>(
                """
                SELECT conname
                FROM pg_constraint
                WHERE conrelid = to_regclass(@qual)
                  AND contype = 'p';
                """,
                new SugarParameter[] { new("@qual", qualified) }).ConfigureAwait(false);

            foreach (string pkName in pkNames)
            {
                await tx.Ado.ExecuteCommandAsync(
                    $"ALTER TABLE {qualified} DROP CONSTRAINT {QuoteIdent(pkName)};",
                    Array.Empty<SugarParameter>()).ConfigureAwait(false);
            }

            await tx.Ado.ExecuteCommandAsync(
                $"ALTER TABLE {qualified} ADD PRIMARY KEY (bindingkey);",
                Array.Empty<SugarParameter>()).ConfigureAwait(false);
        }
    }

    private async Task EnsureSqliteAdditiveColumnsAndIndexesAsync(ISqlSugarClient db)
    {
        Dictionary<string, HashSet<string>> tableColumns = new(StringComparer.OrdinalIgnoreCase);
        foreach ((_, string sqliteTable, string column, _, string sqliteDef) in AdditiveColumnDefinitions)
        {
            if (!tableColumns.TryGetValue(sqliteTable, out HashSet<string>? existingCols))
            {
                List<string> cols = await db.Ado.SqlQueryAsync<string>(
                    $"SELECT name FROM pragma_table_info('{sqliteTable}');",
                    Array.Empty<SugarParameter>()).ConfigureAwait(false);
                existingCols = new HashSet<string>(cols, StringComparer.OrdinalIgnoreCase);
                tableColumns[sqliteTable] = existingCols;
            }

            if (!existingCols.Contains(column))
            {
                await db.Ado.ExecuteCommandAsync(
                    $"ALTER TABLE {sqliteTable} ADD COLUMN {column} {sqliteDef};",
                    Array.Empty<SugarParameter>()).ConfigureAwait(false);
                existingCols.Add(column);
            }
        }

        await db.Ado.ExecuteCommandAsync(
            """
            CREATE UNIQUE INDEX IF NOT EXISTS ux_platform_run_registry_runtime_run
                ON platform_run_registry (runtimeid, runid);
            CREATE UNIQUE INDEX IF NOT EXISTS ux_platform_plan_registry_runtime_plan
                ON platform_plan_registry (runtimeid, planid);
            CREATE UNIQUE INDEX IF NOT EXISTS ux_platform_metric_bucket_key
                ON platform_metric_bucket (runtimeid, tenantid, metricname, dimensionkey, bucketstartutc);
            CREATE INDEX IF NOT EXISTS ix_platform_alert_window_event_lookup
                ON platform_alert_window_event (runtimeid, tenantid, ruleid, groupkey, occurredatutc);
            CREATE UNIQUE INDEX IF NOT EXISTS ux_platform_api_key_secret_sha256
                ON platform_api_key (secretsha256);
            CREATE UNIQUE INDEX IF NOT EXISTS ux_platform_api_key_prefix
                ON platform_api_key (keyprefix);
            CREATE INDEX IF NOT EXISTS ix_platform_api_key_app
                ON platform_api_key (appid);
            CREATE INDEX IF NOT EXISTS ix_platform_api_app_client
                ON platform_api_app (clientid);
            CREATE INDEX IF NOT EXISTS ix_platform_api_grant_app
                ON platform_api_grant (appid);
            CREATE INDEX IF NOT EXISTS ix_platform_api_call_log_lookup
                ON platform_api_call_log (occurredatutc, appid, endpointid);
            CREATE INDEX IF NOT EXISTS ix_platform_api_call_log_keyset
                ON platform_api_call_log (occurredatutc DESC, calllogid DESC);
            CREATE INDEX IF NOT EXISTS ix_platform_api_call_log_req
                ON platform_api_call_log (requestid);
            CREATE INDEX IF NOT EXISTS ix_platform_api_call_log_runtime_tenant
                ON platform_api_call_log (runtimeid, tenantid, occurredatutc);
            """,
            Array.Empty<SugarParameter>()).ConfigureAwait(false);
    }

    private async Task UpgradeSqliteRunRegistryToBindingKeyIfLegacyAsync(ISqlSugarClient db)
    {
        List<string> cols = await db.Ado.SqlQueryAsync<string>(
            "SELECT name FROM pragma_table_info('platform_run_registry');",
            Array.Empty<SugarParameter>()).ConfigureAwait(false);
        if (cols.Count == 0 || cols.Contains("bindingkey", StringComparer.OrdinalIgnoreCase))
        {
            return;
        }

        string runtimeExpr = cols.Contains("runtimeid", StringComparer.OrdinalIgnoreCase)
            ? "COALESCE(NULLIF(TRIM(RuntimeId), ''), 'default')"
            : "'default'";
        string sourceKindExpr = cols.Contains("sourcekind", StringComparer.OrdinalIgnoreCase) ? "SourceKind" : "NULL";
        string planIdExpr = cols.Contains("planid", StringComparer.OrdinalIgnoreCase) ? "PlanId" : "NULL";

        using SqlSugarClient tx = CreateTransactionalClient();
        await tx.Ado.ExecuteCommandAsync("PRAGMA busy_timeout=5000;", Array.Empty<SugarParameter>()).ConfigureAwait(false);
        await tx.Ado.BeginTranAsync().ConfigureAwait(false);
        try
        {
            await tx.Ado.ExecuteCommandAsync(
                $"""
                DROP TABLE IF EXISTS platform_run_registry__u5_new;
                CREATE TABLE platform_run_registry__u5_new (
                    BindingKey TEXT PRIMARY KEY NOT NULL,
                    RunId TEXT NOT NULL,
                    TenantId TEXT NOT NULL,
                    SolutionId TEXT NOT NULL,
                    SpiderId TEXT NOT NULL,
                    SpiderVersion TEXT NOT NULL,
                    DataSourceId TEXT NULL,
                    State TEXT NOT NULL,
                    IsInputSealed INTEGER NOT NULL,
                    CreatedBy TEXT NOT NULL,
                    CreatedAtUtc TEXT NOT NULL,
                    UpdatedAtUtc TEXT NOT NULL,
                    RuntimeId TEXT NOT NULL DEFAULT 'default',
                    SourceKind TEXT NULL,
                    PlanId TEXT NULL
                );
                INSERT INTO platform_run_registry__u5_new (
                    BindingKey, RunId, TenantId, SolutionId, SpiderId, SpiderVersion, DataSourceId,
                    State, IsInputSealed, CreatedBy, CreatedAtUtc, UpdatedAtUtc, RuntimeId, SourceKind, PlanId)
                SELECT
                    {runtimeExpr} || '::' || TRIM(RunId),
                    TRIM(RunId), TenantId, SolutionId, SpiderId, SpiderVersion, DataSourceId,
                    State, IsInputSealed, CreatedBy, CreatedAtUtc, UpdatedAtUtc,
                    {runtimeExpr}, {sourceKindExpr}, {planIdExpr}
                FROM platform_run_registry;
                DROP TABLE platform_run_registry;
                ALTER TABLE platform_run_registry__u5_new RENAME TO platform_run_registry;
                """,
                Array.Empty<SugarParameter>()).ConfigureAwait(false);
            await tx.Ado.CommitTranAsync().ConfigureAwait(false);
        }
        catch
        {
            try
            {
                await tx.Ado.RollbackTranAsync().ConfigureAwait(false);
            }
            catch
            {
            }

            throw;
        }
    }

    private async Task UpgradeSqlitePlanRegistryToBindingKeyIfLegacyAsync(ISqlSugarClient db)
    {
        List<string> cols = await db.Ado.SqlQueryAsync<string>(
            "SELECT name FROM pragma_table_info('platform_plan_registry');",
            Array.Empty<SugarParameter>()).ConfigureAwait(false);
        if (cols.Count == 0 || cols.Contains("bindingkey", StringComparer.OrdinalIgnoreCase))
        {
            return;
        }

        string runtimeExpr = cols.Contains("runtimeid", StringComparer.OrdinalIgnoreCase)
            ? "COALESCE(NULLIF(TRIM(RuntimeId), ''), 'default')"
            : "'default'";
        string targetOpExpr = cols.Contains("targetoperation", StringComparer.OrdinalIgnoreCase) ? "TargetOperation" : "NULL";

        using SqlSugarClient tx = CreateTransactionalClient();
        await tx.Ado.ExecuteCommandAsync("PRAGMA busy_timeout=5000;", Array.Empty<SugarParameter>()).ConfigureAwait(false);
        await tx.Ado.BeginTranAsync().ConfigureAwait(false);
        try
        {
            await tx.Ado.ExecuteCommandAsync(
                $"""
                DROP TABLE IF EXISTS platform_plan_registry__u5_new;
                CREATE TABLE platform_plan_registry__u5_new (
                    BindingKey TEXT PRIMARY KEY NOT NULL,
                    PlanId TEXT NOT NULL,
                    TenantId TEXT NOT NULL,
                    SpiderId TEXT NOT NULL,
                    DataSourceId TEXT NULL,
                    TargetOperation TEXT NULL,
                    CreatedBy TEXT NOT NULL,
                    CreatedAtUtc TEXT NOT NULL,
                    UpdatedAtUtc TEXT NOT NULL,
                    RuntimeId TEXT NOT NULL DEFAULT 'default'
                );
                INSERT INTO platform_plan_registry__u5_new (
                    BindingKey, PlanId, TenantId, SpiderId, DataSourceId, TargetOperation,
                    CreatedBy, CreatedAtUtc, UpdatedAtUtc, RuntimeId)
                SELECT
                    {runtimeExpr} || '::' || TRIM(PlanId),
                    TRIM(PlanId), TenantId, SpiderId, DataSourceId, {targetOpExpr},
                    CreatedBy, CreatedAtUtc, UpdatedAtUtc,
                    {runtimeExpr}
                FROM platform_plan_registry;
                DROP TABLE platform_plan_registry;
                ALTER TABLE platform_plan_registry__u5_new RENAME TO platform_plan_registry;
                """,
                Array.Empty<SugarParameter>()).ConfigureAwait(false);
            await tx.Ado.CommitTranAsync().ConfigureAwait(false);
        }
        catch
        {
            try
            {
                await tx.Ado.RollbackTranAsync().ConfigureAwait(false);
            }
            catch
            {
            }

            throw;
        }
    }

    private static (List<EntityColumnExpectation> Columns, List<string> PrimaryKeyColumns) ResolveExpectedEntitySchema(
        string legacyTable)
    {
        Type[] allTypes = [.. CorePlatformEntityTypes, .. EcommerceEntityTypes];
        AdditiveLegacyColumns.TryGetValue(legacyTable, out HashSet<string>? additiveSet);
        foreach (Type entityType in allTypes)
        {
            SugarTable? tableAttr = entityType.GetCustomAttribute<SugarTable>();
            if (tableAttr is null || !string.Equals(tableAttr.TableName, legacyTable, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            List<EntityColumnExpectation> cols = [];
            List<string> pks = [];
            foreach (PropertyInfo prop in entityType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                SugarColumn? colAttr = prop.GetCustomAttribute<SugarColumn>();
                if (colAttr is { IsIgnore: true })
                {
                    continue;
                }

                string colName = (colAttr?.ColumnName ?? prop.Name).ToLowerInvariant();
                if (additiveSet is not null && additiveSet.Contains(colName))
                {
                    continue;
                }
                bool isPk = colAttr is { IsPrimaryKey: true };
                bool isNullable = !isPk && (colAttr is { IsNullable: true } || Nullable.GetUnderlyingType(prop.PropertyType) is not null);
                Type coreType = Nullable.GetUnderlyingType(prop.PropertyType) ?? prop.PropertyType;
                bool isText = coreType == typeof(string) &&
                    string.Equals(colAttr?.ColumnDataType, "text", StringComparison.OrdinalIgnoreCase);
                string[] expectedPgDataTypes = coreType switch
                {
                    _ when coreType == typeof(long) => ["bigint"],
                    _ when coreType == typeof(int) => ["integer"],
                    _ when coreType == typeof(short) => ["smallint"],
                    _ when coreType == typeof(bool) => ["boolean"],
                    _ when coreType == typeof(decimal) => ["numeric"],
                    _ when coreType == typeof(double) => ["double precision"],
                    _ when coreType == typeof(DateTime) || coreType == typeof(DateTimeOffset) =>
                        ["timestamp without time zone", "timestamp with time zone"],
                    _ when coreType == typeof(string) && isText => ["text"],
                    _ when coreType == typeof(string) && colAttr is { Length: > 0 } => ["character varying"],
                    _ when coreType == typeof(string) => ["text", "character varying"],
                    _ => throw new InvalidOperationException(
                        $"Unsupported CLR column type '{coreType.FullName}' on '{entityType.Name}.{prop.Name}' for legacy table validation."),
                };
                int? varcharLength = coreType == typeof(string) && !isText && colAttr is { Length: > 0 }
                    ? colAttr.Length
                    : null;
                int? numericPrecision = coreType == typeof(decimal) && colAttr is { Length: > 0 }
                    ? colAttr.Length
                    : null;
                int? numericScale = coreType == typeof(decimal) && colAttr is { Length: > 0 }
                    ? colAttr.DecimalDigits
                    : null;
                int? minDateTimePrecision = coreType == typeof(DateTime) || coreType == typeof(DateTimeOffset)
                    ? 6
                    : null;

                cols.Add(new EntityColumnExpectation(
                    colName,
                    isPk,
                    isNullable,
                    expectedPgDataTypes,
                    varcharLength,
                    numericPrecision,
                    numericScale,
                    minDateTimePrecision));
                if (isPk)
                {
                    pks.Add(colName);
                }
            }

            if (pks.Count == 0 && LegacyPrimaryKeyFallback.TryGetValue(legacyTable, out string[]? legacyFallbackPk))
            {
                pks.AddRange(legacyFallbackPk);
            }

            return (cols, pks);
        }

        throw new InvalidOperationException($"No platform entity mapping exists for legacy table 'public.{legacyTable}'.");
    }

    private static async Task<List<PgColumnInfo>> QueryPgColumnsAsync(
        SqlSugarClient migrationTx,
        string schema,
        string table)
    {
        List<string> rawRows = await migrationTx.Ado.SqlQueryAsync<string>(
            """
            SELECT column_name || '|' || data_type || '|' || is_nullable || '|' ||
                   COALESCE(character_maximum_length::text, '') || '|' ||
                   COALESCE(numeric_precision::text, '') || '|' ||
                   COALESCE(numeric_scale::text, '') || '|' ||
                   COALESCE(datetime_precision::text, '')
            FROM information_schema.columns
            WHERE table_schema = @s AND table_name = @t
            ORDER BY column_name;
            """,
            new SugarParameter[] { new("@s", schema), new("@t", table) }).ConfigureAwait(false);

        List<PgColumnInfo> result = new(rawRows.Count);
        foreach (string row in rawRows)
        {
            string[] parts = row.Split('|');
            if (parts.Length != 7)
            {
                throw new InvalidOperationException(
                    $"Unexpected information_schema.columns format for '{schema}.{table}': '{row}'.");
            }

            int? charLen = int.TryParse(parts[3], CultureInfo.InvariantCulture, out int parsedChar) ? parsedChar : null;
            int? numPrec = int.TryParse(parts[4], CultureInfo.InvariantCulture, out int parsedPrec) ? parsedPrec : null;
            int? numScale = int.TryParse(parts[5], CultureInfo.InvariantCulture, out int parsedScale) ? parsedScale : null;
            int? dtPrec = int.TryParse(parts[6], CultureInfo.InvariantCulture, out int parsedDtPrec) ? parsedDtPrec : null;
            result.Add(new PgColumnInfo(parts[0], parts[1], parts[2], charLen, numPrec, numScale, dtPrec));
        }

        return result;
    }

    private static async Task<List<string>> QueryPrimaryKeyColumnsAsync(
        SqlSugarClient migrationTx,
        string schema,
        string table)
    {
        const string pkQuery = """
            SELECT a.attname
            FROM pg_index i
            JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = ANY(i.indkey)
            WHERE i.indrelid = to_regclass(@qual)
              AND i.indisprimary
            ORDER BY array_position(i.indkey, a.attnum);
            """;

        return await migrationTx.Ado.SqlQueryAsync<string>(
            pkQuery,
            new SugarParameter[] { new("@qual", $"{QuoteIdent(schema)}.{QuoteIdent(table)}") }).ConfigureAwait(false);
    }

    private static bool IsTimestamptz(string dataType) =>
        string.Equals(dataType, "timestamp with time zone", StringComparison.OrdinalIgnoreCase);

    private static bool IsTimestampWithoutTz(string dataType) =>
        string.Equals(dataType, "timestamp without time zone", StringComparison.OrdinalIgnoreCase);

    private static void ValidateColumnAgainstExpectation(
        string relationLabel,
        EntityColumnExpectation exp,
        PgColumnInfo col)
    {
        string expectedNullability = exp.IsNullable ? "YES" : "NO";
        if (!string.Equals(col.IsNullable, expectedNullability, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Table '{relationLabel}' column '{exp.ColumnName}' nullability mismatch ('{col.IsNullable}' vs expected '{expectedNullability}').");
        }

        if (!exp.ExpectedPgDataTypes.Contains(col.DataType, StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Table '{relationLabel}' column '{exp.ColumnName}' data type mismatch ('{col.DataType}' vs expected '{string.Join("' or '", exp.ExpectedPgDataTypes)}').");
        }

        if (exp.VarcharLength.HasValue && col.CharacterMaximumLength != exp.VarcharLength.Value)
        {
            throw new InvalidOperationException(
                $"Table '{relationLabel}' column '{exp.ColumnName}' width mismatch ('{col.DataType}({col.CharacterMaximumLength})' vs expected 'character varying({exp.VarcharLength.Value})').");
        }

        if (exp.NumericPrecision.HasValue &&
            (col.NumericPrecision != exp.NumericPrecision.Value ||
             col.NumericScale != exp.NumericScale))
        {
            throw new InvalidOperationException(
                $"Table '{relationLabel}' column '{exp.ColumnName}' numeric precision/scale mismatch ('{col.DataType}({col.NumericPrecision},{col.NumericScale})' vs expected 'numeric({exp.NumericPrecision.Value},{exp.NumericScale})').");
        }

        if (exp.MinDateTimePrecision.HasValue &&
            (!col.DateTimePrecision.HasValue || col.DateTimePrecision.Value < exp.MinDateTimePrecision.Value))
        {
            throw new InvalidOperationException(
                $"Table '{relationLabel}' column '{exp.ColumnName}' datetime precision mismatch ('{col.DataType}({col.DateTimePrecision})' vs required microsecond precision >= {exp.MinDateTimePrecision.Value}); reduced timestamp precision would truncate sub-second event ordering.");
        }
    }

    private static async Task<List<string>> VerifyTargetOnlyTableCompatibilityAsync(
        SqlSugarClient migrationTx,
        string legacyTable,
        string targetSchema,
        string targetTable,
        string targetQualified)
    {
        (List<EntityColumnExpectation> expectedCols, List<string> expectedPkCols) = ResolveExpectedEntitySchema(legacyTable);

        List<string> newPk = await QueryPrimaryKeyColumnsAsync(migrationTx, targetSchema, targetTable).ConfigureAwait(false);
        bool matchesExpectedPk = newPk.Count > 0 && newPk.SequenceEqual(expectedPkCols, StringComparer.OrdinalIgnoreCase);
        bool matchesUpgradedBindingKeyPk = newPk.SequenceEqual(["bindingkey"], StringComparer.OrdinalIgnoreCase) &&
                                           LegacyPrimaryKeyFallback.ContainsKey(legacyTable);
        if (!matchesExpectedPk && !matchesUpgradedBindingKeyPk)
        {
            throw new InvalidOperationException(
                $"Target table '{targetQualified}' is missing or has an incompatible primary key constraint (found=[{string.Join(",", newPk)}], expected=[{string.Join(",", expectedPkCols)}]).");
        }

        List<PgColumnInfo> newCols = await QueryPgColumnsAsync(migrationTx, targetSchema, targetTable).ConfigureAwait(false);
        AdditiveLegacyColumns.TryGetValue(legacyTable, out HashSet<string>? additiveCols);
        Dictionary<string, PgColumnInfo> newColLookup = newCols.ToDictionary(static c => c.ColumnName, StringComparer.OrdinalIgnoreCase);
        int nonAdditiveNewCount = additiveCols is null
            ? newCols.Count
            : newCols.Count(c => !additiveCols.Contains(c.ColumnName));
        if (nonAdditiveNewCount == 0 || nonAdditiveNewCount != expectedCols.Count)
        {
            throw new InvalidOperationException(
                $"Target table '{targetQualified}' has incompatible column count ({newCols.Count} vs expected {expectedCols.Count}).");
        }
        List<string> targetTimestamptzCols = [];
        foreach (EntityColumnExpectation exp in expectedCols)
        {
            if (!newColLookup.TryGetValue(exp.ColumnName, out PgColumnInfo? newCol))
            {
                throw new InvalidOperationException(
                    $"Target table '{targetQualified}' is missing required column '{exp.ColumnName}'.");
            }

            ValidateColumnAgainstExpectation(targetQualified, exp, newCol);
            if (IsTimestamptz(newCol.DataType))
            {
                targetTimestamptzCols.Add(newCol.ColumnName);
            }
        }

        return targetTimestamptzCols;
    }

    private static async Task NormalizeTargetTimestamptzColumnsAsync(
        SqlSugarClient migrationTx,
        string targetSchema,
        string targetTable,
        IReadOnlyList<string> timestamptzColumns)
    {
        if (timestamptzColumns.Count == 0)
        {
            return;
        }

        string alterClauses = string.Join(
            ", ",
            timestamptzColumns.Select(static col =>
                $"ALTER COLUMN {QuoteIdent(col)} TYPE timestamp(6) without time zone USING ({QuoteIdent(col)} AT TIME ZONE 'UTC')"));
        await migrationTx.Ado.ExecuteCommandAsync(
            $"ALTER TABLE {QuoteIdent(targetSchema)}.{QuoteIdent(targetTable)} {alterClauses};",
            Array.Empty<SugarParameter>()).ConfigureAwait(false);
    }

    private static string BuildTargetColumnListSql(IReadOnlyList<MatchedColumnProjection> matchedCols) =>
        string.Join(", ", matchedCols.Select(static c => QuoteIdent(c.ColumnName)));

    private static string BuildLegacySelectProjectionSql(IReadOnlyList<MatchedColumnProjection> matchedCols) =>
        string.Join(", ", matchedCols.Select(static c =>
            c.LegacyIsTimestamptz && !c.TargetIsTimestamptz
                ? $"({QuoteIdent(c.ColumnName)} AT TIME ZONE 'UTC') AS {QuoteIdent(c.ColumnName)}"
                : QuoteIdent(c.ColumnName)));

    private static async Task<(List<MatchedColumnProjection> MatchedCols, List<string> PkCols)> VerifyLegacyTableAndTargetCompatibilityAsync(
        SqlSugarClient migrationTx,
        string legacyTable,
        string targetSchema,
        string targetTable,
        string targetQualified,
        bool targetExists,
        long oldCount,
        long newCount)
    {
        (List<EntityColumnExpectation> expectedCols, List<string> expectedPkCols) = ResolveExpectedEntitySchema(legacyTable);

        List<string> oldPk = await QueryPrimaryKeyColumnsAsync(migrationTx, "public", legacyTable).ConfigureAwait(false);
        if (oldPk.Count == 0 || !oldPk.SequenceEqual(expectedPkCols, StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Legacy table 'public.{legacyTable}' is missing or has an incompatible primary key constraint (found=[{string.Join(",", oldPk)}], expected=[{string.Join(",", expectedPkCols)}]).");
        }

        List<PgColumnInfo> oldCols = await QueryPgColumnsAsync(migrationTx, "public", legacyTable).ConfigureAwait(false);
        if (oldCols.Count == 0 || oldCols.Count != expectedCols.Count)
        {
            throw new InvalidOperationException(
                $"Legacy table 'public.{legacyTable}' ({oldCount} rows) has incompatible column count ({oldCols.Count} vs expected {expectedCols.Count}).");
        }

        Dictionary<string, PgColumnInfo> oldColLookup = oldCols.ToDictionary(static c => c.ColumnName, StringComparer.OrdinalIgnoreCase);
        foreach (EntityColumnExpectation exp in expectedCols)
        {
            if (!oldColLookup.TryGetValue(exp.ColumnName, out PgColumnInfo? oldCol))
            {
                throw new InvalidOperationException(
                    $"Legacy table 'public.{legacyTable}' is missing required column '{exp.ColumnName}'.");
            }

            ValidateColumnAgainstExpectation($"public.{legacyTable}", exp, oldCol);
        }

        if (!targetExists)
        {
            List<MatchedColumnProjection> legacyOnlyCols = oldCols
                .Select(static c => new MatchedColumnProjection(c.ColumnName, IsTimestamptz(c.DataType), TargetIsTimestamptz: false))
                .ToList();
            return (legacyOnlyCols, oldPk);
        }

        List<string> newPk = await QueryPrimaryKeyColumnsAsync(migrationTx, targetSchema, targetTable).ConfigureAwait(false);
        if (newPk.Count == 0 || !oldPk.SequenceEqual(newPk, StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Cannot reconcile coexisting tables 'public.{legacyTable}' and '{targetQualified}': primary keys differ ([{string.Join(",", oldPk)}] vs [{string.Join(",", newPk)}]).");
        }

        List<PgColumnInfo> newCols = await QueryPgColumnsAsync(migrationTx, targetSchema, targetTable).ConfigureAwait(false);
        if (oldCols.Count != newCols.Count)
        {
            throw new InvalidOperationException(
                $"Cannot reconcile coexisting tables 'public.{legacyTable}' ({oldCount} rows) and '{targetQualified}' ({newCount} rows): column counts differ ({oldCols.Count} vs {newCols.Count}).");
        }

        Dictionary<string, PgColumnInfo> newColLookup = newCols.ToDictionary(static c => c.ColumnName, StringComparer.OrdinalIgnoreCase);
        Dictionary<string, EntityColumnExpectation> expLookup = expectedCols.ToDictionary(static e => e.ColumnName, StringComparer.OrdinalIgnoreCase);
        List<MatchedColumnProjection> matchedCols = new(oldCols.Count);
        foreach (PgColumnInfo oldCol in oldCols)
        {
            if (!newColLookup.TryGetValue(oldCol.ColumnName, out PgColumnInfo? newCol))
            {
                throw new InvalidOperationException(
                    $"Cannot reconcile coexisting tables 'public.{legacyTable}' ({oldCount} rows) and '{targetQualified}' ({newCount} rows): column '{oldCol.ColumnName}' is missing from target.");
            }

            if (expLookup.TryGetValue(oldCol.ColumnName, out EntityColumnExpectation? exp))
            {
                ValidateColumnAgainstExpectation(targetQualified, exp, newCol);
            }

            bool oldIsTimestamptz = IsTimestamptz(oldCol.DataType);
            bool newIsTimestamptz = IsTimestamptz(newCol.DataType);
            bool sameDataType = string.Equals(oldCol.DataType, newCol.DataType, StringComparison.OrdinalIgnoreCase);
            bool timestamptzToTimestamp = oldIsTimestamptz && IsTimestampWithoutTz(newCol.DataType);

            if (!(sameDataType || timestamptzToTimestamp) ||
                !string.Equals(oldCol.IsNullable, newCol.IsNullable, StringComparison.OrdinalIgnoreCase) ||
                oldCol.CharacterMaximumLength != newCol.CharacterMaximumLength ||
                oldCol.NumericPrecision != newCol.NumericPrecision ||
                oldCol.NumericScale != newCol.NumericScale)
            {
                throw new InvalidOperationException(
                    $"Cannot reconcile coexisting tables 'public.{legacyTable}' ({oldCount} rows) and '{targetQualified}' ({newCount} rows): column '{oldCol.ColumnName}' attribute mismatch ('{oldCol.DataType}', nullable={oldCol.IsNullable}, len={oldCol.CharacterMaximumLength}, prec={oldCol.NumericPrecision}, scale={oldCol.NumericScale}, dtPrec={oldCol.DateTimePrecision} vs '{newCol.DataType}', nullable={newCol.IsNullable}, len={newCol.CharacterMaximumLength}, prec={newCol.NumericPrecision}, scale={newCol.NumericScale}, dtPrec={newCol.DateTimePrecision}).");
            }

            matchedCols.Add(new MatchedColumnProjection(oldCol.ColumnName, oldIsTimestamptz, newIsTimestamptz));
        }

        return (matchedCols, oldPk);
    }

    private static async Task VerifyAndMergeOrRejectCoexistingTablesAsync(
        SqlSugarClient migrationTx,
        string legacyTable,
        string targetSchema,
        string targetTable,
        string targetQualified,
        long oldCount,
        long newCount)
    {
        (List<MatchedColumnProjection> matchedCols, List<string> pkCols) = await VerifyLegacyTableAndTargetCompatibilityAsync(
            migrationTx,
            legacyTable,
            targetSchema,
            targetTable,
            targetQualified,
            targetExists: true,
            oldCount,
            newCount).ConfigureAwait(false);

        string targetColsSql = BuildTargetColumnListSql(matchedCols);
        string legacySelectSql = BuildLegacySelectProjectionSql(matchedCols);
        string pkTuple = string.Join(", ", pkCols.Select(QuoteIdent));
        string legacyRel = $"public.{QuoteIdent(legacyTable)}";
        string targetRel = $"{QuoteIdent(targetSchema)}.{QuoteIdent(targetTable)}";

        long conflictsOld;
        long conflictsNew;
        try
        {
            conflictsOld = await ExecuteCountAsync(
                migrationTx,
                $"""
                SELECT COUNT(*) FROM (
                  SELECT {legacySelectSql} FROM {legacyRel} WHERE ({pkTuple}) IN (SELECT {pkTuple} FROM {targetRel})
                  EXCEPT
                  SELECT {targetColsSql} FROM {targetRel}
                ) AS conflicting_keys_old;
                """).ConfigureAwait(false);

            conflictsNew = await ExecuteCountAsync(
                migrationTx,
                $"""
                SELECT COUNT(*) FROM (
                  SELECT {targetColsSql} FROM {targetRel} WHERE ({pkTuple}) IN (SELECT {pkTuple} FROM {legacyRel})
                  EXCEPT
                  SELECT {legacySelectSql} FROM {legacyRel}
                ) AS conflicting_keys_new;
                """).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                $"Cannot reconcile coexisting non-empty tables 'public.{legacyTable}' ({oldCount} rows) and '{targetQualified}' ({newCount} rows): {ex.Message}",
                ex);
        }

        if (conflictsOld > 0 || conflictsNew > 0)
        {
            throw new InvalidOperationException(
                $"Cannot reconcile coexisting non-empty tables 'public.{legacyTable}' ({oldCount} rows) and '{targetQualified}' ({newCount} rows): {conflictsOld + conflictsNew} overlapping primary-key row(s) diverge.");
        }

        await migrationTx.Ado.ExecuteCommandAsync(
            $"""
            INSERT INTO {targetRel} ({targetColsSql})
            SELECT {legacySelectSql} FROM {legacyRel}
            WHERE ({pkTuple}) NOT IN (SELECT {pkTuple} FROM {targetRel});
            """,
            Array.Empty<SugarParameter>()).ConfigureAwait(false);

        long unmigrated = await ExecuteCountAsync(
            migrationTx,
            $"""
            SELECT COUNT(*) FROM (
              SELECT {legacySelectSql} FROM {legacyRel}
              EXCEPT
              SELECT {targetColsSql} FROM {targetRel}
            ) AS rem;
            """).ConfigureAwait(false);

        long finalNewCount = await ExecuteCountAsync(
            migrationTx,
            $"SELECT COUNT(*) FROM {targetRel};").ConfigureAwait(false);

        if (unmigrated != 0 || finalNewCount < Math.Max(oldCount, newCount))
        {
            throw new InvalidOperationException(
                $"Cannot drop legacy table 'public.{legacyTable}' after merge into '{targetQualified}': unmigrated={unmigrated}, finalCount={finalNewCount}, oldCount={oldCount}, newCount={newCount}.");
        }

        await migrationTx.Ado.ExecuteCommandAsync(
            $"DROP TABLE {legacyRel};",
            Array.Empty<SugarParameter>()).ConfigureAwait(false);

        await NormalizeTargetTimestamptzColumnsAsync(
            migrationTx,
            targetSchema,
            targetTable,
            matchedCols.Where(static c => c.TargetIsTimestamptz).Select(static c => c.ColumnName).ToList()).ConfigureAwait(false);
    }

    private static string QuoteIdent(string identifier) =>
        $"\"{identifier.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";

    private static async Task<long> ExecuteCountAsync(SqlSugarClient client, string sql)
    {
        object? scalar = await client.Ado.GetScalarAsync(sql, Array.Empty<SugarParameter>()).ConfigureAwait(false);
        return Convert.ToInt64(scalar, CultureInfo.InvariantCulture);
    }

    private static string? ResolvePgTableName(Type entityType)
    {
        SugarTable? attr = entityType.GetCustomAttribute<SugarTable>();
        if (attr?.TableName is not null && PgSchemaTableMap.TryGetValue(attr.TableName, out string? mapped))
        {
            return mapped;
        }

        return attr?.TableName;
    }

    public void Dispose()
    {
        Db.Dispose();
        SqliteWriteGate?.Dispose();
        _initLock.Dispose();
    }
}
