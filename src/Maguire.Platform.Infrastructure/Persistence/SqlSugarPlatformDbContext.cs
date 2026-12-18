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
}

public sealed class SqlSugarPlatformDbContext : IDisposable
{
    private static readonly Type[] PlatformEntityTypes =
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
        typeof(EcommerceProductSnapshotRow),
        typeof(EcommercePriceHistoryRow),
    ];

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
        ["ecommerce_product_snapshot"] = "ecommerce.product_snapshot",
        ["ecommerce_price_history"] = "ecommerce.price_history",
    };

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

                        await migrationTx.Ado.ExecuteCommandAsync(
                            "CREATE SCHEMA IF NOT EXISTS platform; CREATE SCHEMA IF NOT EXISTS ecommerce;",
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

                        List<string> currentTables = await bootstrapTx.Ado.SqlQueryAsync<string>(
                            "SELECT table_schema || '.' || table_name FROM information_schema.tables WHERE table_type = 'BASE TABLE' AND table_schema IN ('platform', 'ecommerce');",
                            Array.Empty<SugarParameter>()).ConfigureAwait(false);
                        HashSet<string> existingSet = new(currentTables, StringComparer.OrdinalIgnoreCase);

                        List<Type> missingTypes = [];
                        foreach (Type entityType in PlatformEntityTypes)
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
                    Db.CodeFirst.InitTables(PlatformEntityTypes);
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

    private static (List<EntityColumnExpectation> Columns, List<string> PrimaryKeyColumns) ResolveExpectedEntitySchema(
        string legacyTable)
    {
        foreach (Type entityType in PlatformEntityTypes)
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
        if (newPk.Count == 0 || !newPk.SequenceEqual(expectedPkCols, StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Target table '{targetQualified}' is missing or has an incompatible primary key constraint (found=[{string.Join(",", newPk)}], expected=[{string.Join(",", expectedPkCols)}]).");
        }

        List<PgColumnInfo> newCols = await QueryPgColumnsAsync(migrationTx, targetSchema, targetTable).ConfigureAwait(false);
        if (newCols.Count == 0 || newCols.Count != expectedCols.Count)
        {
            throw new InvalidOperationException(
                $"Target table '{targetQualified}' has incompatible column count ({newCols.Count} vs expected {expectedCols.Count}).");
        }

        Dictionary<string, PgColumnInfo> newColLookup = newCols.ToDictionary(static c => c.ColumnName, StringComparer.OrdinalIgnoreCase);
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
