using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Maguire.Platform.Application.Contracts;
using Maguire.Platform.Application.Ports;
using Maguire.Platform.Application.Services;
using Maguire.Platform.Domain.Entities;
using Maguire.Platform.Domain.Exceptions;
using Maguire.Platform.Domain.Security;
using Maguire.Platform.Infrastructure.Persistence;
using Maguire.Platform.Infrastructure.Runtime;
using Maguire.Platform.Infrastructure.Security;
using Microsoft.Data.Sqlite;
using Npgsql;
using Xunit;

namespace Maguire.Platform.Tests;

public sealed class PlatformWaveU5HardeningTests
{
    private static readonly PlatformPrincipal Admin = new(
        "usr-admin", "admin", PlatformRole.PlatformAdmin, "default",
        PlatformRolePermissions.GetPermissions(PlatformRole.PlatformAdmin), "Platform Admin");

    private static readonly PlatformPrincipal TenantAOperator = new(
        "usr-op-a", "op-a", PlatformRole.TenantOperator, "tenant-a",
        PlatformRolePermissions.GetPermissions(PlatformRole.TenantOperator), "Tenant A Operator");

    private static readonly PlatformPrincipal TenantBOperator = new(
        "usr-op-b", "op-b", PlatformRole.TenantOperator, "tenant-b",
        PlatformRolePermissions.GetPermissions(PlatformRole.TenantOperator), "Tenant B Operator");

    // ── [P0-1] Monthly Quota Exhaustion Rolls Back Daily Usage (SQLite & PG16) ──

    [Fact]
    public async Task P0_1_MonthlyQuotaExhaustion_RollsBackDailyUsage_AndDenies_SQLite()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string tempDir = Path.Combine(Path.GetTempPath(), $"maguire-u5-p01-sq-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string dbPath = Path.Combine(tempDir, "platform.db");
        string connStr = $"Data Source={dbPath};Cache=Shared";

        try
        {
            using SqlSugarPlatformDbContext db = new(new PlatformDatabaseOptions { Provider = PlatformDbProvider.Sqlite, ConnectionString = connStr });
            SqlSugarPlatformRepository platRepo = new(db);
            SqlSugarOpenApiRepository openRepo = new(db);
            await platRepo.EnsureInitializedAsync(ct);

            DateTimeOffset fixedNow = new(2026, 6, 15, 10, 0, 0, TimeSpan.Zero);
            await AssertMonthlyQuotaExhaustionAtomicAsync(openRepo, fixedNow, ct);

            await using SqliteConnection verifyConn = new(connStr);
            await verifyConn.OpenAsync(ct);
            long dailyUsed = await ExecuteSqliteInt64Async(
                verifyConn,
                "SELECT usedcount FROM platform_api_quota_usage WHERE appid = 'app-p01' AND endpointid = 'data.catalog.items' AND periodkind = 'Day';",
                ct);
            long monthlyUsed = await ExecuteSqliteInt64Async(
                verifyConn,
                "SELECT usedcount FROM platform_api_quota_usage WHERE appid = 'app-p01' AND endpointid = 'data.catalog.items' AND periodkind = 'Month';",
                ct);
            Assert.Equal(2L, dailyUsed);
            Assert.Equal(2L, monthlyUsed);
        }
        finally
        {
            PlatformTestHarness.DeleteDirectoryWithSqliteCleanup(tempDir);
        }
    }

    [Fact]
    public async Task P0_1_MonthlyQuotaExhaustion_RollsBackDailyUsage_AndDenies_PG16()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string dbName = $"maguire_u5_p01_{Guid.NewGuid():N}"[..32];
        string pgConn = await PlatformTestHarness.CreateEphemeralPgDatabaseAsync(dbName, ct);

        try
        {
            using SqlSugarPlatformDbContext db = new(new PlatformDatabaseOptions { Provider = PlatformDbProvider.PostgreSql, ConnectionString = pgConn });
            SqlSugarPlatformRepository platRepo = new(db);
            SqlSugarOpenApiRepository openRepo = new(db);
            await platRepo.EnsureInitializedAsync(ct);

            DateTimeOffset fixedNow = new(2026, 6, 15, 10, 0, 0, TimeSpan.Zero);
            await AssertMonthlyQuotaExhaustionAtomicAsync(openRepo, fixedNow, ct);

            await using NpgsqlConnection verifyConn = new(pgConn);
            await verifyConn.OpenAsync(ct);
            long dailyUsed = await ExecutePgInt64Async(
                verifyConn,
                "SELECT usedcount FROM platform.api_quota_usage WHERE appid = 'app-p01' AND endpointid = 'data.catalog.items' AND periodkind = 'Day';",
                ct);
            long monthlyUsed = await ExecutePgInt64Async(
                verifyConn,
                "SELECT usedcount FROM platform.api_quota_usage WHERE appid = 'app-p01' AND endpointid = 'data.catalog.items' AND periodkind = 'Month';",
                ct);
            Assert.Equal(2L, dailyUsed);
            Assert.Equal(2L, monthlyUsed);
        }
        finally
        {
            await PlatformTestHarness.DropEphemeralPgDatabaseAsync(dbName);
        }
    }

    private static async Task AssertMonthlyQuotaExhaustionAtomicAsync(
        IOpenApiRepository openRepo,
        DateTimeOffset now,
        CancellationToken ct)
    {
        // Daily limit is generous (10), monthly limit is strict (2).
        // 6 concurrent callers MUST yield strictly 2 Allowed and 4 Denied (MonthlyQuotaExceeded),
        // and daily usage MUST roll back to 2 (never inflated to 6!).
        Task<QuotaReservationResult>[] racers = Enumerable.Range(0, 6)
            .Select(_ => openRepo.TryReserveQuotaAsync(
                appId: "app-p01",
                endpointId: "data.catalog.items",
                dailyLimit: 10,
                monthlyLimit: 2,
                timeZoneId: "UTC",
                nowUtc: now,
                ct: ct))
            .ToArray();

        QuotaReservationResult[] results = await Task.WhenAll(racers);
        Assert.Equal(2, results.Count(static r => r.Allowed));
        Assert.Equal(4, results.Count(static r => !r.Allowed));
        Assert.All(
            results.Where(static r => !r.Allowed),
            static r => Assert.Equal("MonthlyQuotaExceeded", r.DeniedReason));
    }

    // ── [P0-2] Multi-Runtime Cross-Tenant Run/Plan/Webhook Isolation (SQLite & PG16) ──

    [Fact]
    public async Task P0_2_DualRuntime_CrossTenant_RunPlanAndWebhookIsolation_PG16_AndLegacyUpgrade()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string dbName = $"maguire_u5_p02_{Guid.NewGuid():N}"[..32];
        string pgConn = await PlatformTestHarness.CreateEphemeralPgDatabaseAsync(dbName, ct);

        try
        {
            // 1. Simulate pre-U5 PG schema (platform.run_registry & platform.plan_registry without bindingkey)
            await using (NpgsqlConnection seed = new(pgConn))
            {
                await seed.OpenAsync(ct);
                await using NpgsqlCommand ddl = new("""
                    CREATE SCHEMA IF NOT EXISTS platform;
                    CREATE TABLE platform.run_registry (
                        runid VARCHAR(128) PRIMARY KEY,
                        tenantid VARCHAR(128) NOT NULL,
                        solutionid VARCHAR(128) NOT NULL,
                        spiderid VARCHAR(128) NOT NULL,
                        spiderversion VARCHAR(128) NOT NULL,
                        datasourceid VARCHAR(128) NULL,
                        state VARCHAR(64) NOT NULL,
                        isinputsealed BOOLEAN NOT NULL DEFAULT FALSE,
                        createdby VARCHAR(128) NOT NULL,
                        createdatutc TIMESTAMP NOT NULL,
                        updatedatutc TIMESTAMP NOT NULL,
                        runtimeid VARCHAR(64) NOT NULL DEFAULT 'default',
                        sourcekind VARCHAR(64) NULL,
                        planid VARCHAR(128) NULL
                    );
                    INSERT INTO platform.run_registry
                    (runid, tenantid, solutionid, spiderid, spiderversion, state, isinputsealed, createdby, createdatutc, updatedatutc, runtimeid)
                    VALUES ('run-legacy-1', 'tenant-a', 'general', 'sp-legacy', '1.0.0', 'Succeeded', TRUE, 'admin', NOW(), NOW(), 'default');

                    CREATE TABLE platform.plan_registry (
                        planid VARCHAR(128) PRIMARY KEY,
                        tenantid VARCHAR(128) NOT NULL,
                        spiderid VARCHAR(128) NOT NULL,
                        datasourceid VARCHAR(128) NULL,
                        targetoperation VARCHAR(128) NULL,
                        createdby VARCHAR(128) NOT NULL,
                        createdatutc TIMESTAMP NOT NULL,
                        updatedatutc TIMESTAMP NOT NULL,
                        runtimeid VARCHAR(64) NOT NULL DEFAULT 'default'
                    );
                    INSERT INTO platform.plan_registry
                    (planid, tenantid, spiderid, createdby, createdatutc, updatedatutc, runtimeid)
                    VALUES ('plan-legacy-1', 'tenant-a', 'sp-legacy', 'admin', NOW(), NOW(), 'default');
                    """, seed);
                await ddl.ExecuteNonQueryAsync(ct);
            }

            using SqlSugarPlatformDbContext db = new(new PlatformDatabaseOptions { Provider = PlatformDbProvider.PostgreSql, ConnectionString = pgConn });
            SqlSugarPlatformRepository repo = new(db);
            SqlSugarEcommerceResultRepository ecomRepo = new(db);
            await repo.EnsureInitializedAsync(ct);

            // Legacy rows preserved under default runtime!
            ManagedRunBinding? legacyRun = await repo.GetRunBindingAsync("default", "run-legacy-1", ct);
            Assert.NotNull(legacyRun);
            Assert.Equal("tenant-a", legacyRun.TenantId);
            ManagedPlanBinding? legacyPlan = await repo.GetPlanBindingAsync("default", "plan-legacy-1", ct);
            Assert.NotNull(legacyPlan);
            Assert.Equal("tenant-a", legacyPlan.TenantId);

            // 2. Same RunId & PlanId across runtime-a (tenant-a) and runtime-b (tenant-b) — ZERO collision!
            DateTimeOffset now = DateTimeOffset.UtcNow;
            await repo.UpsertRunBindingAsync(new ManagedRunBinding(
                "run-1", "tenant-a", "general", "sp-a", "1.0.0", null, "Running", true, "op-a", now, now, "runtime-a"), ct);
            await repo.UpsertRunBindingAsync(new ManagedRunBinding(
                "run-1", "tenant-b", "general", "sp-b", "1.0.0", null, "Running", true, "op-b", now, now, "runtime-b"), ct);

            ManagedRunBinding? bindA = await repo.GetRunBindingAsync("runtime-a", "run-1", ct);
            ManagedRunBinding? bindB = await repo.GetRunBindingAsync("runtime-b", "run-1", ct);
            Assert.Equal("tenant-a", bindA?.TenantId);
            Assert.Equal("sp-a", bindA?.SpiderId);
            Assert.Equal("tenant-b", bindB?.TenantId);
            Assert.Equal("sp-b", bindB?.SpiderId);

            // Cross-tenant overwrite on same (runtime-a, run-1) MUST fail with 403 Forbidden!
            await Assert.ThrowsAsync<PlatformForbiddenException>(() => repo.UpsertRunBindingAsync(new ManagedRunBinding(
                "run-1", "tenant-b", "general", "sp-evil", "1.0.0", null, "Cancelled", true, "op-b", now, now, "runtime-a"), ct));

            await repo.UpsertPlanBindingAsync(new ManagedPlanBinding(
                "plan-1", "tenant-a", "sp-a", null, "op.a", "op-a", now, now, "runtime-a"), ct);
            await repo.UpsertPlanBindingAsync(new ManagedPlanBinding(
                "plan-1", "tenant-b", "sp-b", null, "op.b", "op-b", now, now, "runtime-b"), ct);

            Assert.Equal("tenant-a", (await repo.GetPlanBindingAsync("runtime-a", "plan-1", ct))?.TenantId);
            Assert.Equal("tenant-b", (await repo.GetPlanBindingAsync("runtime-b", "plan-1", ct))?.TenantId);
            await Assert.ThrowsAsync<PlatformForbiddenException>(() => repo.UpsertPlanBindingAsync(new ManagedPlanBinding(
                "plan-1", "tenant-b", "sp-evil", null, "op.evil", "op-b", now, now, "runtime-a"), ct));

            // 3. RunAndPlanManagementService enforces strict per-runtime tenant isolation!
            FakeU5Gateway gwA = new();
            gwA.RunsById["run-1"] = new RuntimeRunDto("run-1", "tenant-a", "general", "sp-a", "pkg-a", "1.0.0", "h", "Running", null, 1, 1, true, 1, 0, now, now, now, null);
            FakeU5Gateway gwB = new();
            gwB.RunsById["run-1"] = new RuntimeRunDto("run-1", "tenant-b", "general", "sp-b", "pkg-b", "1.0.0", "h", "Running", null, 1, 1, true, 1, 0, now, now, now, null);
            MultiStubGatewayProvider provider = new(new Dictionary<string, IRuntimeControlGateway>(StringComparer.Ordinal)
            {
                ["runtime-a"] = gwA,
                ["runtime-b"] = gwB,
            });
            RunAndPlanManagementService runSvc = new(repo, gwA, gatewayProvider: provider);

            using (PlatformRuntimeContext.Push("runtime-a"))
            {
                await Assert.ThrowsAsync<PlatformForbiddenException>(() => runSvc.GetRunDetailAsync(TenantBOperator, "run-1", ct));
                await Assert.ThrowsAsync<PlatformForbiddenException>(() => runSvc.ControlRunAsync(TenantBOperator, "run-1", "pause", new ControlRunRequest(), ct));
                RunDetailDto okA = await runSvc.GetRunDetailAsync(TenantAOperator, "run-1", ct);
                Assert.Equal("sp-a", okA.Run.SpiderId);
            }

            using (PlatformRuntimeContext.Push("runtime-b"))
            {
                await Assert.ThrowsAsync<PlatformForbiddenException>(() => runSvc.GetRunDetailAsync(TenantAOperator, "run-1", ct));
                RunDetailDto okB = await runSvc.GetRunDetailAsync(TenantBOperator, "run-1", ct);
                Assert.Equal("sp-b", okB.Run.SpiderId);
            }

            // 4. Concurrent duplicate webhook inbox on PG16: atomic ON CONFLICT DO NOTHING (zero 25P02!),
            //    AND same eventId on runtime-b is NOT collided with runtime-a!
            const string whSecret = "u5-webhook-secret-key-at-least-32-chars!!";
            AlertAndWebhookIngestionService whSvc = new(repo, ecomRepo, gwA, whSecret, gatewayProvider: provider);
            byte[] payloadA = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
            {
                runId = "run-1",
                tenantId = "tenant-a",
                spiderId = "sp-a",
                state = "Running",
            }));
            string tsMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
            string sigA = PlatformTestHarness.ComputeHmacHex(whSecret, tsMs, "evt-dup-1", payloadA);

            WebhookIngestionResult[] raceA;
            using (PlatformRuntimeContext.Push("runtime-a"))
            {
                Task<WebhookIngestionResult>[] whTasks = Enumerable.Range(0, 6)
                    .Select(_ => whSvc.IngestSignedWebhookAsync("evt-dup-1", "RunStateChanged", tsMs, sigA, payloadA, ct))
                    .ToArray();
                raceA = await Task.WhenAll(whTasks);
            }

            Assert.Equal(1, raceA.Count(static r => !r.Deduplicated));
            Assert.Equal(5, raceA.Count(static r => r.Deduplicated));

            // Same eventId on runtime-b MUST be accepted as a new event (not dropped as runtime-a duplicate)!
            byte[] payloadB = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
            {
                runId = "run-1",
                tenantId = "tenant-b",
                spiderId = "sp-b",
                state = "Running",
            }));
            string sigB = PlatformTestHarness.ComputeHmacHex(whSecret, tsMs, "evt-dup-1", payloadB);
            using (PlatformRuntimeContext.Push("runtime-b"))
            {
                WebhookIngestionResult resB = await whSvc.IngestSignedWebhookAsync("evt-dup-1", "RunStateChanged", tsMs, sigB, payloadB, ct);
                Assert.False(resB.Deduplicated);
            }
        }
        finally
        {
            await PlatformTestHarness.DropEphemeralPgDatabaseAsync(dbName);
        }
    }

    // ── [P1-1] Cluster Topology Cross-Tenant Isolation ──

    [Fact]
    public async Task P1_1_ClusterTopology_IsolatesTenantOperator_ActivitiesNodesAndEdges()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string tempDir = Path.Combine(Path.GetTempPath(), $"maguire-u5-p11-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string connStr = $"Data Source={Path.Combine(tempDir, "platform.db")};Cache=Shared";

        try
        {
            using SqlSugarPlatformDbContext db = new(new PlatformDatabaseOptions { Provider = PlatformDbProvider.Sqlite, ConnectionString = connStr });
            SqlSugarPlatformRepository repo = new(db);
            await repo.EnsureInitializedAsync(ct);

            DateTimeOffset now = DateTimeOffset.UtcNow;
            await repo.UpsertSpiderArtifactAsync(
                new SpiderArtifactRegistration("art-a", "tenant-a", "pkg-a", "1.0.0", "sha256:a", "spider-a", "/tmp/a.spider", "Active", true, 1, "op-a", now, now, "default", ["spider-a"]),
                ct);
            await repo.UpsertSpiderArtifactAsync(
                new SpiderArtifactRegistration("art-b", "tenant-b", "pkg-b", "1.0.0", "sha256:b", "spider-b", "/tmp/b.spider", "Active", true, 1, "op-b", now, now, "default", ["spider-b"]),
                ct);

            FakeU5Gateway gw = new()
            {
                Workers =
                [
                    new RuntimeWorkerSummaryDto("worker-1", 1, "az-1", "Active", now, 10),
                ],
                WorkerActivitiesById =
                {
                    ["worker-1"] = new RuntimeWorkerActivityResponseDto(
                        WorkerId: "worker-1",
                        Incarnation: 1,
                        State: "Active",
                        IsStale: false,
                        LastSeenUtc: now,
                        TelemetryUpdatedAtUtc: now,
                        TelemetrySequence: 10,
                        Coverage: "complete",
                        TotalLeasedPending: 5,
                        TotalExecuting: 7,
                        ActiveBrowserSessions: 3,
                        ActiveDownloads: 2,
                        Activities:
                        [
                            new RuntimeWorkerActivityRowDto("run-a", "tenant-a", "spider-a", "1.0.0", "Http", 2, 3, 1, 1, now),
                            new RuntimeWorkerActivityRowDto("run-b", "tenant-b", "spider-b", "1.0.0", "Browser", 3, 4, 2, 1, now),
                        ],
                        Plugins:
                        [
                            new RuntimeWorkerPluginStatusDto("pkg-a", "1.0.0", "sha256:a", ["spider-a"], "Loaded", null, now),
                            new RuntimeWorkerPluginStatusDto("pkg-b", "1.0.0", "sha256:b", ["spider-b"], "LoadFailed", "tenant-b secret err", now),
                        ],
                        ProcessSample: null,
                        VolumeSample: null,
                        HardwareSample: null),
                },
            };
            MultiStubGatewayProvider provider = new(new Dictionary<string, IRuntimeControlGateway>(StringComparer.Ordinal) { ["default"] = gw });
            ClusterObservabilityService svc = new(repo, gw, provider);

            // TenantAOperator MUST ONLY see tenant-a's runs, spiders, counts, AND loaded plugins across topology, worker activity, AND resources snapshot!
            ClusterTopologyResponseDto topoA = await svc.GetClusterTopologyAsync(TenantAOperator, ct: ct);
            Assert.Contains(topoA.NodesList, static n => n.Id == "run:run-a");
            Assert.Contains(topoA.NodesList, static n => n.Id == "spider:spider-a");
            Assert.DoesNotContain(topoA.NodesList, static n => n.Id == "run:run-b" || n.Id == "spider:spider-b");
            Assert.DoesNotContain(topoA.EdgesList, static e => e.From.Contains("run-b", StringComparison.Ordinal) || e.To.Contains("run-b", StringComparison.Ordinal));
            Assert.Single(topoA.WorkerActivities);
            Assert.Single(topoA.WorkerActivities[0].Activities);
            Assert.Equal("tenant-a", topoA.WorkerActivities[0].Activities[0].TenantId);
            Assert.Equal(2, topoA.WorkerActivities[0].TotalLeasedPending);
            Assert.Equal(3, topoA.WorkerActivities[0].TotalExecuting);
            Assert.Single(topoA.WorkerActivities[0].Plugins);
            Assert.Equal("pkg-a", topoA.WorkerActivities[0].Plugins[0].PackageId);

            RuntimeWorkerActivityResponseDto workerActA = await svc.GetWorkerActivityAsync(TenantAOperator, "worker-1", ct: ct);
            Assert.Single(workerActA.Activities);
            Assert.Single(workerActA.Plugins);
            Assert.Equal("pkg-a", workerActA.Plugins[0].PackageId);

            ResourcesSnapshotResponseDto resSnapA = await svc.GetResourcesSnapshotAsync(TenantAOperator, ct: ct);
            Assert.Single(resSnapA.WorkerActivities);
            Assert.Single(resSnapA.WorkerActivities[0].Plugins);
            Assert.Equal("pkg-a", resSnapA.WorkerActivities[0].Plugins[0].PackageId);

            // PlatformAdmin sees BOTH tenants' activities AND plugins!
            ClusterTopologyResponseDto topoAdmin = await svc.GetClusterTopologyAsync(Admin, ct: ct);
            Assert.Contains(topoAdmin.NodesList, static n => n.Id == "run:run-a");
            Assert.Contains(topoAdmin.NodesList, static n => n.Id == "run:run-b");
            Assert.Equal(2, topoAdmin.WorkerActivities[0].Activities.Count);
            Assert.Equal(2, topoAdmin.WorkerActivities[0].Plugins.Count);
        }
        finally
        {
            PlatformTestHarness.DeleteDirectoryWithSqliteCleanup(tempDir);
        }
    }

    // ── [P1-2, P1-3, P2 HTTP] OpenAPI Enumeration Lock, Live Token Revocation/Role Change, Monitoring Persistence, CSV RBAC Before Headers, /runs Time Filter ──

    [Fact]
    public async Task P1_2_P1_3_P2_HttpSecurity_LiveAuth_OpenApiAuth_CsvRbac_AndMonitoringPersistence()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string dbName = $"maguire_u5_http_{Guid.NewGuid():N}"[..32];
        string pgConn = await PlatformTestHarness.CreateEphemeralPgDatabaseAsync(dbName, ct);
        (_, string platformApiDll) = PlatformTestHarness.LocatePlatformApiBinary();
        int platPort = PlatformTestHarness.AllocateFreeLoopbackPort();
        int deadHostPort = PlatformTestHarness.AllocateFreeLoopbackPort();

        string seedUsers = JsonSerializer.Serialize(new[]
        {
            new { username = "admin", displayName = "Platform Admin", password = "AdminPass#1234", role = "PlatformAdmin", tenantId = "default" },
        });

        PlatformTestHarness.ProcessHandle? proc = null;
        try
        {
            proc = await PlatformTestHarness.StartPlatformApiProcessAsync(
                platformApiDll,
                pgConn,
                runtimeBaseUrl: $"http://127.0.0.1:{deadHostPort}",
                runtimeApiKey: "test-host-key",
                tokenSigningSecret: "u5-http-auth-secret-minimum-32-chars!!",
                webhookSecret: "u5-http-webhook-secret-minimum-32-chars!",
                seedUsersJson: seedUsers,
                ct: ct,
                fixedPort: platPort,
                ecommerceEnabled: true);

            using HttpClient anon = new() { BaseAddress = new Uri(proc.HttpUrl) };
            using HttpClient admin = new() { BaseAddress = new Uri(proc.HttpUrl) };
            string adminToken = await PlatformTestHarness.LoginAsync(admin, "admin", "AdminPass#1234", ct);
            admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);

            // Seed client + two apps (tenant-a & tenant-b) + keys + grants
            (await admin.PostAsJsonAsync("/api/platform/v1/clients", new { clientId = "cli-u5", name = "U5 Client", tenantId = "tenant-a" }, ct)).EnsureSuccessStatusCode();
            (await admin.PostAsJsonAsync("/api/platform/v1/apps", new { appId = "app-u5-a", clientId = "cli-u5", name = "App U5 A", tenantId = "tenant-a" }, ct)).EnsureSuccessStatusCode();
            (await admin.PostAsJsonAsync("/api/platform/v1/apps", new { appId = "app-u5-b", clientId = "cli-u5", name = "App U5 B", tenantId = "tenant-b" }, ct)).EnsureSuccessStatusCode();
            (await admin.PutAsJsonAsync("/api/platform/v1/apps/app-u5-a/grants", new
            {
                grants = new[]
                {
                    new { endpointId = "data.catalog.items", version = "v1", enabled = true, rateLimitPerMinute = 60, dailyQuota = 10, monthlyQuota = 100, timeZoneId = "UTC", billOnFailure = false },
                },
            }, ct)).EnsureSuccessStatusCode();

            HttpResponseMessage keyAResp = await admin.PostAsJsonAsync("/api/platform/v1/apps/app-u5-a/keys", new { label = "k-a" }, ct);
            keyAResp.EnsureSuccessStatusCode();
            string keyA = JsonDocument.Parse(await keyAResp.Content.ReadAsStringAsync(ct)).RootElement.GetProperty("plainSecretOnce").GetString()!;

            HttpResponseMessage keyBResp = await admin.PostAsJsonAsync("/api/platform/v1/apps/app-u5-b/keys", new { label = "k-b" }, ct);
            keyBResp.EnsureSuccessStatusCode();
            string keyB = JsonDocument.Parse(await keyBResp.Content.ReadAsStringAsync(ct)).RootElement.GetProperty("plainSecretOnce").GetString()!;

            // Create live test user (initially PlatformAdmin in tenant-a) and another TenantOperator in tenant-b
            HttpResponseMessage userAResp = await admin.PostAsJsonAsync("/api/platform/v1/users", new
            {
                username = "u5-live-user",
                displayName = "Live User",
                password = "LiveUser#1234",
                role = "PlatformAdmin",
                tenantId = "tenant-a",
            }, ct);
            userAResp.EnsureSuccessStatusCode();
            string liveUserId = JsonDocument.Parse(await userAResp.Content.ReadAsStringAsync(ct)).RootElement.GetProperty("userId").GetString()!;

            (await admin.PostAsJsonAsync("/api/platform/v1/users", new
            {
                username = "u5-op-b",
                displayName = "Tenant B Op",
                password = "OpBPass#1234",
                role = "TenantOperator",
                tenantId = "tenant-b",
            }, ct)).EnsureSuccessStatusCode();

            using HttpClient liveClient = new() { BaseAddress = new Uri(proc.HttpUrl) };
            string liveToken = await PlatformTestHarness.LoginAsync(liveClient, "u5-live-user", "LiveUser#1234", ct);
            liveClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", liveToken);

            using HttpClient opBClient = new() { BaseAddress = new Uri(proc.HttpUrl) };
            string opBToken = await PlatformTestHarness.LoginAsync(opBClient, "u5-op-b", "OpBPass#1234", ct);
            opBClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", opBToken);

            // ── [P1-2] OpenAPI app enumeration protection ──
            Assert.Equal(HttpStatusCode.OK, (await anon.GetAsync("/openapi/customer-data-v1.json", ct)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync("/openapi/customer-data-v1.json?appId=app-u5-a", ct)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync("/openapi/customer-data-v1.json?appId=nonexistent-app", ct)).StatusCode);

            // Wrong app key -> 403
            using (HttpRequestMessage wrongKeyReq = new(HttpMethod.Get, "/openapi/customer-data-v1.json?appId=app-u5-a"))
            {
                wrongKeyReq.Headers.TryAddWithoutValidation("X-Maguire-Data-Key", keyB);
                Assert.Equal(HttpStatusCode.Forbidden, (await anon.SendAsync(wrongKeyReq, ct)).StatusCode);
            }

            // TenantOperator uniformly gets 403 Forbidden (matching P11 UsersManage RBAC — zero 403 vs 404 enumeration oracle!)
            Assert.Equal(HttpStatusCode.Forbidden, (await opBClient.GetAsync("/openapi/customer-data-v1.json?appId=app-u5-a", ct)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await opBClient.GetAsync("/openapi/customer-data-v1.json?appId=app-u5-b", ct)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await opBClient.GetAsync("/openapi/customer-data-v1.json?appId=nonexistent-app-xyz", ct)).StatusCode);

            // Matching customer key -> 200 with app-scoped grants
            using (HttpRequestMessage okKeyReq = new(HttpMethod.Get, "/openapi/customer-data-v1.json?appId=app-u5-a"))
            {
                okKeyReq.Headers.TryAddWithoutValidation("X-Maguire-Data-Key", keyA);
                HttpResponseMessage okResp = await anon.SendAsync(okKeyReq, ct);
                Assert.Equal(HttpStatusCode.OK, okResp.StatusCode);
                string doc = await okResp.Content.ReadAsStringAsync(ct);
                Assert.Contains("/api/data/v1/catalog/items", doc, StringComparison.Ordinal);
                Assert.DoesNotContain("/api/data/v1/jobs", doc, StringComparison.Ordinal);
            }

            // Authorized PlatformAdmin Bearer -> 200
            Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/openapi/customer-data-v1.json?appId=app-u5-a", ct)).StatusCode);
            // Scalar UI remains functional
            Assert.Equal(HttpStatusCode.OK, (await anon.GetAsync("/scalar/customer", ct)).StatusCode);

            // ── [P1-3] Live Bearer token verification on role demotion & deactivation ──
            Assert.Equal(HttpStatusCode.OK, (await liveClient.GetAsync("/api/platform/v1/users", ct)).StatusCode);

            // Demote live user from PlatformAdmin -> BusinessAnalyst; SAME token MUST lose admin & operator access IMMEDIATELY!
            (await admin.PatchAsJsonAsync($"/api/platform/v1/users/{liveUserId}", new { role = "BusinessAnalyst" }, ct)).EnsureSuccessStatusCode();
            Assert.Equal(HttpStatusCode.Forbidden, (await liveClient.GetAsync("/api/platform/v1/users", ct)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await liveClient.GetAsync("/api/platform/v1/runs", ct)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await liveClient.GetAsync("/openapi/customer-data-v1.json?appId=app-u5-a", ct)).StatusCode);
            // BusinessAnalyst still retains results:read on its own tenant
            Assert.Equal(HttpStatusCode.OK, (await liveClient.GetAsync("/api/platform/v1/ecommerce/products", ct)).StatusCode);

            // ── [P2] CSV Export RBAC BEFORE writing 200/text/csv/Content-Disposition headers ──
            HttpResponseMessage csvForbidden = await liveClient.GetAsync("/api/platform/v1/ecommerce/products/export?tenantId=tenant-b&format=csv", ct);
            Assert.Equal(HttpStatusCode.Forbidden, csvForbidden.StatusCode);
            Assert.DoesNotContain("text/csv", csvForbidden.Content.Headers.ContentType?.MediaType ?? string.Empty, StringComparison.OrdinalIgnoreCase);
            Assert.Null(csvForbidden.Content.Headers.ContentDisposition);

            // Deactivate live user; SAME token MUST immediately return 401 on EVERY endpoint!
            (await admin.PatchAsJsonAsync($"/api/platform/v1/users/{liveUserId}", new { isActive = false }, ct)).EnsureSuccessStatusCode();
            Assert.Equal(HttpStatusCode.Unauthorized, (await liveClient.GetAsync("/api/platform/v1/auth/me", ct)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await liveClient.GetAsync("/api/platform/v1/ecommerce/products", ct)).StatusCode);

            // ── [P2] Monitoring settings persisted to PostgreSQL across service restart ──
            HttpResponseMessage monPatchResp = await admin.PatchAsJsonAsync("/api/platform/v1/settings/monitoring", new
            {
                metricSamplingEnabled = false,
                samplingIntervalSeconds = 120,
                metricRetentionDays = 45,
                shortCacheTtlSeconds = 7,
            }, ct);
            monPatchResp.EnsureSuccessStatusCode();

            using (SqlSugarPlatformDbContext verifyDb = new(new PlatformDatabaseOptions { Provider = PlatformDbProvider.PostgreSql, ConnectionString = pgConn }))
            {
                SqlSugarPlatformRepository verifyRepo = new(verifyDb);
                MonitoringSettingsRecord? persisted = await verifyRepo.GetMonitoringSettingsAsync(ct);
                Assert.NotNull(persisted);
                Assert.False(persisted.MetricSamplingEnabled);
                Assert.Equal(120, persisted.SamplingIntervalSeconds);
                Assert.Equal(45, persisted.MetricRetentionDays);
                Assert.Equal(7, persisted.ShortCacheTtlSeconds);
            }
        }
        finally
        {
            if (proc is not null)
            {
                await proc.DisposeAsync();
            }

            await PlatformTestHarness.DropEphemeralPgDatabaseAsync(dbName);
        }
    }

    // ── [P1-4] AllowedTenants, Degraded Billing Contract, Concurrent Async Idempotency, SigningSecret Scrubbing & Vault SecretRef ──

    [Fact]
    public async Task P1_4_CustomerOpenApi_AllowedTenants_DegradedBilling_AsyncIdempotency_AndSecretScrubbing()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string tempDir = Path.Combine(Path.GetTempPath(), $"maguire-u5-p14-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string connStr = $"Data Source={Path.Combine(tempDir, "platform.db")};Cache=Shared";

        try
        {
            using SqlSugarPlatformDbContext db = new(new PlatformDatabaseOptions { Provider = PlatformDbProvider.Sqlite, ConnectionString = connStr });
            SqlSugarPlatformRepository platRepo = new(db);
            SqlSugarOpenApiRepository openRepo = new(db);
            await platRepo.EnsureInitializedAsync(ct);

            AesGcmDataSourceSecretService secretSvc = new("u5-vault-master-key-at-least-32-chars!!");
            FakeU5Gateway gw = new() { CreateRunDelayMs = 80 };
            MultiStubGatewayProvider provider = new(new Dictionary<string, IRuntimeControlGateway>(StringComparer.Ordinal) { ["default"] = gw });
            DateTimeOffset now = DateTimeOffset.UtcNow;

            // Register active DataSource with encrypted vault secret and a spider artifact for tenant-a
            string encrypted = secretSvc.ProtectSecret("super-secret-hmac-value");
            await platRepo.UpsertDataSourceAsync(
                new AuthorizedDataSource(
                    "ds-u5-a", "tenant-a", "Source A", ["api.example.test"], 4, 10, "ok", 1, true, now, now,
                    SecretRef: "ds-u5-a-ref", HasSigningSecret: true),
                encrypted,
                ct);
            await platRepo.UpsertSpiderArtifactAsync(
                new SpiderArtifactRegistration("art-u5", "tenant-a", "pkg-u5", "1.0.0", "sha256:u5", "sp.u5", "/tmp/pkg-u5.spider", "Active", true, 1, "admin", now, now, "default", ["sp.u5"]),
                ct);

            CustomerOpenApiService svc = new(openRepo, platRepo, provider, secretService: secretSvc);
            await svc.CreateClientAsync(Admin, new CreateApiClientRequest("Client U5", "cli-p14", TenantId: "tenant-a"), ct);
            await svc.CreateAppAsync(Admin, new CreateApiAppRequest("cli-p14", "App P14", AppId: "app-p14", TenantId: "tenant-a"), ct);
            CreatedApiKeyResultDto keyRes = await svc.CreateKeyAsync(Admin, "app-p14", new CreateApiKeyRequest("primary"), ct);
            CustomerAuthContext caller = await svc.AuthenticateCustomerKeyAsync(keyRes.PlainSecretOnce, ct);

            // 1. AllowedTenants enforcement (grant allows ONLY tenant-other, caller is tenant-a -> 403!)
            await svc.PutAppGrantsAsync(Admin, "app-p14", new PutApiGrantsRequest(
            [
                new ApiGrantDto(OpenApiEndpointCatalog.CatalogItemsEndpointId, "v1", true, 60, 10, 100, AllowedTenants: ["tenant-other"], TimeZoneId: "UTC", BillOnFailure: false),
                new ApiGrantDto(OpenApiEndpointCatalog.RealtimeExtractEndpointId, "v1", true, 60, 1, 100, AllowedTenants: ["tenant-a"], TimeZoneId: "UTC", BillOnFailure: false),
                new ApiGrantDto(OpenApiEndpointCatalog.AsyncJobsEndpointId, "v1", true, 60, 10, 100, AllowedTenants: ["tenant-a"], TimeZoneId: "UTC", BillOnFailure: false),
            ]), ct);

            await Assert.ThrowsAsync<PlatformForbiddenException>(() => svc.ExecuteStoredCatalogQueryAsync(caller, null, 10, ct));

            // 2. Non-success realtime statuses (Degraded, TimedOut, CompletedWithErrors) MUST throw 503 AND refund quota when BillOnFailure == false!
            gw.ThrowOnGetSpiderOperations = true;
            byte[] rtBody = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { query = "widgets" }));
            await Assert.ThrowsAsync<PlatformServiceUnavailableException>(() => svc.ExecuteRealtimeExtractAsync(caller, rtBody, null, ct));

            gw.ThrowOnGetSpiderOperations = false;
            gw.NextInvokeState = "TimedOut";
            await Assert.ThrowsAsync<PlatformServiceUnavailableException>(() => svc.ExecuteRealtimeExtractAsync(caller, rtBody, null, ct));

            gw.NextInvokeState = "CompletedWithErrors";
            await Assert.ThrowsAsync<PlatformServiceUnavailableException>(() => svc.ExecuteRealtimeExtractAsync(caller, rtBody, null, ct));

            // Quota (dailyQuota = 1) MUST have been refunded across all 3 non-success outcomes — so concurrent idempotent healthy calls invoke spider strictly ONCE!
            gw.NextInvokeState = "Succeeded";
            gw.InvokeSpiderDelayMs = 60;
            byte[] rtSingleStepBody = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { query = "widgets", includeEnrichment = false }));
            int invokesBeforeRace = gw.InvokeSpiderCallCount;
            Task<RealtimeExtractResponseDto>[] concurrentRt = Enumerable.Range(0, 5)
                .Select(_ => svc.ExecuteRealtimeExtractAsync(caller, rtSingleStepBody, "rt-idem-race-1", ct))
                .ToArray();
            RealtimeExtractResponseDto[] rtResponses = await Task.WhenAll(concurrentRt);
            Assert.Equal(1, gw.InvokeSpiderCallCount - invokesBeforeRace);
            Assert.All(rtResponses, r => Assert.Equal(rtResponses[0].InvocationId, r.InvocationId));
            Assert.Equal("Completed", rtResponses[0].Status);
            gw.InvokeSpiderDelayMs = 0;

            // Missing active DataSource MUST also return Degraded -> 503 with quota refunded when BillOnFailure == false!
            await svc.CreateAppAsync(Admin, new CreateApiAppRequest("cli-p14", "App NoDS", AppId: "app-no-ds", TenantId: "tenant-no-ds"), ct);
            await svc.PutAppGrantsAsync(Admin, "app-no-ds", new PutApiGrantsRequest(
            [
                new ApiGrantDto(OpenApiEndpointCatalog.RealtimeExtractEndpointId, "v1", true, 60, 1, 100, AllowedTenants: ["tenant-no-ds"], TimeZoneId: "UTC", BillOnFailure: false),
            ]), ct);
            CreatedApiKeyResultDto noDsKey = await svc.CreateKeyAsync(Admin, "app-no-ds", new CreateApiKeyRequest("k-nods"), ct);
            CustomerAuthContext noDsCaller = await svc.AuthenticateCustomerKeyAsync(noDsKey.PlainSecretOnce, ct);
            await Assert.ThrowsAsync<PlatformServiceUnavailableException>(() => svc.ExecuteRealtimeExtractAsync(noDsCaller, rtBody, null, ct));
            await using (SqliteConnection noDsVerify = new(connStr))
            {
                await noDsVerify.OpenAsync(ct);
                long noDsUsed = await ExecuteSqliteInt64Async(
                    noDsVerify,
                    $"SELECT COALESCE(SUM(usedcount), 0) FROM platform_api_quota_usage WHERE appid = 'app-no-ds' AND endpointid = '{OpenApiEndpointCatalog.RealtimeExtractEndpointId}';",
                    ct);
                Assert.Equal(0L, noDsUsed);
            }

            // Now test BillOnFailure == true: Degraded invoke throws 503 AND keeps quota charged!
            await svc.PutAppGrantsAsync(Admin, "app-p14", new PutApiGrantsRequest(
            [
                new ApiGrantDto(OpenApiEndpointCatalog.RealtimeExtractEndpointId, "v1", true, 60, 2, 100, AllowedTenants: ["tenant-a"], TimeZoneId: "UTC", BillOnFailure: true),
                new ApiGrantDto(OpenApiEndpointCatalog.AsyncJobsEndpointId, "v1", true, 60, 10, 100, AllowedTenants: ["tenant-a"], TimeZoneId: "UTC", BillOnFailure: false),
            ]), ct);
            gw.ThrowOnGetSpiderOperations = true;
            await Assert.ThrowsAsync<PlatformServiceUnavailableException>(() => svc.ExecuteRealtimeExtractAsync(caller, rtBody, null, ct));
            // dailyQuota was 2 (1 used by okRt + 1 charged on Degraded failure because BillOnFailure=true) -> next call MUST hit 429!
            gw.ThrowOnGetSpiderOperations = false;
            await Assert.ThrowsAsync<PlatformRateLimitedException>(() => svc.ExecuteRealtimeExtractAsync(caller, rtBody, null, ct));

            // 3. Plaintext signingSecret (400) and caller secretRef (403) MUST be rejected on SubmitAsyncJobAsync!
            byte[] leakSecretBody = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { dataset = "orders", parameters = new { signingSecret = "plaintext-leak" } }));
            await Assert.ThrowsAsync<PlatformValidationException>(() => svc.SubmitAsyncJobAsync(caller, leakSecretBody, null, ct));

            byte[] spoofRefBody = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { dataset = "orders", parameters = new { secretRef = "other-tenant-ref" } }));
            await Assert.ThrowsAsync<PlatformForbiddenException>(() => svc.SubmitAsyncJobAsync(caller, spoofRefBody, null, ct));

            // 4. Concurrent identical Idempotency-Key async jobs MUST launch strictly 1 Run, bill 1 quota,
            //    push vault secret via PutTenantSecretAsync, and inject canonical secretRef!
            byte[] validJobBody = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { dataset = "orders", referenceCode = "ref-idem-1" }));
            Task<AsyncJobAcceptedResponseDto>[] concurrentJobs = Enumerable.Range(0, 5)
                .Select(_ => svc.SubmitAsyncJobAsync(caller, validJobBody, "async-idem-race-1", ct))
                .ToArray();
            AsyncJobAcceptedResponseDto[] jobResponses = await Task.WhenAll(concurrentJobs);

            Assert.Equal(1, gw.CreateRunCallCount);
            Assert.All(jobResponses, r => Assert.Equal(jobResponses[0].RequestId, r.RequestId));
            Assert.Contains(gw.PushedSecrets, static s => s.TenantId == "tenant-a" && s.SecretRef == "ds-u5-a-ref" && s.SecretValue == "super-secret-hmac-value");
            Assert.NotNull(gw.LastCreatedTasks);
            JsonElement submittedInput = Assert.NotNull(gw.LastCreatedTasks[0].Input);
            Assert.Equal("ds-u5-a-ref", submittedInput.GetProperty("secretRef").GetString());
            Assert.False(submittedInput.TryGetProperty("signingSecret", out _));

            // Confirm strictly 1 quota unit was billed for all 5 concurrent idempotent calls!
            await using SqliteConnection verifyConn = new(connStr);
            await verifyConn.OpenAsync(ct);
            long asyncUsed = await ExecuteSqliteInt64Async(
                verifyConn,
                $"SELECT usedcount FROM platform_api_quota_usage WHERE appid = 'app-p14' AND endpointid = '{OpenApiEndpointCatalog.AsyncJobsEndpointId}' AND periodkind = 'Day';",
                ct);
            Assert.Equal(1L, asyncUsed);

            // 5. Post-CreateRun failure in SubmitAsyncJobAsync MUST NOT refund quota or delete the idempotency fence!
            ThrowOnUpsertRunBindingRepositoryWrapper failingPlatRepo = new(platRepo);
            CustomerOpenApiService postFailSvc = new(openRepo, failingPlatRepo, provider, secretService: secretSvc);
            int runsBefore = gw.CreateRunCallCount;
            byte[] postFailBody = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { dataset = "orders", referenceCode = "ref-post-fail" }));
            await Assert.ThrowsAsync<InvalidOperationException>(() => postFailSvc.SubmitAsyncJobAsync(caller, postFailBody, "async-idem-postfail", ct));
            Assert.Equal(runsBefore + 1, gw.CreateRunCallCount);

            // Quota MUST remain billed (1 -> 2, NOT refunded back to 1!)
            long asyncUsedAfterPostFail = await ExecuteSqliteInt64Async(
                verifyConn,
                $"SELECT usedcount FROM platform_api_quota_usage WHERE appid = 'app-p14' AND endpointid = '{OpenApiEndpointCatalog.AsyncJobsEndpointId}' AND periodkind = 'Day';",
                ct);
            Assert.Equal(2L, asyncUsedAfterPostFail);

            // Pending idempotency fence MUST remain in place so retrying does NOT launch a second duplicate Run!
            ApiIdempotencyRecord? preservedFence = await openRepo.GetIdempotencyAsync(
                ApiIdempotencyRecord.BuildKey("app-p14", OpenApiEndpointCatalog.AsyncJobsEndpointId, "async-idem-postfail"),
                ct);
            Assert.NotNull(preservedFence);
        }
        finally
        {
            PlatformTestHarness.DeleteDirectoryWithSqliteCleanup(tempDir);
        }
    }

    // ── [P2] Keyset Pagination (SQLite & PG16), Batch Replay >200 Dead Tasks, Failed Upload Cleanup, /runs Time Filter ──

    [Fact]
    public async Task P2_KeysetCallLogs_BatchReplayBeyond200_RunTimeFilter_AndArtifactCleanup()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string tempDir = Path.Combine(Path.GetTempPath(), $"maguire-u5-p2-{Guid.NewGuid():N}");
        string sharedPkgDir = Path.Combine(tempDir, "shared-pkgs");
        Directory.CreateDirectory(sharedPkgDir);
        string connStr = $"Data Source={Path.Combine(tempDir, "platform.db")};Cache=Shared";

        try
        {
            using SqlSugarPlatformDbContext db = new(new PlatformDatabaseOptions { Provider = PlatformDbProvider.Sqlite, ConnectionString = connStr });
            SqlSugarPlatformRepository platRepo = new(db);
            SqlSugarOpenApiRepository openRepo = new(db);
            await platRepo.EnsureInitializedAsync(ct);

            // 1. Keyset cursor pagination on identical timestamps + mid-pagination insert stability
            DateTimeOffset t0 = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
            for (int i = 0; i < 7; i++)
            {
                DateTimeOffset ts = i is >= 2 and <= 4 ? t0.AddSeconds(3) : t0.AddSeconds(i);
                await openRepo.InsertCallLogAsync(new ApiCallLog(
                    CallLogId: $"log_{i:D2}",
                    RequestId: $"req_{i:D2}",
                    ClientId: "cli-ks",
                    AppId: "app-ks",
                    KeyId: "key-ks",
                    RuntimeId: "default",
                    TenantId: "tenant-a",
                    EndpointId: "data.catalog.items",
                    EndpointVersion: "v1",
                    HttpStatus: 200,
                    BusinessStatus: "Succeeded",
                    DurationMs: 5,
                    OccurredAtUtc: ts), ct);
            }

            List<string> pagedIds = [];
            string? cursor = null;
            int pageNum = 0;
            while (true)
            {
                var (items, nextCursor, hasMore) = await openRepo.QueryCallLogsAsync(
                    appId: "app-ks", cursor: cursor, limit: 2, ct: ct);
                pagedIds.AddRange(items.Select(static x => x.CallLogId));
                if (pageNum == 0)
                {
                    Assert.NotNull(nextCursor);
                    string decodedCursor = Encoding.UTF8.GetString(Convert.FromBase64String(nextCursor));
                    Assert.StartsWith("ks:", decodedCursor, StringComparison.Ordinal);
                    // Insert a brand-new newer record mid-pagination; keyset cursor MUST NOT duplicate already-seen rows!
                    await openRepo.InsertCallLogAsync(new ApiCallLog(
                        "log_99", "req_99", "cli-ks", "app-ks", "key-ks", "default", "tenant-a",
                        "data.catalog.items", "v1", 200, "Succeeded", 5, t0.AddSeconds(60)), ct);
                }

                pageNum++;
                if (!hasMore || string.IsNullOrWhiteSpace(nextCursor))
                {
                    break;
                }

                cursor = nextCursor;
            }

            Assert.Equal(7, pagedIds.Count);
            Assert.Equal(7, pagedIds.Distinct(StringComparer.Ordinal).Count());
            Assert.DoesNotContain("log_99", pagedIds);

            // 2. Batch replay finds Dead tasks beyond page 1 (>200 tasks)!
            DateTimeOffset now = DateTimeOffset.UtcNow;
            await platRepo.UpsertRunBindingAsync(new ManagedRunBinding(
                "run-big", "tenant-a", "general", "sp-big", "1.0.0", null, "Running", true, "op-a", now, now, "default"), ct);
            FakeU5Gateway gw = new()
            {
                DeadTaskCountForRunBig = 250,
                RunsById =
                {
                    ["run-big"] = new RuntimeRunDto("run-big", "tenant-a", "general", "sp-big", "pkg", "1.0.0", "h", "Running", null, 1, 1, true, 250, 0, now, now, now, null),
                },
            };
            MultiStubGatewayProvider provider = new(new Dictionary<string, IRuntimeControlGateway>(StringComparer.Ordinal) { ["default"] = gw });
            RunAndPlanManagementService runSvc = new(platRepo, gw, gatewayProvider: provider);

            BatchReplayResponseDto replayRes = await runSvc.BatchReplayFailuresAsync(
                TenantAOperator,
                new BatchReplayRequest(["task-0235"], PreviewOnly: false, Reason: "replay page 2 dead task"),
                ct);
            Assert.Equal(1, replayRes.SucceededCount);
            Assert.Contains("task-0235", gw.ReplayedTaskIds);

            // 3. QueryManagedRunsAsync honors fromUtc/toUtc + timeField!
            await platRepo.UpsertRunBindingAsync(new ManagedRunBinding(
                "run-old", "tenant-a", "general", "sp-big", "1.0.0", null, "Succeeded", true, "op-a", t0.AddHours(-5), t0.AddHours(-4), "default"), ct);
            await platRepo.UpsertRunBindingAsync(new ManagedRunBinding(
                "run-new", "tenant-a", "general", "sp-big", "1.0.0", null, "Succeeded", true, "op-a", t0.AddMinutes(-5), t0.AddMinutes(-1), "default"), ct);
            RunsCatalogResponseDto filteredRuns = await runSvc.QueryManagedRunsAsync(
                TenantAOperator,
                createdFromUtc: t0.AddHours(-1),
                createdToUtc: t0.AddHours(1),
                timeField: "createdAtUtc",
                ct: ct);
            Assert.Contains(filteredRuns.Items, static r => (r.Binding?.RunId ?? r.Run?.RunId) == "run-new");
            Assert.DoesNotContain(filteredRuns.Items, static r => (r.Binding?.RunId ?? r.Run?.RunId) == "run-old");

            // 4. Failed SpiderArtifactService.UploadPackageAsync cleans up temp archive in sharedPackagesDirectory!
            gw.ThrowOnInstallSpider = true;
            SpiderArtifactService artifactSvc = new(platRepo, gw, provider, sharedPackagesDirectory: sharedPkgDir);
            byte[] spiderZip = BuildMinimalValidSpiderZip("pkg.cleanup", "1.0.0", "sp.cleanup");
            await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            {
                await using MemoryStream ms = new(spiderZip);
                await artifactSvc.UploadPackageAsync(Admin, ms, "cleanup.spider", "tenant-a", activate: false, activationMode: null, ct: ct);
            });
            Assert.Empty(Directory.GetFiles(sharedPkgDir));
        }
        finally
        {
            PlatformTestHarness.DeleteDirectoryWithSqliteCleanup(tempDir);
        }
    }

    // ── [U5-F02] SQLite Legacy Schema Transactional Upgrade to BindingKey ──

    [Fact]
    public async Task U5_F02_SqliteLegacySchemaUpgrade_PreservesRows_AndIsolatesDualRuntime()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string tempDir = Path.Combine(Path.GetTempPath(), $"maguire-u5-f02-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string connStr = $"Data Source={Path.Combine(tempDir, "platform.db")};Cache=Shared";

        try
        {
            await using (SqliteConnection seed = new(connStr))
            {
                await seed.OpenAsync(ct);
                await using SqliteCommand ddl = seed.CreateCommand();
                ddl.CommandText = """
                    CREATE TABLE platform_run_registry (
                        RunId TEXT PRIMARY KEY NOT NULL,
                        TenantId TEXT NOT NULL,
                        SolutionId TEXT NOT NULL,
                        SpiderId TEXT NOT NULL,
                        SpiderVersion TEXT NOT NULL,
                        DataSourceId TEXT NULL,
                        State TEXT NOT NULL,
                        IsInputSealed INTEGER NOT NULL DEFAULT 0,
                        CreatedBy TEXT NOT NULL,
                        CreatedAtUtc TEXT NOT NULL,
                        UpdatedAtUtc TEXT NOT NULL,
                        RuntimeId TEXT NOT NULL DEFAULT 'default',
                        SourceKind TEXT NULL,
                        PlanId TEXT NULL
                    );
                    INSERT INTO platform_run_registry
                    (RunId, TenantId, SolutionId, SpiderId, SpiderVersion, State, IsInputSealed, CreatedBy, CreatedAtUtc, UpdatedAtUtc, RuntimeId)
                    VALUES ('run-legacy-sq', 'tenant-a', 'general', 'sp-legacy', '1.0.0', 'Succeeded', 1, 'admin', '2026-06-01T00:00:00Z', '2026-06-01T00:00:00Z', 'default');

                    CREATE TABLE platform_plan_registry (
                        PlanId TEXT PRIMARY KEY NOT NULL,
                        TenantId TEXT NOT NULL,
                        SpiderId TEXT NOT NULL,
                        DataSourceId TEXT NULL,
                        TargetOperation TEXT NULL,
                        CreatedBy TEXT NOT NULL,
                        CreatedAtUtc TEXT NOT NULL,
                        UpdatedAtUtc TEXT NOT NULL,
                        RuntimeId TEXT NOT NULL DEFAULT 'default'
                    );
                    INSERT INTO platform_plan_registry
                    (PlanId, TenantId, SpiderId, CreatedBy, CreatedAtUtc, UpdatedAtUtc, RuntimeId)
                    VALUES ('plan-legacy-sq', 'tenant-a', 'sp-legacy', 'admin', '2026-06-01T00:00:00Z', '2026-06-01T00:00:00Z', 'default');
                    """;
                await ddl.ExecuteNonQueryAsync(ct);
            }

            using SqlSugarPlatformDbContext db = new(new PlatformDatabaseOptions { Provider = PlatformDbProvider.Sqlite, ConnectionString = connStr });
            SqlSugarPlatformRepository repo = new(db);
            await repo.EnsureInitializedAsync(ct);

            ManagedRunBinding? legacyRun = await repo.GetRunBindingAsync("default", "run-legacy-sq", ct);
            Assert.NotNull(legacyRun);
            Assert.Equal("tenant-a", legacyRun.TenantId);
            ManagedPlanBinding? legacyPlan = await repo.GetPlanBindingAsync("default", "plan-legacy-sq", ct);
            Assert.NotNull(legacyPlan);
            Assert.Equal("tenant-a", legacyPlan.TenantId);

            DateTimeOffset now = DateTimeOffset.UtcNow;
            await repo.UpsertRunBindingAsync(new ManagedRunBinding("run-1", "tenant-a", "general", "sp-a", "1.0.0", null, "Running", true, "op-a", now, now, "runtime-a"), ct);
            await repo.UpsertRunBindingAsync(new ManagedRunBinding("run-1", "tenant-b", "general", "sp-b", "1.0.0", null, "Running", true, "op-b", now, now, "runtime-b"), ct);
            Assert.Equal("tenant-a", (await repo.GetRunBindingAsync("runtime-a", "run-1", ct))?.TenantId);
            Assert.Equal("tenant-b", (await repo.GetRunBindingAsync("runtime-b", "run-1", ct))?.TenantId);
            await Assert.ThrowsAsync<PlatformForbiddenException>(() => repo.UpsertRunBindingAsync(
                new ManagedRunBinding("run-1", "tenant-b", "general", "sp-evil", "1.0.0", null, "Cancelled", true, "op-b", now, now, "runtime-a"), ct));
        }
        finally
        {
            PlatformTestHarness.DeleteDirectoryWithSqliteCleanup(tempDir);
        }
    }

    // ── [U5-F05] Dual-Runtime Cross-Tenant Same PackageId Isolation (SQLite & PG16) ──

    [Fact]
    public async Task U5_F05_DualRuntime_CrossTenant_SamePackageId_Isolated_SQLite_And_PG16()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string tempDir = Path.Combine(Path.GetTempPath(), $"maguire-u5-f05-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string sqliteConn = $"Data Source={Path.Combine(tempDir, "platform.db")};Cache=Shared";
        string dbName = $"maguire_u5_f05_{Guid.NewGuid():N}"[..32];
        string pgConn = await PlatformTestHarness.CreateEphemeralPgDatabaseAsync(dbName, ct);

        try
        {
            using (SqlSugarPlatformDbContext sqDb = new(new PlatformDatabaseOptions { Provider = PlatformDbProvider.Sqlite, ConnectionString = sqliteConn }))
            {
                SqlSugarPlatformRepository sqRepo = new(sqDb);
                await sqRepo.EnsureInitializedAsync(ct);
                await AssertDualRuntimePackageIsolationAsync(sqRepo, ct);
            }

            using (SqlSugarPlatformDbContext pgDb = new(new PlatformDatabaseOptions { Provider = PlatformDbProvider.PostgreSql, ConnectionString = pgConn }))
            {
                SqlSugarPlatformRepository pgRepo = new(pgDb);
                await pgRepo.EnsureInitializedAsync(ct);
                await AssertDualRuntimePackageIsolationAsync(pgRepo, ct);
            }
        }
        finally
        {
            PlatformTestHarness.DeleteDirectoryWithSqliteCleanup(tempDir);
            await PlatformTestHarness.DropEphemeralPgDatabaseAsync(dbName);
        }
    }

    private static async Task AssertDualRuntimePackageIsolationAsync(IPlatformRepository repo, CancellationToken ct)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        SpiderArtifactRegistration rtATenantA = new(
            "runtime-a::pkg.shared@1.0.0", "tenant-a", "pkg.shared", "1.0.0", "sha256:a", "sp.shared", "/tmp/a.spider",
            "Active", true, 1, "op-a", now, now, "runtime-a", ["sp.shared"]);
        SpiderArtifactRegistration rtBTenantB = new(
            "runtime-b::pkg.shared@1.0.0", "tenant-b", "pkg.shared", "1.0.0", "sha256:b", "sp.shared", "/tmp/b.spider",
            "Active", true, 1, "op-b", now, now, "runtime-b", ["sp.shared"]);
        SpiderArtifactRegistration rtATenantBConflict = new(
            "runtime-a::pkg.shared@2.0.0", "tenant-b", "pkg.shared", "2.0.0", "sha256:c", "sp.shared", "/tmp/c.spider",
            "Active", false, 1, "op-b", now, now, "runtime-a", ["sp.shared"]);

        Assert.True(await repo.ReserveSpiderPackageVersionAsync(rtATenantA, ct));
        await repo.UpsertSpiderArtifactAsync(rtATenantA, ct);

        // Tenant B deploying the SAME packageId on a DIFFERENT runtime (runtime-b) MUST SUCCEED!
        Assert.True(await repo.ReserveSpiderPackageVersionAsync(rtBTenantB, ct));
        await repo.UpsertSpiderArtifactAsync(rtBTenantB, ct);

        // Tenant B deploying the SAME packageId on runtime-a MUST STILL be blocked with 403!
        await Assert.ThrowsAsync<PlatformForbiddenException>(() => repo.ReserveSpiderPackageVersionAsync(rtATenantBConflict, ct));
    }

    // ── [U5-F09 & U5-F10] Default Runtime DB Invalidation, Pure Read AuthorizeRunReadAsync, Auth Cache Race Fence ──

    [Fact]
    public async Task U5_F09_F10_DefaultRuntimeInvalidation_SseReadNoWrite_AndAuthCacheRaceFence()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string tempDir = Path.Combine(Path.GetTempPath(), $"maguire-u5-f09-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string connStr = $"Data Source={Path.Combine(tempDir, "platform.db")};Cache=Shared";

        try
        {
            using SqlSugarPlatformDbContext db = new(new PlatformDatabaseOptions { Provider = PlatformDbProvider.Sqlite, ConnectionString = connStr });
            SqlSugarPlatformRepository repo = new(db);
            await repo.EnsureInitializedAsync(ct);

            // 1. [U5-F09a] MultiRuntimeGatewayProvider honors DB disable & BaseUrl change on "default" after Invalidate("default")!
            AesGcmDataSourceSecretService secretSvc = new("u5-f09-secret-key-at-least-32-chars!!");
            MaguireRuntimeConnectionOptions defaultOpts = new()
            {
                BaseAddress = new Uri("http://127.0.0.1:18080"),
                ApiKey = "startup-key",
            };
            using MultiRuntimeGatewayProvider rtProvider = new(repo, defaultOpts, secretSvc);
            await rtProvider.SeedDefaultRuntimeIfMissingAsync(ct);

            IRuntimeControlGateway initialDefault = await rtProvider.GetGatewayAsync("default", ct);
            Assert.NotNull(initialDefault);

            RuntimeConnection? defRow = await repo.GetRuntimeConnectionAsync("default", ct);
            Assert.NotNull(defRow);
            await repo.UpsertRuntimeConnectionAsync(defRow with { IsEnabled = false, UpdatedAtUtc = DateTimeOffset.UtcNow }, ct);
            rtProvider.Invalidate("default");
            await Assert.ThrowsAsync<PlatformForbiddenException>(() => rtProvider.GetGatewayAsync("default", ct));

            await repo.UpsertRuntimeConnectionAsync(defRow with { IsEnabled = true, BaseUrl = "http://127.0.0.1:18081", UpdatedAtUtc = DateTimeOffset.UtcNow }, ct);
            rtProvider.Invalidate("default");
            IRuntimeControlGateway updatedDefault = await rtProvider.GetGatewayAsync("default", ct);
            Assert.NotSame(initialDefault, updatedDefault);

            // 2. [U5-F09b] AuthorizeRunReadAsync MUST NOT write an external run into run_registry!
            DateTimeOffset now = DateTimeOffset.UtcNow;
            FakeU5Gateway gw = new();
            gw.RunsById["ext-sse-1"] = new RuntimeRunDto("ext-sse-1", "tenant-a", "general", "sp-ext", "pkg-ext", "1.0.0", "h", "Running", null, 1, 1, true, 1, 0, now, now, now, null);
            MultiStubGatewayProvider stubProvider = new(new Dictionary<string, IRuntimeControlGateway>(StringComparer.Ordinal) { ["default"] = gw });
            RunAndPlanManagementService runSvc = new(repo, gw, gatewayProvider: stubProvider);

            await runSvc.AuthorizeRunReadAsync(TenantAOperator, "ext-sse-1", ct);
            Assert.Null(await repo.GetRunBindingAsync("default", "ext-sse-1", ct));

            // 3. [U5-F10] PlatformAuthService invalidation version fence eliminates stale-cache TOCTOU window!
            PlatformUser activeUser = new("u-race-1", "raceuser", "Race User", "h", "s", PlatformRole.TenantOperator, "tenant-a", true, now);
            PlatformUser inactiveUser = activeUser with { IsActive = false };
            TaskCompletionSource readEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource releaseFirstRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
            RacyUserLookupRepositoryWrapper racyRepo = new(repo, activeUser, inactiveUser, readEntered, releaseFirstRead);
            PlatformAuthService authSvc = new(racyRepo, new Pbkdf2PasswordHasher(), new HmacBearerTokenService(new PlatformAuthOptions { SigningSecret = "u5-f10-token-secret-at-least-32-chars!" }));
            PlatformPrincipal tokenPrincipal = new("u-race-1", "raceuser", PlatformRole.TenantOperator, "tenant-a", PlatformRolePermissions.GetPermissions(PlatformRole.TenantOperator), "Race User");

            // Start ResolveActivePrincipalAsync -> blocks after reading activeUser
            Task<PlatformPrincipal?> inFlightRead = authSvc.ResolveActivePrincipalAsync(tokenPrincipal, ct);
            await readEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);

            // Concurrently deactivate & invalidate while first DB read is in flight!
            racyRepo.MarkDeactivated();
            authSvc.InvalidateUserCache("u-race-1");
            releaseFirstRead.SetResult();

            // In-flight read MUST detect version bump, NOT cache stale activeUser, and observe deactivated null!
            PlatformPrincipal? resolved1 = await inFlightRead;
            Assert.Null(resolved1);
            PlatformPrincipal? resolved2 = await authSvc.ResolveActivePrincipalAsync(tokenPrincipal, ct);
            Assert.Null(resolved2);
        }
        finally
        {
            PlatformTestHarness.DeleteDirectoryWithSqliteCleanup(tempDir);
        }
    }

    // ── Helpers ──

    private static byte[] BuildMinimalValidSpiderZip(string packageId, string version, string spiderId)
    {
        using MemoryStream ms = new();
        using (ZipArchive zip = new(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            ZipArchiveEntry manifest = zip.CreateEntry("spider.json");
            using StreamWriter sw = new(manifest.Open(), Encoding.UTF8);
            sw.Write(JsonSerializer.Serialize(new
            {
                packageId,
                version,
                sdkVersion = "1.0.0",
                spiders = new[] { new { id = spiderId } },
                entryAssembly = "Cleanup.dll",
            }));
        }

        return ms.ToArray();
    }

    private static async Task<long> ExecuteSqliteInt64Async(SqliteConnection conn, string sql, CancellationToken ct)
    {
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        object? val = await cmd.ExecuteScalarAsync(ct);
        return val is null or DBNull ? 0L : Convert.ToInt64(val, CultureInfo.InvariantCulture);
    }

    private static async Task<long> ExecutePgInt64Async(NpgsqlConnection conn, string sql, CancellationToken ct)
    {
        await using NpgsqlCommand cmd = new(sql, conn);
        object? val = await cmd.ExecuteScalarAsync(ct);
        return val is null or DBNull ? 0L : Convert.ToInt64(val, CultureInfo.InvariantCulture);
    }

    private sealed class MultiStubGatewayProvider(IReadOnlyDictionary<string, IRuntimeControlGateway> gateways) : IRuntimeGatewayProvider
    {
        public IRuntimeControlGateway GetGateway(string runtimeId) =>
            gateways.TryGetValue(runtimeId, out IRuntimeControlGateway? gw) ? gw : gateways.Values.First();

        public void Invalidate(string runtimeId)
        {
        }

        public Task<IReadOnlyList<string>> ListEnabledRuntimeIdsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>(gateways.Keys.ToArray());
    }

    private sealed class FakeU5Gateway : IRuntimeControlGateway
    {
        private int _createRunCalls;
        private int _invokeSpiderCalls;
        private long _nextRunId = 1000;

        public int CreateRunCallCount => Volatile.Read(ref _createRunCalls);
        public int InvokeSpiderCallCount => Volatile.Read(ref _invokeSpiderCalls);
        public int CreateRunDelayMs { get; set; }
        public int InvokeSpiderDelayMs { get; set; }
        public string NextInvokeState { get; set; } = "Succeeded";
        public bool ThrowOnGetSpiderOperations { get; set; }
        public bool ThrowOnInstallSpider { get; set; }
        public int DeadTaskCountForRunBig { get; set; }
        public RuntimeWorkerSummaryDto[] Workers { get; set; } = [];
        public Dictionary<string, RuntimeWorkerActivityResponseDto> WorkerActivitiesById { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, RuntimeRunDto> RunsById { get; } = new(StringComparer.Ordinal);
        public ConcurrentBag<(string TenantId, string SecretRef, string SecretValue)> PushedSecrets { get; } = [];
        public IReadOnlyList<RuntimeTaskSubmissionDto>? LastCreatedTasks { get; private set; }
        public List<string> ReplayedTaskIds { get; } = [];

        public Task<HostCapabilitiesDto> GetCapabilitiesAsync(CancellationToken ct = default) =>
            Task.FromResult(new HostCapabilitiesDto(
                "Maguire.Host", "net11.0", "sqlite", 11, "all", ["http/1.1"],
                ["spiders", "operations", "runs", "workers", "worker-activity", "run-workers"],
                SupportsRunCatalog: false, SupportsRunSummary: false, SupportsFailuresCatalog: false,
                SupportsPlansCatalog: false, SupportsPlanExecutions: false, SupportsResourcesSnapshot: false,
                SupportsWorkerActivity: true, SupportsRunWorkers: true, SupportsRunAssets: false, SupportsPackageUpload: false,
                JsonSerializer.SerializeToElement(new { product = "Maguire.Host" })));

        public Task<RuntimeResourcePolicyDto> UpsertResourcePolicyAsync(string scope, string scopeId, int maxConcurrency, double? maxRequestsPerSecond, long? maxBufferedBytes, long? expectedRevision, CancellationToken ct = default) =>
            Task.FromResult(new RuntimeResourcePolicyDto(scope, scopeId, 1, maxConcurrency, maxRequestsPerSecond, maxBufferedBytes, "Active", 0, 0));

        public Task<RuntimeSpiderVersionDto> InstallSpiderAsync(string sourcePath, bool activate, string? activationMode, CancellationToken ct = default)
        {
            if (ThrowOnInstallSpider)
            {
                throw new InvalidOperationException("Simulated host install failure.");
            }

            return Task.FromResult(new RuntimeSpiderVersionDto("pkg", "1.0.0", "h", "1.0.0", ["sp"], "Active", activate, 1, DateTimeOffset.UtcNow));
        }

        public Task<IReadOnlyList<RuntimeSpiderVersionDto>> ListSpidersAsync(string? packageId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<RuntimeSpiderVersionDto>>([]);

        public Task<RuntimeSpiderOperationsDto> GetSpiderOperationsAsync(string spiderId, string? version, CancellationToken ct = default)
        {
            if (ThrowOnGetSpiderOperations)
            {
                throw new HttpRequestException("Simulated Host connectivity loss.");
            }

            return Task.FromResult(new RuntimeSpiderOperationsDto(
                spiderId, "pkg-u5", version ?? "1.0.0", "sha256:u5",
                [new RuntimeSpiderOperationDto("catalog.list", "json", "json", false, false, true, true, "list")],
                []));
        }

        public async Task<RuntimeSpiderInvocationResultDto> InvokeSpiderOperationAsync(
            string spiderId, string operationId, JsonElement input, string? businessKey = null, int? waitTimeoutMs = null,
            string? solutionId = null, string? tenantId = null, string? spiderVersion = null, string? sourceId = null,
            string? authorizationScope = null, string? idempotencyKey = null, CancellationToken ct = default)
        {
            if (InvokeSpiderDelayMs > 0)
            {
                await Task.Delay(InvokeSpiderDelayMs, ct);
            }

            Interlocked.Increment(ref _invokeSpiderCalls);
            return new RuntimeSpiderInvocationResultDto(
                InvocationId: $"inv_{Guid.NewGuid():N}",
                RunId: "run-rt-1",
                RootTaskId: "task-rt-1",
                SpiderId: spiderId,
                OperationId: operationId,
                BusinessKey: businessKey,
                State: NextInvokeState,
                StatusUrl: "/v1/runs/run-rt-1",
                Result: JsonSerializer.SerializeToElement(new { ok = true }),
                ErrorMessage: null);
        }

        public Task<RuntimeSpiderVersionControlResultDto> ControlSpiderVersionAsync(string spiderId, string version, string action, string? activationMode, string? reason, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<RuntimeRunDto> CreateRunAsync(string tenantId, string solutionId, string spiderId, string? spiderVersion, bool sealInput, string? idempotencyKey, IReadOnlyList<RuntimeTaskSubmissionDto>? tasks, CancellationToken ct = default) =>
            CreateRunWithSourceAsync(tenantId, solutionId, spiderId, spiderVersion, sealInput, idempotencyKey, tasks, null, null, ct);

        public async Task<RuntimeRunDto> CreateRunWithSourceAsync(string tenantId, string solutionId, string spiderId, string? spiderVersion, bool sealInput, string? idempotencyKey, IReadOnlyList<RuntimeTaskSubmissionDto>? tasks, string? sourceKind, string? planId, CancellationToken ct = default)
        {
            if (CreateRunDelayMs > 0)
            {
                await Task.Delay(CreateRunDelayMs, ct);
            }

            Interlocked.Increment(ref _createRunCalls);
            LastCreatedTasks = tasks;
            string runId = Interlocked.Increment(ref _nextRunId).ToString(CultureInfo.InvariantCulture);
            DateTimeOffset now = DateTimeOffset.UtcNow;
            RuntimeRunDto run = new(runId, tenantId, solutionId, spiderId, spiderId, spiderVersion ?? "1.0.0", "h", "Running", null, 1, 1, sealInput, tasks?.Count ?? 0, 0, now, now, now, null, sourceKind, planId);
            RunsById[runId] = run;
            return run;
        }

        public Task<JsonElement> SubmitRunTasksAsync(string runId, IReadOnlyList<RuntimeTaskSubmissionDto> tasks, bool seal, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<RuntimeRunDto?> GetRunAsync(string runId, CancellationToken ct = default) =>
            Task.FromResult(RunsById.TryGetValue(runId, out RuntimeRunDto? r) ? r : null);

        public Task<RuntimeRunProgressDto?> GetRunProgressAsync(string runId, CancellationToken ct = default) =>
            Task.FromResult<RuntimeRunProgressDto?>(new RuntimeRunProgressDto(runId, "Running", 1, 1, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, true, 0, null, null));

        public Task<JsonElement> GetRunTasksAsync(string runId, string? cursor, int limit, string? state, string? businessKey, CancellationToken ct = default)
        {
            if (runId == "run-big" && DeadTaskCountForRunBig > 0)
            {
                int offset = int.TryParse(cursor, CultureInfo.InvariantCulture, out int parsed) ? parsed : 0;
                int count = Math.Min(limit, Math.Max(0, DeadTaskCountForRunBig - offset));
                object[] items = Enumerable.Range(offset + 1, count)
                    .Select(i => (object)new { taskId = $"task-{i:D4}", runId, state = "Dead" })
                    .ToArray();
                string? next = offset + count < DeadTaskCountForRunBig ? (offset + count).ToString(CultureInfo.InvariantCulture) : null;
                return Task.FromResult(JsonSerializer.SerializeToElement(new { items, nextCursor = next }));
            }

            return Task.FromResult(JsonSerializer.SerializeToElement(new { items = Array.Empty<object>() }));
        }

        public Task<JsonElement> GetRunResultsAsync(string runId, string? cursor, int limit, string? businessKey, CancellationToken ct = default) =>
            Task.FromResult(JsonSerializer.SerializeToElement(new { items = Array.Empty<object>() }));

        public Task<JsonElement> ControlRunAsync(string runId, string action, string? mode, long? expectedRevision, string? idempotencyKey, CancellationToken ct = default) =>
            Task.FromResult(JsonSerializer.SerializeToElement(new { runId, action, accepted = true }));

        public IAsyncEnumerable<RuntimeSseEventDto> StreamRunEventsAsync(string runId, long? lastEventId, bool once, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<RuntimeTaskAttemptDto>> GetTaskAttemptsAsync(string taskId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<RuntimeTaskAttemptDto>>(
            [
                new RuntimeTaskAttemptDto(taskId, 1, "run-big", "worker-1", 1, "Dead", "Http", "500", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow),
            ]);

        public Task<RuntimeTaskReplayDto> ReplayTaskAsync(string taskId, string? reason, CancellationToken ct = default)
        {
            ReplayedTaskIds.Add(taskId);
            return Task.FromResult(new RuntimeTaskReplayDto(taskId, "run-big", "Dead", "Ready", 2, false));
        }

        public Task<JsonElement> CreatePlanAsync(CreateRuntimePlanRequest request, CancellationToken ct = default) =>
            Task.FromResult(JsonSerializer.SerializeToElement(new { planId = request.PlanId }));

        public Task<JsonElement> PatchPlanAsync(string planId, PatchRuntimePlanRequest request, CancellationToken ct = default) =>
            Task.FromResult(JsonSerializer.SerializeToElement(new { planId }));

        public Task<JsonElement?> GetPlanAsync(string planId, CancellationToken ct = default) =>
            Task.FromResult<JsonElement?>(null);

        public Task<RuntimeMonitoringOverviewDto> GetMonitoringOverviewAsync(CancellationToken ct = default) =>
            Task.FromResult(new RuntimeMonitoringOverviewDto(JsonSerializer.SerializeToElement(new { product = "Maguire.Host" }), Workers, [], string.Empty));

        public Task<JsonElement> DrainWorkerAsync(string workerId, CancellationToken ct = default) =>
            Task.FromResult(JsonSerializer.SerializeToElement(new { workerId }));

        public Task<JsonElement> CreateSubscriptionAsync(string subscriptionId, string tenantId, string kind, string destination, string? secretRef, string? eventTypeFilter, bool isActive, CancellationToken ct = default) =>
            Task.FromResult(JsonSerializer.SerializeToElement(new { subscriptionId }));

        public Task PutTenantSecretAsync(string tenantId, string secretRef, string secretValue, CancellationToken ct = default)
        {
            PushedSecrets.Add((tenantId, secretRef, secretValue));
            return Task.CompletedTask;
        }

        public Task<RuntimeRunsCatalogPageDto> QueryRunsAsync(string? tenantId = null, string? spiderId = null, string? spiderVersion = null, IReadOnlyList<string>? states = null, string? sourceKind = null, string? planId = null, DateTimeOffset? createdFromUtc = null, DateTimeOffset? createdToUtc = null, string? cursor = null, int limit = 50, CancellationToken ct = default) =>
            Task.FromResult(new RuntimeRunsCatalogPageDto([], null, false, DateTimeOffset.UtcNow, "complete"));

        public Task<RuntimeRunsSummaryDto> GetRunsSummaryAsync(string? tenantId = null, string? spiderId = null, string? spiderVersion = null, IReadOnlyList<string>? states = null, string? sourceKind = null, string? planId = null, DateTimeOffset? createdFromUtc = null, DateTimeOffset? createdToUtc = null, IReadOnlyList<string>? spiderIds = null, CancellationToken ct = default) =>
            Task.FromResult(new RuntimeRunsSummaryDto(new Dictionary<string, long>(), 0, 0, 0, 0, [], DateTimeOffset.UtcNow, "complete"));

        public Task<RuntimeFailuresCatalogPageDto> QueryFailuresAsync(string mode = "current", string? tenantId = null, string? runId = null, string? spiderId = null, string? businessKey = null, string? eventKind = null, DateTimeOffset? fromUtc = null, DateTimeOffset? toUtc = null, string? cursor = null, int limit = 50, bool includeSummary = true, CancellationToken ct = default) =>
            Task.FromResult(new RuntimeFailuresCatalogPageDto(mode, [], null, false, DateTimeOffset.UtcNow, null, new RuntimeFailuresCountSummaryDto(0, 0, 0), "complete"));

        public Task<RuntimePlansCatalogPageDto> QueryPlansAsync(string? tenantId = null, string? spiderId = null, bool? enabled = null, string? cursor = null, int limit = 50, CancellationToken ct = default) =>
            Task.FromResult(new RuntimePlansCatalogPageDto([], null, false, DateTimeOffset.UtcNow));

        public Task<RuntimePlanExecutionsPageDto> GetPlanExecutionsAsync(string planId, DateTimeOffset? fromUtc = null, DateTimeOffset? toUtc = null, string? cursor = null, int limit = 50, CancellationToken ct = default) =>
            Task.FromResult(new RuntimePlanExecutionsPageDto(planId, [], null, false, DateTimeOffset.UtcNow));

        public Task<RuntimeResourcesSnapshotDto> GetResourcesSnapshotAsync(string? scope = null, string? scopeId = null, string? tenantId = null, string? workerId = null, string? runId = null, string? stage = null, CancellationToken ct = default) =>
            Task.FromResult(new RuntimeResourcesSnapshotDto(DateTimeOffset.UtcNow, "complete", "worker-1", 1, 100, 0, 0, 0, 0, [], [], null, null, null));

        public Task<RuntimeWorkerActivityResponseDto?> GetWorkerActivityAsync(string workerId, string? stage = null, string? spiderId = null, CancellationToken ct = default) =>
            Task.FromResult(WorkerActivitiesById.TryGetValue(workerId, out RuntimeWorkerActivityResponseDto? a) ? a : null);

        public Task<RuntimeRunWorkersResponseDto> GetRunWorkersAsync(string runId, string? stage = null, string? spiderId = null, CancellationToken ct = default) =>
            Task.FromResult(new RuntimeRunWorkersResponseDto(runId, DateTimeOffset.UtcNow, "complete", 0, 0, 0, 0, []));

        public Task<RuntimeRunAssetsPageDto> GetRunAssetsAsync(string runId, string? cursor = null, int limit = 50, CancellationToken ct = default) =>
            Task.FromResult(new RuntimeRunAssetsPageDto(runId, [], null, false, 0, 0));

        public Task<RuntimeAssetContentHandle?> OpenRunAssetContentAsync(string runId, long referenceId, CancellationToken ct = default) =>
            Task.FromResult<RuntimeAssetContentHandle?>(null);

        public Task<RuntimeSpiderVersionDto> UploadSpiderPackageAsync(Stream packageStream, string fileName, bool activate = false, string? activationMode = null, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private abstract class DelegatingPlatformRepository(IPlatformRepository inner) : IPlatformRepository
    {
        public Task EnsureInitializedAsync(CancellationToken ct = default) => inner.EnsureInitializedAsync(ct);
        public Task<PlatformUser?> GetUserByUsernameAsync(string username, CancellationToken ct = default) => inner.GetUserByUsernameAsync(username, ct);
        public virtual Task<PlatformUser?> GetUserByIdAsync(string userId, CancellationToken ct = default) => inner.GetUserByIdAsync(userId, ct);
        public Task<IReadOnlyList<PlatformUser>> ListUsersAsync(string? tenantId, CancellationToken ct = default) => inner.ListUsersAsync(tenantId, ct);
        public Task UpsertUserAsync(PlatformUser user, CancellationToken ct = default) => inner.UpsertUserAsync(user, ct);
        public Task<IReadOnlyList<PlatformRoleRecord>> ListRolesAsync(CancellationToken ct = default) => inner.ListRolesAsync(ct);
        public Task<bool> TryReserveDataSourceOwnershipAsync(string dataSourceId, string tenantId, CancellationToken ct = default) => inner.TryReserveDataSourceOwnershipAsync(dataSourceId, tenantId, ct);
        public Task ReleaseDataSourceReservationIfUncommittedAsync(string dataSourceId, string tenantId, CancellationToken ct = default) => inner.ReleaseDataSourceReservationIfUncommittedAsync(dataSourceId, tenantId, ct);
        public Task UpsertDataSourceAsync(AuthorizedDataSource dataSource, string? encryptedSigningSecret = null, CancellationToken ct = default) => inner.UpsertDataSourceAsync(dataSource, encryptedSigningSecret, ct);
        public Task<AuthorizedDataSource?> GetDataSourceAsync(string dataSourceId, CancellationToken ct = default) => inner.GetDataSourceAsync(dataSourceId, ct);
        public Task<(AuthorizedDataSource DataSource, string? EncryptedSigningSecret)?> GetDataSourceWithSecretAsync(string dataSourceId, CancellationToken ct = default) => inner.GetDataSourceWithSecretAsync(dataSourceId, ct);
        public Task<IReadOnlyList<AuthorizedDataSource>> ListDataSourcesAsync(string? tenantId, CancellationToken ct = default) => inner.ListDataSourcesAsync(tenantId, ct);
        public Task<bool> ReserveSpiderPackageVersionAsync(SpiderArtifactRegistration reservation, CancellationToken ct = default) => inner.ReserveSpiderPackageVersionAsync(reservation, ct);
        public Task RollbackSpiderReservationIfPendingAsync(string artifactId, string tenantId, CancellationToken ct = default) => inner.RollbackSpiderReservationIfPendingAsync(artifactId, tenantId, ct);
        public Task UpsertSpiderArtifactAsync(SpiderArtifactRegistration artifact, CancellationToken ct = default) => inner.UpsertSpiderArtifactAsync(artifact, ct);
        public Task<IReadOnlyList<SpiderArtifactRegistration>> ListSpiderArtifactsAsync(string? tenantId, CancellationToken ct = default) => inner.ListSpiderArtifactsAsync(tenantId, ct);
        public Task<IReadOnlyList<SpiderArtifactRegistration>> ListSpiderArtifactsForRuntimeAsync(string? runtimeId, string? tenantId, CancellationToken ct = default) => inner.ListSpiderArtifactsForRuntimeAsync(runtimeId, tenantId, ct);
        public virtual Task UpsertRunBindingAsync(ManagedRunBinding binding, CancellationToken ct = default) => inner.UpsertRunBindingAsync(binding, ct);
        public Task<ManagedRunBinding?> GetRunBindingAsync(string runtimeId, string runId, CancellationToken ct = default) => inner.GetRunBindingAsync(runtimeId, runId, ct);
        public Task<IReadOnlyList<ManagedRunBinding>> GetRunBindingsByIdsAsync(string runtimeId, IReadOnlyList<string> runIds, CancellationToken ct = default) => inner.GetRunBindingsByIdsAsync(runtimeId, runIds, ct);
        public Task<IReadOnlyList<ManagedRunBinding>> ListRunBindingsAsync(string? runtimeId, string? tenantId, int limit, CancellationToken ct = default) => inner.ListRunBindingsAsync(runtimeId, tenantId, limit, ct);
        public Task UpsertPlanBindingAsync(ManagedPlanBinding binding, CancellationToken ct = default) => inner.UpsertPlanBindingAsync(binding, ct);
        public Task<ManagedPlanBinding?> GetPlanBindingAsync(string runtimeId, string planId, CancellationToken ct = default) => inner.GetPlanBindingAsync(runtimeId, planId, ct);
        public Task<IReadOnlyList<ManagedPlanBinding>> ListPlanBindingsAsync(string? runtimeId, string? tenantId, CancellationToken ct = default) => inner.ListPlanBindingsAsync(runtimeId, tenantId, ct);
        public Task<MonitoringSettingsRecord?> GetMonitoringSettingsAsync(CancellationToken ct = default) => inner.GetMonitoringSettingsAsync(ct);
        public Task UpsertMonitoringSettingsAsync(MonitoringSettingsRecord settings, CancellationToken ct = default) => inner.UpsertMonitoringSettingsAsync(settings, ct);
        public Task UpsertAlertRuleAsync(AlertRule rule, CancellationToken ct = default) => inner.UpsertAlertRuleAsync(rule, ct);
        public Task<AlertRule?> GetAlertRuleAsync(string ruleId, CancellationToken ct = default) => inner.GetAlertRuleAsync(ruleId, ct);
        public Task<IReadOnlyList<AlertRule>> ListAlertRulesAsync(string? tenantId, CancellationToken ct = default) => inner.ListAlertRulesAsync(tenantId, ct);
        public Task InsertAlertIncidentAsync(AlertIncident incident, CancellationToken ct = default) => inner.InsertAlertIncidentAsync(incident, ct);
        public Task<AlertIncident?> GetAlertIncidentAsync(string incidentId, CancellationToken ct = default) => inner.GetAlertIncidentAsync(incidentId, ct);
        public Task UpdateAlertIncidentAsync(AlertIncident incident, CancellationToken ct = default) => inner.UpdateAlertIncidentAsync(incident, ct);
        public Task<IReadOnlyList<AlertIncident>> ListAlertIncidentsAsync(string? tenantId, int limit, CancellationToken ct = default) => inner.ListAlertIncidentsAsync(tenantId, limit, ct);
        public Task InsertAuditEntryAsync(OperationAuditEntry entry, CancellationToken ct = default) => inner.InsertAuditEntryAsync(entry, ct);
        public Task<IReadOnlyList<OperationAuditEntry>> ListAuditEntriesAsync(string? tenantId, int limit, CancellationToken ct = default) => inner.ListAuditEntriesAsync(tenantId, limit, ct);
        public Task UpsertRuntimeConnectionAsync(RuntimeConnection connection, CancellationToken ct = default) => inner.UpsertRuntimeConnectionAsync(connection, ct);
        public Task<RuntimeConnection?> GetRuntimeConnectionAsync(string runtimeId, CancellationToken ct = default) => inner.GetRuntimeConnectionAsync(runtimeId, ct);
        public Task<IReadOnlyList<RuntimeConnection>> ListRuntimeConnectionsAsync(CancellationToken ct = default) => inner.ListRuntimeConnectionsAsync(ct);
        public Task UpsertMetricBucketAsync(MetricBucket bucket, CancellationToken ct = default) => inner.UpsertMetricBucketAsync(bucket, ct);
        public Task<IReadOnlyList<MetricBucket>> QueryMetricBucketsAsync(string runtimeId, string? tenantId, IReadOnlyList<string>? metricNames, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default) => inner.QueryMetricBucketsAsync(runtimeId, tenantId, metricNames, fromUtc, toUtc, ct);
        public Task<int> PruneMetricBucketsOlderThanAsync(DateTimeOffset cutoffUtc, CancellationToken ct = default) => inner.PruneMetricBucketsOlderThanAsync(cutoffUtc, ct);
        public Task<T> ExecuteWebhookTransactionAsync<T>(Func<IWebhookTransactionContext, Task<T>> action, CancellationToken ct = default) => inner.ExecuteWebhookTransactionAsync(action, ct);
    }

    private sealed class ThrowOnUpsertRunBindingRepositoryWrapper(IPlatformRepository inner) : DelegatingPlatformRepository(inner)
    {
        public override Task UpsertRunBindingAsync(ManagedRunBinding binding, CancellationToken ct = default) =>
            throw new InvalidOperationException("Simulated transient DB write failure after Host CreateRun succeeded.");
    }

    private sealed class RacyUserLookupRepositoryWrapper(
        IPlatformRepository inner,
        PlatformUser initialActive,
        PlatformUser deactivated,
        TaskCompletionSource readEntered,
        TaskCompletionSource releaseFirstRead) : DelegatingPlatformRepository(inner)
    {
        private int _calls;
        private int _isDeactivated;

        public void MarkDeactivated() => Interlocked.Exchange(ref _isDeactivated, 1);

        public override async Task<PlatformUser?> GetUserByIdAsync(string userId, CancellationToken ct = default)
        {
            int callNum = Interlocked.Increment(ref _calls);
            if (callNum == 1)
            {
                readEntered.TrySetResult();
                await releaseFirstRead.Task.WaitAsync(ct).ConfigureAwait(false);
                return initialActive;
            }

            return Volatile.Read(ref _isDeactivated) == 1 ? deactivated : initialActive;
        }
    }
}
