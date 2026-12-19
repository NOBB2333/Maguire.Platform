using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Maguire.Platform.Application.Contracts;
using Maguire.Platform.Application.Ports;
using Maguire.Platform.Application.Services;
using Maguire.Platform.Domain.Entities;
using Maguire.Platform.Domain.Exceptions;
using Maguire.Platform.Domain.Security;
using Maguire.Platform.Infrastructure.Persistence;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Xunit;
using static Maguire.Platform.Tests.PlatformTestHarness;

namespace Maguire.Platform.Tests;

public sealed class PlatformWave3BClosureTests
{
    private static readonly PlatformPrincipal Admin = new(
        "u-admin", "admin", PlatformRole.PlatformAdmin, "tenant-a",
        PlatformRolePermissions.GetPermissions(PlatformRole.PlatformAdmin), "Admin");
    private static readonly PlatformPrincipal OpA = new(
        "u-op-a", "op-a", PlatformRole.TenantOperator, "tenant-a",
        PlatformRolePermissions.GetPermissions(PlatformRole.TenantOperator), "Op A");
    private static readonly PlatformPrincipal AnalystA = new(
        "u-an-a", "analyst-a", PlatformRole.BusinessAnalyst, "tenant-a",
        PlatformRolePermissions.GetPermissions(PlatformRole.BusinessAnalyst), "Analyst A");

    [Fact]
    public async Task P11_Unit_And_Sqlite_Full_Acceptance_QuotaRace_Idempotency_TwoSpiderBillOnce_And_OpenApiIsolation()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using TempSqliteHarness h = await TempSqliteHarness.CreateAsync(ct);

        await h.Repo.UpsertSpiderArtifactAsync(new SpiderArtifactRegistration(
            "pkg-acad@1.0.0", "tenant-a", "pkg-acad", "1.0.0", "sha256:acad", "course.catalog", "upload:acad", "Active", true, 1, "admin",
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "default", ["course.catalog", "course.detail"]), ct);

        FakeOpenApiGateway gw = new();
        SingleGatewayProvider gwProvider = new(gw);
        int spiderCallsExecuted = 0;
        bool failNextRealtime = false;
        TestRealtimeInvoker invoker = new((caller, req, _) =>
        {
            if (failNextRealtime)
            {
                failNextRealtime = false;
                throw new InvalidOperationException("Simulated downstream 500 failure");
            }

            Interlocked.Add(ref spiderCallsExecuted, req.IncludeEnrichment ? 2 : 1);
            List<RealtimeSpiderStepResultDto> steps =
            [
                new("primary", "course.catalog", "Completed", JsonSerializer.SerializeToElement(new { q = req.Query, step = 1 })),
            ];
            if (req.IncludeEnrichment)
            {
                steps.Add(new("enrichment", "course.detail", "Completed", JsonSerializer.SerializeToElement(new { q = req.Query, step = 2 })));
            }

            return Task.FromResult(new RealtimeSpiderInvocationOutcome($"inv_{Guid.NewGuid():N}", ["r1", "r2"], steps, []));
        });

        using CustomerOpenApiService svc = new(h.OpenApiRepo, h.Repo, gwProvider, invoker, new OpenApiAsyncJobBindingOptions
        {
            DefaultSpiderId = "course.catalog",
            DefaultOperation = "catalog.list",
        });

        // 1. RBAC: non-admin rejected
        Assert.Throws<PlatformForbiddenException>(() => svc.ListEndpoints(OpA));
        await Assert.ThrowsAsync<PlatformForbiddenException>(() => svc.ListClientsAsync(AnalystA, ct));

        // 2. Two customers, two apps, one-time keys (never returned again or stored plaintext)
        ApiClientDto clientA = await svc.CreateClientAsync(Admin, new CreateApiClientRequest("Client A", "client-a", "a@example.com", "tenant-a"), ct);
        ApiClientDto clientB = await svc.CreateClientAsync(Admin, new CreateApiClientRequest("Client B", "client-b", "b@example.com", "tenant-a"), ct);
        ApiApplicationDto appA = await svc.CreateAppAsync(Admin, new CreateApiAppRequest(clientA.ClientId, "App A", "app-a"), ct);
        ApiApplicationDto appB = await svc.CreateAppAsync(Admin, new CreateApiAppRequest(clientB.ClientId, "App B", "app-b"), ct);

        CreatedApiKeyResultDto createdKeyA = await svc.CreateKeyAsync(Admin, appA.AppId, new CreateApiKeyRequest("primary-a"), ct);
        CreatedApiKeyResultDto createdKeyB = await svc.CreateKeyAsync(Admin, appB.AppId, new CreateApiKeyRequest("primary-b"), ct);
        Assert.StartsWith("mk_live_", createdKeyA.PlainSecretOnce, StringComparison.Ordinal);
        Assert.DoesNotContain(createdKeyA.PlainSecretOnce, JsonSerializer.Serialize(await svc.ListKeysAsync(Admin, appA.AppId, ct)), StringComparison.Ordinal);

        string dbRawKeys = string.Join("|", (await h.OpenApiRepo.ListKeysByAppAsync(appA.AppId, ct)).Select(k => $"{k.KeyPrefix}:{k.SecretSha256}"));
        Assert.DoesNotContain(createdKeyA.PlainSecretOnce, dbRawKeys, StringComparison.Ordinal);

        // 3. Missing / malformed key -> 401
        await Assert.ThrowsAsync<PlatformUnauthorizedException>(() => svc.AuthenticateCustomerKeyAsync(null, ct));
        await Assert.ThrowsAsync<PlatformUnauthorizedException>(() => svc.AuthenticateCustomerKeyAsync("bad_key_format", ct));

        // 4. Grant all 3 endpoints to app-a (dailyQuota = 2 on realtime for race test!) and only jobs+catalog to app-b
        await svc.PutAppGrantsAsync(Admin, appA.AppId, new PutApiGrantsRequest(
        [
            new ApiGrantDto(OpenApiEndpointCatalog.CatalogItemsEndpointId, "v1", true, RateLimitPerMinute: 60, DailyQuota: 5, MonthlyQuota: 100, BillOnFailure: false),
            new ApiGrantDto(OpenApiEndpointCatalog.RealtimeExtractEndpointId, "v1", true, RateLimitPerMinute: 60, DailyQuota: 2, MonthlyQuota: 100, BillOnFailure: false),
            new ApiGrantDto(OpenApiEndpointCatalog.AsyncJobsEndpointId, "v1", true, RateLimitPerMinute: 60, DailyQuota: 5, MonthlyQuota: 100, BillOnFailure: false),
        ]), ct);
        await svc.PutAppGrantsAsync(Admin, appB.AppId, new PutApiGrantsRequest(
        [
            new ApiGrantDto(OpenApiEndpointCatalog.CatalogItemsEndpointId, "v1", true, DailyQuota: 5, MonthlyQuota: 100),
            new ApiGrantDto(OpenApiEndpointCatalog.AsyncJobsEndpointId, "v1", true, DailyQuota: 5, MonthlyQuota: 100),
        ]), ct);

        CustomerAuthContext authA = await svc.AuthenticateCustomerKeyAsync(createdKeyA.PlainSecretOnce, ct);
        CustomerAuthContext authB = await svc.AuthenticateCustomerKeyAsync(createdKeyB.PlainSecretOnce, ct);

        // 5. StoredQuery creates ZERO Runs (runId == null in call log)
        int runsBeforeStored = gw.CreatedRunCount;
        DataCatalogQueryResponseDto storedRes = await svc.ExecuteStoredCatalogQueryAsync(authA, null, 20, ct);
        Assert.Equal(runsBeforeStored, gw.CreatedRunCount);
        Assert.Equal(2, storedRes.ReturnedCount);
        ApiCallLog? storedLog = await h.OpenApiRepo.GetCallLogByRequestIdAsync(storedRes.RequestId, ct);
        Assert.NotNull(storedLog);
        Assert.Null(storedLog!.RunId);

        // 6. Ungranted endpoint -> 403 for app-b
        byte[] rtPayload = JsonSerializer.SerializeToUtf8Bytes(new { query = "quantum", includeEnrichment = true });
        await Assert.ThrowsAsync<PlatformForbiddenException>(() => svc.ExecuteRealtimeExtractAsync(authB, rtPayload, null, ct));

        // 7. Forbidden customer override fields -> 403
        byte[] evilPayload = JsonSerializer.SerializeToUtf8Bytes(new { query = "x", targetUrl = "http://169.254.169.254/latest" });
        await Assert.ThrowsAsync<PlatformForbiddenException>(() => svc.ExecuteRealtimeExtractAsync(authA, evilPayload, null, ct));

        // 8. BillOnFailure = false refunds reserved quota on 5xx!
        failNextRealtime = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => svc.ExecuteRealtimeExtractAsync(authA, rtPayload, null, ct));

        // 9. RealtimeInvoke calling 2 Spiders in 1 business request billed as strictly 1 call + Idempotency-Key replay!
        RealtimeExtractResponseDto rt1 = await svc.ExecuteRealtimeExtractAsync(authA, rtPayload, "idem-key-1", ct);
        Assert.Equal(2, rt1.SpiderInvocationsCount);
        Assert.Equal(2, spiderCallsExecuted);
        RealtimeExtractResponseDto rt1Replay = await svc.ExecuteRealtimeExtractAsync(authA, rtPayload, "idem-key-1", ct);
        Assert.Equal(rt1.InvocationId, rt1Replay.InvocationId);
        Assert.Equal(2, spiderCallsExecuted); // Cached, did not re-invoke spiders!

        // Different payload with same Idempotency-Key -> 409 Conflict!
        byte[] rtDifferent = JsonSerializer.SerializeToUtf8Bytes(new { query = "optics", includeEnrichment = true });
        await Assert.ThrowsAsync<PlatformConflictException>(() => svc.ExecuteRealtimeExtractAsync(authA, rtDifferent, "idem-key-1", ct));

        // 10. Atomic race test for the LAST remaining daily quota unit (used=1 out of dailyQuota=2 -> strictly 1 succeeds, 1 throws 429!)
        byte[] racePayload1 = JsonSerializer.SerializeToUtf8Bytes(new { query = "racer-1", includeEnrichment = false });
        byte[] racePayload2 = JsonSerializer.SerializeToUtf8Bytes(new { query = "racer-2", includeEnrichment = false });
        Task<object>[] racers =
        [
            RunRaceAsync(() => svc.ExecuteRealtimeExtractAsync(authA, racePayload1, null, ct)),
            RunRaceAsync(() => svc.ExecuteRealtimeExtractAsync(authA, racePayload2, null, ct)),
        ];
        object[] outcomes = await Task.WhenAll(racers);
        Assert.Equal(1, outcomes.Count(o => o is RealtimeExtractResponseDto));
        Assert.Equal(1, outcomes.Count(o => o is PlatformRateLimitedException));

        // 11. AsyncRun (202 Accepted) + cross-customer isolation (403) + completion tracking
        AsyncJobAcceptedResponseDto job = await svc.SubmitAsyncJobAsync(authA, JsonSerializer.SerializeToUtf8Bytes(new { dataset = "courses" }), null, ct);
        Assert.Equal("Accepted", job.Status);
        Assert.DoesNotContain(gw.LastRunId!, JsonSerializer.Serialize(job), StringComparison.Ordinal);

        await Assert.ThrowsAsync<PlatformForbiddenException>(() => svc.GetAsyncJobStatusAsync(authB, job.RequestId, ct));
        await Assert.ThrowsAsync<PlatformForbiddenException>(() => svc.OpenAsyncJobAssetContentAsync(authB, job.RequestId, 1, ct));

        gw.MarkRunTerminal(gw.LastRunId!, "Succeeded");
        AsyncJobStatusResponseDto jobStatus = await svc.GetAsyncJobStatusAsync(authA, job.RequestId, ct);
        Assert.True(jobStatus.IsCompleted);
        Assert.NotNull(jobStatus.CompletedAtUtc);

        // 12. Calls summary separates accepted202 vs completed vs 429 vs errors
        ApiCallSummaryResponseDto summary = await svc.GetCallsSummaryAsync(Admin, appId: appA.AppId, ct: ct);
        Assert.True(summary.Accepted202Count >= 1);
        Assert.True(summary.CompletedCount >= 4); // stored + rt1 + rt1Replay + raceWinner + jobCompleted
        Assert.True(summary.RateLimited429Count >= 1);
        Assert.True(summary.Error5xxCount >= 1);

        // 13. Revoke key -> IMMEDIATELY rejected on very next call!
        await svc.RevokeKeyAsync(Admin, appA.AppId, createdKeyA.Key.KeyId, ct);
        await Assert.ThrowsAsync<PlatformUnauthorizedException>(() => svc.AuthenticateCustomerKeyAsync(createdKeyA.PlainSecretOnce, ct));

        // 14. Customer-scoped OpenAPI JSON requires valid auth for appId and excludes ALL /api/platform/v1/* and real keys!
        await Assert.ThrowsAsync<PlatformUnauthorizedException>(() => svc.BuildCustomerOpenApiDocumentJsonAsync(appId: appB.AppId, ct: ct));
        await Assert.ThrowsAsync<PlatformForbiddenException>(() => svc.BuildCustomerOpenApiDocumentJsonAsync(appId: appA.AppId, rawApiKey: createdKeyB.PlainSecretOnce, ct: ct));
        string docB = await svc.BuildCustomerOpenApiDocumentJsonAsync(appId: appB.AppId, rawApiKey: createdKeyB.PlainSecretOnce, ct: ct);
        Assert.Contains("/api/data/v1/catalog/items", docB, StringComparison.Ordinal);
        Assert.Contains("/api/data/v1/jobs", docB, StringComparison.Ordinal);
        Assert.DoesNotContain("/api/data/v1/realtime/extract", docB, StringComparison.Ordinal); // Not granted to appB!
        Assert.DoesNotContain("/api/platform/v1/", docB, StringComparison.Ordinal);
        Assert.DoesNotContain("mk_live_", docB, StringComparison.Ordinal);
        string docBAsAdmin = await svc.BuildCustomerOpenApiDocumentJsonAsync(appId: appB.AppId, rawApiKey: null, platformActor: Admin, ct: ct);
        Assert.Contains("/api/data/v1/catalog/items", docBAsAdmin, StringComparison.Ordinal);
        Assert.DoesNotContain("/api/data/v1/realtime/extract", docBAsAdmin, StringComparison.Ordinal);

        // 15. Real ICustomerCallMetricsReader wired into ClusterObservabilityService!
        ClusterObservabilityService obs = new(h.Repo, gw, gwProvider, callMetricsReader: new OpenApiCallMetricsReader(h.OpenApiRepo), ecommerceEnabled: false);
        DashboardOverviewDto dashboard = await obs.GetDashboardOverviewAsync(Admin, "tenant-a", ct);
        Assert.True(dashboard.Platform.CustomerRequestCount >= 6);
        Assert.True(dashboard.Governance.CustomerApiRequests >= 6);
        Assert.True(dashboard.Governance.CustomerApiErrors >= 2);
    }

    [Fact]
    public async Task P11_PG16_Http_ConcurrentQuotaRace_RateLimiter_And_ScalarCustomerDocs()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (_, string platformApiDll) = LocatePlatformApiBinary();
        string dbName = $"maguire_p11pg_{Guid.NewGuid():N}";
        string pgConn = await CreateEphemeralPgDatabaseAsync(dbName, ct);
        const string webhookSecret = "p11pg-webhook-secret-value";
        const string tokenSecret = "p11pg-jwt-signing-secret-32chars!!";
        string seedUsersJson = JsonSerializer.Serialize(new[]
        {
            new { username = "admin", displayName = "Admin", password = "Admin#Password1", role = "PlatformAdmin", tenantId = "tenant-a" },
            new { username = "op-a", displayName = "Op A", password = "OpA#Password1", role = "TenantOperator", tenantId = "tenant-a" },
            new { username = "analyst-a", displayName = "Analyst A", password = "AnalystA#Password1", role = "BusinessAnalyst", tenantId = "tenant-a" },
        });

        ProcessHandle? proc = null;
        try
        {
            proc = await StartPlatformApiProcessAsync(platformApiDll, pgConn, "http://127.0.0.1:19998", "unused", tokenSecret, webhookSecret, seedUsersJson, ct, ecommerceEnabled: false);
            using HttpClient admin = new() { BaseAddress = new Uri(proc.HttpUrl) };
            admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await LoginAsync(admin, "admin", "Admin#Password1", ct));

            using HttpClient opA = new() { BaseAddress = new Uri(proc.HttpUrl) };
            opA.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await LoginAsync(opA, "op-a", "OpA#Password1", ct));

            using HttpClient customer = new() { BaseAddress = new Uri(proc.HttpUrl) };

            // RBAC: TenantOperator cannot manage Open API clients/apps/calls
            Assert.Equal(HttpStatusCode.Forbidden, (await opA.GetAsync("/api/platform/v1/clients", ct)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await opA.GetAsync("/api/platform/v1/calls", ct)).StatusCode);

            // Create client & app & key & grants via real HTTP admin routes
            HttpResponseMessage cResp = await admin.PostAsJsonAsync("/api/platform/v1/clients", new { name = "PG Client A", clientId = "pg-cli-a", tenantId = "tenant-a" }, ct);
            Assert.Equal(HttpStatusCode.Created, cResp.StatusCode);

            HttpResponseMessage aResp = await admin.PostAsJsonAsync("/api/platform/v1/apps", new { clientId = "pg-cli-a", appId = "pg-app-a", name = "PG App A", tenantId = "tenant-a" }, ct);
            Assert.Equal(HttpStatusCode.Created, aResp.StatusCode);

            HttpResponseMessage kResp = await admin.PostAsJsonAsync("/api/platform/v1/apps/pg-app-a/keys", new { label = "live-key" }, ct);
            Assert.Equal(HttpStatusCode.Created, kResp.StatusCode);
            using JsonDocument kDoc = JsonDocument.Parse(await kResp.Content.ReadAsStringAsync(ct));
            string keyId = kDoc.RootElement.GetProperty("key").GetProperty("keyId").GetString()!;
            string plainKey = kDoc.RootElement.GetProperty("plainSecretOnce").GetString()!;
            Assert.StartsWith("mk_live_", plainKey, StringComparison.Ordinal);

            // Verify zero plaintext key in PG16 table
            await using (NpgsqlConnection pg = new(pgConn))
            {
                await pg.OpenAsync(ct);
                Assert.Equal(0L, await ExecuteScalarInt64Async(pg, "SELECT COUNT(*) FROM platform.api_keys WHERE secretsha256 = @p OR keyprefix = @p;", ct, ("p", plainKey)));
            }

            // Missing key -> 401
            Assert.Equal(HttpStatusCode.Unauthorized, (await customer.GetAsync("/api/data/v1/catalog/items", ct)).StatusCode);

            // Grant catalog.items with dailyQuota = 1, rateLimitPerMinute = 100
            (await admin.PutAsJsonAsync("/api/platform/v1/apps/pg-app-a/grants", new
            {
                grants = new[]
                {
                    new { endpointId = "data.catalog.items", version = "v1", enabled = true, rateLimitPerMinute = 100, dailyQuota = 1, monthlyQuota = 100, timeZoneId = "UTC", billOnFailure = false },
                    new { endpointId = "data.realtime.extract", version = "v1", enabled = true, rateLimitPerMinute = 1, dailyQuota = 100, monthlyQuota = 100, timeZoneId = "UTC", billOnFailure = false },
                },
            }, ct)).EnsureSuccessStatusCode();

            // 4 concurrent HTTP requests competing for the LAST 1 daily quota unit on real PG16!
            Task<HttpStatusCode>[] raceTasks = Enumerable.Range(0, 4).Select(async _ =>
            {
                using HttpRequestMessage req = new(HttpMethod.Get, "/api/data/v1/catalog/items");
                req.Headers.TryAddWithoutValidation("X-Maguire-Data-Key", plainKey);
                using HttpResponseMessage r = await customer.SendAsync(req, ct);
                return r.StatusCode;
            }).ToArray();
            HttpStatusCode[] statuses = await Task.WhenAll(raceTasks);
            Assert.Equal(1, statuses.Count(s => s == HttpStatusCode.OK));
            Assert.Equal(3, statuses.Count(s => s == HttpStatusCode.TooManyRequests));

            // Missing active DataSource -> 503 ServiceUnavailable with quota refunded (BillOnFailure=false),
            // while .NET built-in FixedWindowRateLimiter still rate-limits the 2nd request within 1 minute with 429!
            using (HttpRequestMessage rt1 = new(HttpMethod.Post, "/api/data/v1/realtime/extract") { Content = JsonContent.Create(new { query = "alpha", includeEnrichment = true }) })
            {
                rt1.Headers.TryAddWithoutValidation("X-Maguire-Data-Key", plainKey);
                Assert.Equal(HttpStatusCode.ServiceUnavailable, (await customer.SendAsync(rt1, ct)).StatusCode);
            }

            await using (NpgsqlConnection pgCheck = new(pgConn))
            {
                await pgCheck.OpenAsync(ct);
                Assert.Equal(0L, await ExecuteScalarInt64Async(
                    pgCheck,
                    "SELECT COALESCE(SUM(usedcount), 0) FROM platform.api_quota_usage WHERE appid = 'pg-app-a' AND endpointid = 'data.realtime.extract';",
                    ct));
            }

            using (HttpRequestMessage rt2 = new(HttpMethod.Post, "/api/data/v1/realtime/extract") { Content = JsonContent.Create(new { query = "beta", includeEnrichment = false }) })
            {
                rt2.Headers.TryAddWithoutValidation("X-Maguire-Data-Key", plainKey);
                Assert.Equal(HttpStatusCode.TooManyRequests, (await customer.SendAsync(rt2, ct)).StatusCode);
            }

            // OpenAPI customer JSON & Scalar UI verification (anonymous ?appId= MUST return 401; key/admin returns app-scoped doc!)
            Assert.Equal(HttpStatusCode.Unauthorized, (await customer.GetAsync("/openapi/customer-data-v1.json?appId=pg-app-a", ct)).StatusCode);
            HttpResponseMessage genericOpenApiResp = await customer.GetAsync("/openapi/customer-data-v1.json", ct);
            Assert.Equal(HttpStatusCode.OK, genericOpenApiResp.StatusCode);

            using HttpRequestMessage openApiReq = new(HttpMethod.Get, "/openapi/customer-data-v1.json?appId=pg-app-a");
            openApiReq.Headers.TryAddWithoutValidation("X-Maguire-Data-Key", plainKey);
            HttpResponseMessage openApiResp = await customer.SendAsync(openApiReq, ct);
            Assert.Equal(HttpStatusCode.OK, openApiResp.StatusCode);
            string openApiJson = await openApiResp.Content.ReadAsStringAsync(ct);
            Assert.Contains("/api/data/v1/catalog/items", openApiJson, StringComparison.Ordinal);
            Assert.Contains("/api/data/v1/realtime/extract", openApiJson, StringComparison.Ordinal);
            Assert.DoesNotContain("/api/data/v1/jobs", openApiJson, StringComparison.Ordinal);
            Assert.DoesNotContain("/api/platform/v1/", openApiJson, StringComparison.Ordinal);
            Assert.DoesNotContain(plainKey, openApiJson, StringComparison.Ordinal);

            HttpResponseMessage scalarResp = await customer.GetAsync("/scalar/customer?appId=pg-app-a", ct);
            Assert.Equal(HttpStatusCode.OK, scalarResp.StatusCode);
            string scalarHtml = await scalarResp.Content.ReadAsStringAsync(ct);
            Assert.Contains("customer-data-v1.json", scalarHtml, StringComparison.Ordinal);
            Assert.DoesNotContain(plainKey, scalarHtml, StringComparison.Ordinal);

            // Calls & Summary endpoints + Dashboard Overview DTO parity
            JsonElement callsPage = await GetJsonAsync(admin, "/api/platform/v1/calls?appId=pg-app-a", ct);
            Assert.True(callsPage.GetProperty("items").GetArrayLength() >= 6);
            JsonElement callsSummary = await GetJsonAsync(admin, "/api/platform/v1/calls/summary?appId=pg-app-a", ct);
            Assert.Equal(4, callsSummary.GetProperty("rateLimited429Count").GetInt64());
            Assert.Equal(1, callsSummary.GetProperty("completedCount").GetInt64());
            Assert.Equal(1, callsSummary.GetProperty("error5xxCount").GetInt64());

            JsonElement dash = await GetJsonAsync(admin, "/api/platform/v1/dashboard/overview", ct);
            Assert.True(dash.GetProperty("stages").TryGetProperty("onlineWorkers", out _));
            Assert.True(dash.GetProperty("governance").GetProperty("customerApiRequests").GetInt64() >= 6);
            Assert.True(dash.GetProperty("governance").GetProperty("customerApiErrors").GetInt64() >= 5);
            JsonElement trends = await GetJsonAsync(admin, "/api/platform/v1/dashboard/trends", ct);
            Assert.Equal(JsonValueKind.Array, trends.GetProperty("buckets").ValueKind);

            // Revoke key -> very next HTTP request immediately returns 401!
            (await admin.PostAsJsonAsync($"/api/platform/v1/apps/pg-app-a/keys/{keyId}/revoke", new { }, ct)).EnsureSuccessStatusCode();
            using (HttpRequestMessage afterRevoke = new(HttpMethod.Get, "/api/data/v1/catalog/items"))
            {
                afterRevoke.Headers.TryAddWithoutValidation("X-Maguire-Data-Key", plainKey);
                Assert.Equal(HttpStatusCode.Unauthorized, (await customer.SendAsync(afterRevoke, ct)).StatusCode);
            }
        }
        finally
        {
            if (proc is not null)
            {
                await proc.DisposeAsync();
            }

            await DropEphemeralPgDatabaseAsync(dbName);
        }
    }

    [Fact]
    public async Task DualRepo_LiveHost_Generic_AcademyCourse_P01_P14_And_P13_TwoRuntime_Isolation()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (string platformRoot, string hostDll, string platformApiDll, _) = LocateHostAndEcommerceBinaries();

        string dbA = $"maguire_acad_a_{Guid.NewGuid():N}";
        string dbB = $"maguire_acad_b_{Guid.NewGuid():N}";
        string dbPlat = $"maguire_acad_p_{Guid.NewGuid():N}";
        string pgA = await CreateEphemeralPgDatabaseAsync(dbA, ct);
        string pgB = await CreateEphemeralPgDatabaseAsync(dbB, ct);
        string pgPlat = await CreateEphemeralPgDatabaseAsync(dbPlat, ct);

        string tempRoot = Path.Combine(Path.GetTempPath(), $"maguire_acad_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        string pkgA = Path.Combine(tempRoot, "pkg_a");
        string pkgB = Path.Combine(tempRoot, "pkg_b");
        string spiderSrc = Path.Combine(tempRoot, "AcademyCoursePackage");
        string spiderDist = Path.Combine(tempRoot, "dist");
        Directory.CreateDirectory(pkgA);
        Directory.CreateDirectory(pkgB);
        Directory.CreateDirectory(spiderDist);

        const string apiKeyA = "acad-key-runtime-a";
        const string apiKeyB = "acad-key-runtime-b";
        const string webhookSecret = "acad-webhook-secret-123";
        const string tokenSecret = "acad-jwt-signing-secret-32chars!!!";
        string masterKey = Convert.ToBase64String(SHA256.HashData("acad-master-key-seed"u8));

        await using SyntheticAcademyServer academy = await SyntheticAcademyServer.StartAsync(ct);

        ProcessHandle? hostA = null;
        ProcessHandle? hostB = null;
        ProcessHandle? plat = null;

        try
        {
            // 1. Dynamically build & pack generic non-ecommerce 2-spider .spider archive!
            string archivePath = await BuildAndPackAcademyCoursePackageAsync(platformRoot, hostDll, spiderSrc, spiderDist, ct);
            Assert.True(File.Exists(archivePath));

            // 2. Start 2 independent live Maguire.Host instances (both will assign RunId = 1 in tenant-a!)
            string keysA = $"{apiKeyA}=tenant-a:true:spiders:write,policies:write,cluster:write,runs:write";
            string keysB = $"{apiKeyB}=tenant-a:true:spiders:write,policies:write,cluster:write,runs:write";
            hostA = await StartHostProcessAsync(hostDll, pgA, pkgA, keysA, academy.Authority, masterKey, ct, workerId: "worker-a");
            hostB = await StartHostProcessAsync(hostDll, pgB, pkgB, keysB, academy.Authority, masterKey, ct, workerId: "worker-b");

            string seedUsersJson = JsonSerializer.Serialize(new[]
            {
                new { username = "admin", displayName = "Admin", password = "Admin#Password1", role = "PlatformAdmin", tenantId = "tenant-a" },
                new { username = "analyst-a", displayName = "Analyst A", password = "AnalystA#Password1", role = "BusinessAnalyst", tenantId = "tenant-a" },
                new { username = "op-b", displayName = "Op B", password = "OpB#Password1", role = "TenantOperator", tenantId = "tenant-b" },
            });

            // 3. Start Platform API with Solutions:Ecommerce:Enabled = false (generic mode!)
            plat = await StartPlatformApiProcessAsync(platformApiDll, pgPlat, hostA.HttpUrl, apiKeyA, tokenSecret, webhookSecret, seedUsersJson, ct, ecommerceEnabled: false);

            using HttpClient admin = new() { BaseAddress = new Uri(plat.HttpUrl) };
            admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await LoginAsync(admin, "admin", "Admin#Password1", ct));

            using HttpClient analystA = new() { BaseAddress = new Uri(plat.HttpUrl) };
            analystA.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await LoginAsync(analystA, "analyst-a", "AnalystA#Password1", ct));

            using HttpClient opB = new() { BaseAddress = new Uri(plat.HttpUrl) };
            opB.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await LoginAsync(opB, "op-b", "OpB#Password1", ct));

            // P14: ecommerce routes disabled (404)
            Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/api/platform/v1/ecommerce/products", ct)).StatusCode);

            // P13: Register second runtime (runtime-b -> hostB) and verify connection tests!
            HttpResponseMessage regRtB = await admin.PostAsJsonAsync("/api/platform/v1/settings/runtimes", new
            {
                runtimeId = "runtime-b",
                name = "Host B",
                baseUrl = hostB.HttpUrl,
                authKind = "ApiKey",
                credential = apiKeyB,
                isEnabled = true,
            }, ct);
            Assert.Equal(HttpStatusCode.Created, regRtB.StatusCode);

            JsonElement testA = await PostEmptyJsonAsync(admin, "/api/platform/v1/settings/runtimes/default/test", ct);
            Assert.True(testA.GetProperty("healthy").GetBoolean());
            Assert.True(testA.GetProperty("capabilityFlags").GetProperty("supportsRunAssets").GetBoolean());
            JsonElement testB = await PostEmptyJsonAsync(admin, "/api/platform/v1/settings/runtimes/runtime-b/test", ct);
            Assert.True(testB.GetProperty("healthy").GetBoolean());

            // P03 -> F06: Upload .spider via multipart/form-data on BOTH runtimes and activate
            byte[] spiderBytes = await File.ReadAllBytesAsync(archivePath, ct);
            await UploadSpiderAsync(admin, spiderBytes, "academy.courses.spider", runtimeId: "default", activate: true, ct);
            await UploadSpiderAsync(admin, spiderBytes, "academy.courses.spider", runtimeId: "runtime-b", activate: true, ct);

            // P02: Logical catalog expands BOTH spiders (course.catalog & course.detail)!
            JsonElement catalog = await GetJsonAsync(admin, "/api/platform/v1/spiders/catalog", ct);
            string[] catalogSpiderIds = catalog.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("spiderId").GetString()!).ToArray();
            Assert.Contains("course.catalog", catalogSpiderIds);
            Assert.Contains("course.detail", catalogSpiderIds);

            // P08: Register authorized DataSource for loopback academy server
            (await admin.PostAsJsonAsync("/api/platform/v1/data-sources", new
            {
                dataSourceId = "ds-academy",
                tenantId = "tenant-a",
                name = "Synthetic Academy",
                allowedDomains = new[] { academy.Authority },
                maxConcurrency = 4,
                maxRequestsPerSecond = 50.0,
                protocolAuthorizationNote = "Authorized synthetic loopback Academy server.",
            }, ct)).EnsureSuccessStatusCode();

            // P04 -> F01 & P13: Launch Run on default (physics) AND runtime-b (history)
            string runAId = await LaunchAcademyRunAsync(admin, "default", academy.BaseUri, "physics", ct);
            string runBId = await LaunchAcademyRunAsync(admin, "runtime-b", academy.BaseUri, "history", ct);
            Assert.Equal(runAId, runBId); // Both hosts independently assigned RunId = 1!

            await WaitForRunStateWithRuntimeAsync(admin, "default", runAId, "Succeeded", TimeSpan.FromSeconds(30), ct);
            await WaitForRunStateWithRuntimeAsync(admin, "runtime-b", runBId, "Succeeded", TimeSpan.FromSeconds(30), ct);

            // P13 isolation check: switching X-Maguire-Runtime-Id must return completely isolated outputs!
            string resultsA = await GetRawWithRuntimeAsync(analystA, "default", $"/api/platform/v1/runs/{runAId}/results", ct);
            string resultsB = await GetRawWithRuntimeAsync(analystA, "runtime-b", $"/api/platform/v1/runs/{runBId}/results", ct);
            Assert.Contains("physics", resultsA, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("history", resultsA, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("history", resultsB, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("physics", resultsB, StringComparison.OrdinalIgnoreCase);

            // P10 -> F05: BusinessAnalyst reads assets & downloads attachment bytes; op-b gets 403!
            JsonElement assetsDoc = await GetJsonWithRuntimeAsync(analystA, "default", $"/api/platform/v1/runs/{runAId}/assets", ct);
            Assert.True(assetsDoc.GetProperty("referenceCount").GetInt64() >= 1);
            long refId = assetsDoc.GetProperty("items")[0].GetProperty("referenceId").GetInt64();
            byte[] assetBytes = await analystA.GetByteArrayAsync($"/api/platform/v1/runs/{runAId}/assets/{refId}/content", ct);
            Assert.Contains("Syllabus for physics", Encoding.UTF8.GetString(assetBytes), StringComparison.Ordinal);
            Assert.Equal(HttpStatusCode.Forbidden, (await opB.GetAsync($"/api/platform/v1/runs/{runAId}/assets/{refId}/content", ct)).StatusCode);

            // P05 -> F02: Create Plan, verify flat GET /plans fields, trigger manual Run, verify executions!
            (await admin.PostAsJsonAsync("/api/platform/v1/plans", new
            {
                planId = "plan-acad-daily",
                spiderId = "course.catalog",
                tenantId = "tenant-a",
                dataSourceId = "ds-academy",
                cronExpression = "0 6 * * *",
                timeZoneId = "UTC",
                enabled = true,
                targetOperation = "course.list",
                input = new { baseUri = academy.BaseUri, topic = "math" },
            }, ct)).EnsureSuccessStatusCode();

            JsonElement plansDoc = await GetJsonAsync(admin, "/api/platform/v1/plans", ct);
            JsonElement firstPlan = plansDoc.GetProperty("items")[0];
            Assert.Equal("plan-acad-daily", firstPlan.GetProperty("planId").GetString());
            Assert.Equal("Cron", firstPlan.GetProperty("scheduleKind").GetString());

            HttpResponseMessage triggerResp = await admin.PostAsJsonAsync("/api/platform/v1/plans/plan-acad-daily/trigger", new { }, ct);
            Assert.Equal(HttpStatusCode.Created, triggerResp.StatusCode);
            JsonElement execDoc = await GetJsonAsync(admin, "/api/platform/v1/plans/plan-acad-daily/executions", ct);
            Assert.Equal(JsonValueKind.Array, execDoc.GetProperty("items").ValueKind);

            // P07 / P08 / P09 -> F03 / F04: Verify frontend-aligned DTO properties
            JsonElement topo = await GetJsonAsync(admin, "/api/platform/v1/cluster/topology", ct);
            Assert.Equal(JsonValueKind.Array, topo.GetProperty("nodes").ValueKind);
            Assert.Equal(JsonValueKind.Array, topo.GetProperty("edges").ValueKind);
            string firstWorker = topo.GetProperty("workers")[0].GetProperty("workerId").GetString()!;
            JsonElement wAct = await GetJsonAsync(admin, $"/api/platform/v1/workers/{Uri.EscapeDataString(firstWorker)}/activity", ct);
            Assert.Equal(JsonValueKind.Array, wAct.GetProperty("loadedPackages").ValueKind);
            JsonElement snap = await GetJsonAsync(admin, "/api/platform/v1/resources/snapshot", ct);
            Assert.Equal(JsonValueKind.Array, snap.GetProperty("policies").ValueKind);
            Assert.Equal(JsonValueKind.Object, snap.GetProperty("http").ValueKind);
            Assert.Equal(JsonValueKind.Object, snap.GetProperty("browser").ValueKind);
            Assert.Equal(JsonValueKind.Object, snap.GetProperty("download").ValueKind);
            Assert.Equal(JsonValueKind.Array, snap.GetProperty("breakdowns").ValueKind);

            // P06: Launch a Run with a flaky topic (maxAttempts=1) -> fails into Dead -> verify /failures -> replay -> Succeeded!
            academy.FailTopicOnce("flaky-bio");
            string failRunId = await LaunchAcademyRunAsync(admin, "default", academy.BaseUri, "flaky-bio", ct, maxAttempts: 1);
            await WaitForRunTerminalWithDeadAsync(admin, "default", failRunId, TimeSpan.FromSeconds(30), ct);
            JsonElement failuresCurrent = await GetJsonAsync(admin, $"/api/platform/v1/failures?mode=current&runId={failRunId}", ct);
            Assert.True(failuresCurrent.GetProperty("items").GetArrayLength() >= 1);
            string deadTaskId = failuresCurrent.GetProperty("items")[0].GetProperty("taskId").GetString()!;
            (await admin.PostAsJsonAsync($"/api/platform/v1/tasks/{deadTaskId}/replay", new { reason = "upstream healed" }, ct)).EnsureSuccessStatusCode();
            await WaitForRunStateWithRuntimeAsync(admin, "default", failRunId, "Succeeded", TimeSpan.FromSeconds(30), ct);

            // P11 live end-to-end against real Maguire.Host!
            (await admin.PostAsJsonAsync("/api/platform/v1/clients", new { clientId = "c-live-1", name = "Live A", tenantId = "tenant-a" }, ct)).EnsureSuccessStatusCode();
            (await admin.PostAsJsonAsync("/api/platform/v1/clients", new { clientId = "c-live-2", name = "Live B", tenantId = "tenant-a" }, ct)).EnsureSuccessStatusCode();
            (await admin.PostAsJsonAsync("/api/platform/v1/apps", new { appId = "a-live-1", clientId = "c-live-1", name = "App Live 1", tenantId = "tenant-a" }, ct)).EnsureSuccessStatusCode();
            (await admin.PostAsJsonAsync("/api/platform/v1/apps", new { appId = "a-live-2", clientId = "c-live-2", name = "App Live 2", tenantId = "tenant-a" }, ct)).EnsureSuccessStatusCode();

            using JsonDocument kLive1 = JsonDocument.Parse(await (await admin.PostAsJsonAsync("/api/platform/v1/apps/a-live-1/keys", new { label = "k1" }, ct)).Content.ReadAsStringAsync(ct));
            using JsonDocument kLive2 = JsonDocument.Parse(await (await admin.PostAsJsonAsync("/api/platform/v1/apps/a-live-2/keys", new { label = "k2" }, ct)).Content.ReadAsStringAsync(ct));
            string secret1 = kLive1.RootElement.GetProperty("plainSecretOnce").GetString()!;
            string secret2 = kLive2.RootElement.GetProperty("plainSecretOnce").GetString()!;

            foreach (string appId in new[] { "a-live-1", "a-live-2" })
            {
                (await admin.PutAsJsonAsync($"/api/platform/v1/apps/{appId}/grants", new
                {
                    grants = new[]
                    {
                        new { endpointId = "data.catalog.items", version = "v1", enabled = true, dailyQuota = 100, monthlyQuota = 1000 },
                        new { endpointId = "data.realtime.extract", version = "v1", enabled = true, dailyQuota = 100, monthlyQuota = 1000 },
                        new { endpointId = "data.jobs.collect", version = "v1", enabled = true, dailyQuota = 100, monthlyQuota = 1000 },
                    },
                }, ct)).EnsureSuccessStatusCode();
            }

            using HttpClient cust = new() { BaseAddress = new Uri(plat.HttpUrl) };
            using (HttpRequestMessage sq = new(HttpMethod.Get, "/api/data/v1/catalog/items"))
            {
                sq.Headers.TryAddWithoutValidation("X-Maguire-Data-Key", secret1);
                Assert.Equal(HttpStatusCode.OK, (await cust.SendAsync(sq, ct)).StatusCode);
            }

            using (HttpRequestMessage jobReq = new(HttpMethod.Post, "/api/data/v1/jobs")
            {
                Content = JsonContent.Create(new { dataset = "courses", operation = "course.list", parameters = new { baseUri = academy.BaseUri, topic = "chemistry" } }),
            })
            {
                // Note: baseUri is forbidden inside customer body — test rejects it with 403!
                jobReq.Headers.TryAddWithoutValidation("X-Maguire-Data-Key", secret1);
                Assert.Equal(HttpStatusCode.Forbidden, (await cust.SendAsync(jobReq, ct)).StatusCode);
            }

            using (HttpRequestMessage rtLive = new(HttpMethod.Post, "/api/data/v1/realtime/extract")
            {
                Content = JsonContent.Create(new { query = "physics", includeEnrichment = true }),
            })
            {
                rtLive.Headers.TryAddWithoutValidation("X-Maguire-Data-Key", secret1);
                HttpResponseMessage rtResp = await cust.SendAsync(rtLive, ct);
                Assert.Equal(HttpStatusCode.OK, rtResp.StatusCode);
                string rtRaw = await rtResp.Content.ReadAsStringAsync(ct);
                using JsonDocument rtDoc = JsonDocument.Parse(rtRaw);
                Assert.Equal(2, rtDoc.RootElement.GetProperty("spiderInvocationsCount").GetInt32());
                string rtReqId = rtDoc.RootElement.GetProperty("requestId").GetString()!;

                // Verify real Invoke recorded real RunId + SecondaryRunIds + InvocationId on ApiCallLog (billed as 1 call!)
                JsonElement rtCalls = await GetJsonAsync(admin, $"/api/platform/v1/calls?appId=a-live-1&endpointId=data.realtime.extract", ct);
                JsonElement rtLog = rtCalls.GetProperty("items").EnumerateArray().First(i => i.GetProperty("requestId").GetString() == rtReqId);
                string diag = $"rtRaw={rtRaw}; rtLog={rtLog.GetRawText()}";
                Assert.True(!string.IsNullOrWhiteSpace(rtLog.GetProperty("runId").GetString()), diag);
                Assert.True(!string.IsNullOrWhiteSpace(rtLog.GetProperty("invocationId").GetString()), diag);
                Assert.True(rtLog.GetProperty("secondaryRunIds").GetArrayLength() >= 1, diag);
            }

            // Valid server-controlled async job submission (202 Accepted) -> poll until complete -> download syllabus asset -> cross-customer 403!
            string chemReqId;
            using (HttpRequestMessage validJobReq = new(HttpMethod.Post, "/api/data/v1/jobs")
            {
                Content = JsonContent.Create(new { dataset = "chemistry", referenceCode = "chem-101" }),
            })
            {
                validJobReq.Headers.TryAddWithoutValidation("X-Maguire-Data-Key", secret1);
                HttpResponseMessage jobResp = await cust.SendAsync(validJobReq, ct);
                string jobBody = await jobResp.Content.ReadAsStringAsync(ct);
                Assert.True(jobResp.StatusCode == HttpStatusCode.Accepted, $"Expected 202 Accepted for valid job, got {jobResp.StatusCode}: {jobBody}");
                using JsonDocument jobDoc = JsonDocument.Parse(jobBody);
                chemReqId = jobDoc.RootElement.GetProperty("requestId").GetString()!;
            }

            // Cross-customer status check MUST return 403 Forbidden
            using (HttpRequestMessage xCustStatus = new(HttpMethod.Get, $"/api/data/v1/jobs/{chemReqId}"))
            {
                xCustStatus.Headers.TryAddWithoutValidation("X-Maguire-Data-Key", secret2);
                Assert.Equal(HttpStatusCode.Forbidden, (await cust.SendAsync(xCustStatus, ct)).StatusCode);
            }

            JsonElement? completedJob = null;
            await WaitForConditionAsync(async () =>
            {
                using HttpRequestMessage pollReq = new(HttpMethod.Get, $"/api/data/v1/jobs/{chemReqId}");
                pollReq.Headers.TryAddWithoutValidation("X-Maguire-Data-Key", secret1);
                using HttpResponseMessage pollResp = await cust.SendAsync(pollReq, ct);
                if (!pollResp.IsSuccessStatusCode)
                {
                    return false;
                }

                using JsonDocument pollDoc = JsonDocument.Parse(await pollResp.Content.ReadAsStringAsync(ct));
                if (pollDoc.RootElement.GetProperty("isCompleted").GetBoolean())
                {
                    completedJob = pollDoc.RootElement.Clone();
                    return true;
                }

                return false;
            }, TimeSpan.FromSeconds(30), "live customer async job chemistry completion", ct);

            Assert.NotNull(completedJob);
            Assert.True(completedJob!.Value.GetProperty("assets").GetArrayLength() >= 1);
            string syllabusPath = completedJob.Value.GetProperty("assets")[0].GetProperty("downloadPath").GetString()!;
            using (HttpRequestMessage dlOwn = new(HttpMethod.Get, syllabusPath))
            {
                dlOwn.Headers.TryAddWithoutValidation("X-Maguire-Data-Key", secret1);
                HttpResponseMessage dlResp = await cust.SendAsync(dlOwn, ct);
                Assert.Equal(HttpStatusCode.OK, dlResp.StatusCode);
                Assert.Contains("Syllabus for chemistry", await dlResp.Content.ReadAsStringAsync(ct), StringComparison.Ordinal);
            }

            using (HttpRequestMessage dlOther = new(HttpMethod.Get, syllabusPath))
            {
                dlOther.Headers.TryAddWithoutValidation("X-Maguire-Data-Key", secret2);
                Assert.Equal(HttpStatusCode.Forbidden, (await cust.SendAsync(dlOther, ct)).StatusCode);
            }

            // Verify secret2 cannot impersonate missing job or admin endpoints
            using (HttpRequestMessage badJob = new(HttpMethod.Get, "/api/data/v1/jobs/req_nonexistent"))
            {
                badJob.Headers.TryAddWithoutValidation("X-Maguire-Data-Key", secret2);
                Assert.Equal(HttpStatusCode.NotFound, (await cust.SendAsync(badJob, ct)).StatusCode);
            }

            // Verify tenant-filtered /calls and /calls/summary
            JsonElement callSumA = await GetJsonAsync(admin, "/api/platform/v1/calls/summary?tenantId=tenant-a", ct);
            Assert.Equal(1, callSumA.GetProperty("accepted202Count").GetInt64());
            Assert.True(callSumA.GetProperty("completedCount").GetInt64() >= 3);
            JsonElement callSumB = await GetJsonAsync(admin, "/api/platform/v1/calls/summary?tenantId=tenant-b", ct);
            Assert.Equal(0, callSumB.GetProperty("totalCalls").GetInt64());
            JsonElement callsB = await GetJsonAsync(admin, "/api/platform/v1/calls?tenantId=tenant-b", ct);
            Assert.Equal(0, callsB.GetProperty("items").GetArrayLength());
        }
        finally
        {
            if (plat is not null)
            {
                await plat.DisposeAsync();
            }

            if (hostA is not null)
            {
                await hostA.DisposeAsync();
            }

            if (hostB is not null)
            {
                await hostB.DisposeAsync();
            }

            await DropEphemeralPgDatabaseAsync(dbPlat);
            await DropEphemeralPgDatabaseAsync(dbA);
            await DropEphemeralPgDatabaseAsync(dbB);
            PlatformTestHarness.DeleteDirectoryWithSqliteCleanup(tempRoot);
        }
    }

    [Fact]
    public async Task DualRepo_LiveHost_Sqlite_ReadPaths_And_OpenApi_Parity()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (_, string hostDll, string platformApiDll, _) = LocateHostAndEcommerceBinaries();
        string tempRoot = Path.Combine(Path.GetTempPath(), $"maguire_sq_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        string hostDb = Path.Combine(tempRoot, "host.db");
        string platDb = Path.Combine(tempRoot, "platform.db");
        string pkgDir = Path.Combine(tempRoot, "packages");
        Directory.CreateDirectory(pkgDir);

        const string runtimeApiKey = "sq-runtime-api-key";
        const string webhookSecret = "sq-webhook-secret-123";
        const string tokenSecret = "sq-jwt-signing-secret-32chars!!!!";
        string masterKey = Convert.ToBase64String(SHA256.HashData("sq-master-key-seed"u8));

        ProcessHandle? hostProc = null;
        ProcessHandle? platProc = null;

        try
        {
            int hostPort = AllocateFreeLoopbackPort();
            ProcessStartInfo hostPsi = new("dotnet",
            [
                "exec", hostDll, "serve",
                "--role", "all",
                "--storage", "sqlite",
                "--connection", $"Data Source={hostDb}",
                "--packages-root", pkgDir,
                "--host", "127.0.0.1",
                "--port", hostPort.ToString(CultureInfo.InvariantCulture),
                "--concurrency", "4",
                "--api-keys", $"{runtimeApiKey}=tenant-a:true:spiders:write,policies:write,cluster:write,runs:write",
                "--secret-master-key", masterKey,
                "--print-ready-json",
            ])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            hostPsi.Environment["MAGUIRE_SECRET_MASTER_KEY"] = masterKey;
            hostProc = await StartReadyProcessAsync(hostPsi, "Maguire.Host(sqlite)", ct);

            int platPort = AllocateFreeLoopbackPort();
            string seedUsersJson = JsonSerializer.Serialize(new[]
            {
                new { username = "admin", displayName = "Admin", password = "Admin#Password1", role = "PlatformAdmin", tenantId = "tenant-a" },
            });
            ProcessStartInfo platPsi = new("dotnet",
            [
                "exec", platformApiDll,
                "--urls", $"http://127.0.0.1:{platPort}",
                "--print-ready-json",
            ])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            platPsi.Environment["Platform__DbProvider"] = "sqlite";
            platPsi.Environment["Platform__ConnectionString"] = $"Data Source={platDb};Mode=ReadWriteCreate;Cache=Shared";
            platPsi.Environment["Platform__RuntimeBaseUrl"] = hostProc.HttpUrl;
            platPsi.Environment["Platform__RuntimeApiKey"] = runtimeApiKey;
            platPsi.Environment["Platform__TokenSigningSecret"] = tokenSecret;
            platPsi.Environment["Platform__WebhookSecret"] = webhookSecret;
            platPsi.Environment["Platform__SeedUsersJson"] = seedUsersJson;
            platPsi.Environment["Solutions__Ecommerce__Enabled"] = "false";
            platProc = await StartReadyProcessAsync(platPsi, "Maguire.Platform.Api(sqlite)", ct);

            using HttpClient admin = new() { BaseAddress = new Uri(platProc.HttpUrl) };
            admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await LoginAsync(admin, "admin", "Admin#Password1", ct));

            string[] paths =
            [
                "/api/platform/v1/dashboard/overview",
                "/api/platform/v1/dashboard/trends",
                "/api/platform/v1/spiders/catalog",
                "/api/platform/v1/packages",
                "/api/platform/v1/runs",
                "/api/platform/v1/plans",
                "/api/platform/v1/failures?mode=current",
                "/api/platform/v1/cluster/topology",
                "/api/platform/v1/resources/snapshot",
                "/api/platform/v1/open-api/endpoints",
                "/api/platform/v1/clients",
                "/api/platform/v1/apps",
                "/api/platform/v1/calls",
                "/api/platform/v1/calls/summary",
                "/api/platform/v1/settings/runtimes",
                "/api/platform/v1/settings/roles",
                "/api/platform/v1/settings/monitoring",
            ];
            foreach (string path in paths)
            {
                JsonElement doc = await GetJsonAsync(admin, path, ct);
                Assert.Equal(JsonValueKind.Object, doc.ValueKind);
            }

            Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/api/platform/v1/ecommerce/products", ct)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/scalar/customer", ct)).StatusCode);
        }
        finally
        {
            if (platProc is not null)
            {
                await platProc.DisposeAsync();
            }

            if (hostProc is not null)
            {
                await hostProc.DisposeAsync();
            }

            PlatformTestHarness.DeleteDirectoryWithSqliteCleanup(tempRoot);
        }
    }

    private static async Task<object> RunRaceAsync(Func<Task<RealtimeExtractResponseDto>> action)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return ex;
        }
    }

    private static async Task<string> BuildAndPackAcademyCoursePackageAsync(
        string platformRoot,
        string hostDll,
        string projectDir,
        string distDir,
        CancellationToken ct)
    {
        Directory.CreateDirectory(projectDir);
        string localFeed = Path.Combine(platformRoot, ".nuget-local");

        await File.WriteAllTextAsync(Path.Combine(projectDir, "NuGet.config"),
            $"""
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <packageSources>
                <clear />
                <add key="local-sdk" value="{localFeed}" />
                <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
              </packageSources>
            </configuration>
            """, ct).ConfigureAwait(false);

        await File.WriteAllTextAsync(Path.Combine(projectDir, "AcademyCoursePackage.csproj"),
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net11.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
                <LangVersion>15.0</LangVersion>
                <EnableDynamicLoading>true</EnableDynamicLoading>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Maguire.Sdk" Version="1.0.0" />
              </ItemGroup>
              <ItemGroup>
                <None Update="spider.json" CopyToOutputDirectory="PreserveNewest" />
              </ItemGroup>
            </Project>
            """, ct).ConfigureAwait(false);

        await File.WriteAllTextAsync(Path.Combine(projectDir, "spider.json"),
            """
            {
              "manifestVersion": 1,
              "packageId": "academy.courses",
              "version": "1.0.0",
              "sdkVersion": "1.0.0",
              "runtime": "managed",
              "entryAssembly": "AcademyCoursePackage.dll",
              "entryType": "Maguire.Sdk.Generated.GeneratedSpiderPackageRegistration_AcademyCoursePackage",
              "spiders": [
                { "id": "course.catalog", "operations": ["course.list"] },
                { "id": "course.detail", "operations": ["course.syllabus"] }
              ],
              "capabilities": ["http", "assets"]
            }
            """, ct).ConfigureAwait(false);

        await File.WriteAllTextAsync(Path.Combine(projectDir, "AcademySpiders.cs"),
            """
            using System.Text;
            using Maguire.Abstractions.Models;
            using Maguire.Sdk;

            namespace AcademyCoursePackage;

            public sealed record CourseListInput(string BaseUri, string Topic);
            public sealed record CourseSummaryDto(string Code, string Title, string Topic);

            [Spider("course.catalog")]
            public sealed class CourseCatalogSpider : Spider
            {
                [SpiderOperation("course.list", IsOpenApi = true, IsRetryable = true, Description = "Lists courses by topic and emits syllabus asset.")]
                public async ValueTask<CourseSummaryDto> ListAsync(CourseListInput input, SpiderContext context, CancellationToken ct)
                {
                    string url = $"{input.BaseUri.TrimEnd('/')}/api/courses?topic={Uri.EscapeDataString(input.Topic)}";
                    RequestTarget target = RequestTarget.ForSource(context.DefaultSourceId, url, context.Session.Id, context.DefaultAuthorizationScope);
                    using SpiderResponse resp = await context.Http.SendAsync(target, b => b.WithMethod("GET").WithRetryPolicy(RetryPolicy.None), ct).ConfigureAwait(false);
                    if (resp.StatusCode != 200)
                    {
                        throw new HttpRequestException($"Academy endpoint failed HTTP {resp.StatusCode}");
                    }

                    ReadOnlyMemory<byte> rawBytes = await resp.ReadBytesAsync(cancellationToken: ct).ConfigureAwait(false);
                    string text = Encoding.UTF8.GetString(rawBytes.Span);
                    byte[] syllabus = Encoding.UTF8.GetBytes($"Syllabus for {input.Topic}\n{text}");
                    await context.EmitAssetContentAsync(syllabus, "text/plain", $"{input.Topic}-syllabus.txt", businessKey: input.Topic, cancellationToken: ct).ConfigureAwait(false);
                    CourseSummaryDto dto = new($"{input.Topic.ToUpperInvariant()}-101", $"Intro to {input.Topic}", input.Topic);
                    await context.EmitResultAsync(dto, businessKey: input.Topic, cancellationToken: ct).ConfigureAwait(false);
                    return dto;
                }
            }

            [Spider("course.detail")]
            public sealed class CourseDetailSpider : Spider
            {
                [SpiderOperation("course.syllabus", IsOpenApi = true, IsRetryable = true, Description = "Fetches detailed course syllabus metadata.")]
                public async ValueTask<CourseSummaryDto> DetailAsync(CourseListInput input, SpiderContext context, CancellationToken ct)
                {
                    CourseSummaryDto dto = new($"{input.Topic.ToUpperInvariant()}-201", $"Advanced {input.Topic}", input.Topic);
                    await context.EmitResultAsync(dto, businessKey: $"{input.Topic}:detail", cancellationToken: ct).ConfigureAwait(false);
                    return dto;
                }
            }
            """, ct).ConfigureAwait(false);

        return await PackEcommerceSpiderAsync(hostDll, Path.Combine(projectDir, "AcademyCoursePackage.csproj"), distDir, ct).ConfigureAwait(false);
    }

    private static async Task UploadSpiderAsync(HttpClient client, byte[] bytes, string fileName, string runtimeId, bool activate, CancellationToken ct)
    {
        using MultipartFormDataContent form = new();
        ByteArrayContent fileContent = new(bytes);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(fileContent, "file", fileName);
        using HttpRequestMessage req = new(HttpMethod.Post, $"/api/platform/v1/packages/upload?activate={(activate ? "true" : "false")}") { Content = form };
        req.Headers.TryAddWithoutValidation("X-Maguire-Runtime-Id", runtimeId);
        using HttpResponseMessage resp = await client.SendAsync(req, ct);
        string body = await resp.Content.ReadAsStringAsync(ct);
        Assert.True(resp.IsSuccessStatusCode, $"Upload failed on {runtimeId}: {resp.StatusCode} {body}");
    }

    private static async Task<string> LaunchAcademyRunAsync(HttpClient client, string runtimeId, string baseUri, string topic, CancellationToken ct, int maxAttempts = 3)
    {
        using HttpRequestMessage req = new(HttpMethod.Post, "/api/platform/v1/runs")
        {
            Content = JsonContent.Create(new
            {
                spiderId = "course.catalog",
                tenantId = "tenant-a",
                dataSourceId = "ds-academy",
                sealInput = true,
                tasks = new[]
                {
                    new
                    {
                        kind = "Operation",
                        targetName = "course.list",
                        input = new { baseUri, topic },
                        businessKey = topic,
                        maxAttempts,
                    },
                },
            }),
        };
        req.Headers.TryAddWithoutValidation("X-Maguire-Runtime-Id", runtimeId);
        using HttpResponseMessage resp = await client.SendAsync(req, ct);
        string body = await resp.Content.ReadAsStringAsync(ct);
        Assert.True(resp.StatusCode == HttpStatusCode.Created, $"Launch failed on {runtimeId}: {resp.StatusCode} {body}");
        using JsonDocument doc = JsonDocument.Parse(body);
        return doc.RootElement.GetProperty("binding").GetProperty("runId").GetString()!;
    }

    private static async Task WaitForRunTerminalWithDeadAsync(HttpClient client, string runtimeId, string runId, TimeSpan timeout, CancellationToken ct)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow.Add(timeout);
        string? lastState = null;
        while (DateTimeOffset.UtcNow < deadline)
        {
            JsonElement prog = await GetJsonWithRuntimeAsync(client, runtimeId, $"/api/platform/v1/runs/{runId}/progress", ct);
            lastState = prog.GetProperty("state").GetString();
            if (string.Equals(lastState, "CompletedWithErrors", StringComparison.Ordinal) ||
                string.Equals(lastState, "Failed", StringComparison.Ordinal))
            {
                return;
            }

            await Task.Delay(150, ct);
        }

        throw new TimeoutException($"Timed out waiting for Run '{runId}' on '{runtimeId}' to reach CompletedWithErrors/Failed (lastState={lastState}).");
    }

    private static async Task WaitForRunStateWithRuntimeAsync(HttpClient client, string runtimeId, string runId, string expectedState, TimeSpan timeout, CancellationToken ct)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow.Add(timeout);
        string? lastState = null;
        while (DateTimeOffset.UtcNow < deadline)
        {
            JsonElement prog = await GetJsonWithRuntimeAsync(client, runtimeId, $"/api/platform/v1/runs/{runId}/progress", ct);
            lastState = prog.GetProperty("state").GetString();
            if (string.Equals(lastState, expectedState, StringComparison.Ordinal))
            {
                return;
            }

            await Task.Delay(150, ct);
        }

        throw new TimeoutException($"Timed out waiting for Run '{runId}' on '{runtimeId}' to reach '{expectedState}' (lastState={lastState}).");
    }

    private static async Task<JsonElement> GetJsonWithRuntimeAsync(HttpClient client, string runtimeId, string path, CancellationToken ct)
    {
        string raw = await GetRawWithRuntimeAsync(client, runtimeId, path, ct);
        using JsonDocument doc = JsonDocument.Parse(raw);
        return doc.RootElement.Clone();
    }

    private static async Task<string> GetRawWithRuntimeAsync(HttpClient client, string runtimeId, string path, CancellationToken ct)
    {
        using HttpRequestMessage req = new(HttpMethod.Get, path);
        req.Headers.TryAddWithoutValidation("X-Maguire-Runtime-Id", runtimeId);
        using HttpResponseMessage resp = await client.SendAsync(req, ct);
        string body = await resp.Content.ReadAsStringAsync(ct);
        Assert.True(resp.IsSuccessStatusCode, $"GET {path} [{runtimeId}] failed ({resp.StatusCode}): {body}");
        return body;
    }

    private static async Task<JsonElement> PostEmptyJsonAsync(HttpClient client, string path, CancellationToken ct)
    {
        using HttpResponseMessage resp = await client.PostAsync(path, null, ct);
        string body = await resp.Content.ReadAsStringAsync(ct);
        Assert.True(resp.IsSuccessStatusCode, $"POST {path} failed ({resp.StatusCode}): {body}");
        using JsonDocument doc = JsonDocument.Parse(body);
        return doc.RootElement.Clone();
    }

    private sealed class SyntheticAcademyServer : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly HashSet<string> _failOnce = new(StringComparer.OrdinalIgnoreCase);

        private SyntheticAcademyServer(WebApplication app, string baseUri, string authority)
        {
            _app = app;
            BaseUri = baseUri;
            Authority = authority;
        }

        public string BaseUri { get; }
        public string Authority { get; }

        public void FailTopicOnce(string topic)
        {
            lock (_failOnce)
            {
                _failOnce.Add(topic);
            }
        }

        public static async Task<SyntheticAcademyServer> StartAsync(CancellationToken ct)
        {
            WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            WebApplication app = builder.Build();
            SyntheticAcademyServer? holder = null;

            app.MapGet("/api/courses", (string topic) =>
            {
                if (holder is not null)
                {
                    lock (holder._failOnce)
                    {
                        if (holder._failOnce.Remove(topic))
                        {
                            return Microsoft.AspNetCore.Http.Results.StatusCode(503);
                        }
                    }
                }

                return Microsoft.AspNetCore.Http.Results.Ok(new { topic, courses = new[] { $"{topic}-101", $"{topic}-201" } });
            });

            await app.StartAsync(ct).ConfigureAwait(false);
            string baseUri = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First().TrimEnd('/');
            Uri parsed = new(baseUri);
            holder = new SyntheticAcademyServer(app, baseUri, $"{parsed.Host}:{parsed.Port}");
            return holder;
        }

        public async ValueTask DisposeAsync()
        {
            await _app.StopAsync(CancellationToken.None).ConfigureAwait(false);
            await _app.DisposeAsync().ConfigureAwait(false);
        }
    }

    private sealed class TempSqliteHarness : IDisposable
    {
        private readonly string _dir;
        public SqlSugarPlatformDbContext Db { get; }
        public SqlSugarPlatformRepository Repo { get; }
        public SqlSugarOpenApiRepository OpenApiRepo { get; }

        private TempSqliteHarness(string dir, SqlSugarPlatformDbContext db)
        {
            _dir = dir;
            Db = db;
            Repo = new SqlSugarPlatformRepository(db);
            OpenApiRepo = new SqlSugarOpenApiRepository(db);
        }

        public static async Task<TempSqliteHarness> CreateAsync(CancellationToken ct)
        {
            string dir = Path.Combine(Path.GetTempPath(), $"maguire_w3b_{Guid.NewGuid():N}");
            Directory.CreateDirectory(dir);
            string connStr = $"Data Source={Path.Combine(dir, "platform.db")};Mode=ReadWriteCreate;Cache=Shared";
            SqlSugarPlatformDbContext db = new(new PlatformDatabaseOptions { Provider = PlatformDbProvider.Sqlite, ConnectionString = connStr, EcommerceEnabled = false });
            TempSqliteHarness h = new(dir, db);
            await h.Repo.EnsureInitializedAsync(ct);
            return h;
        }

        public void Dispose()
        {
            Db.Dispose();
            PlatformTestHarness.DeleteDirectoryWithSqliteCleanup(_dir);
        }
    }

    private sealed class SingleGatewayProvider(IRuntimeControlGateway gateway) : IRuntimeGatewayProvider
    {
        public IRuntimeControlGateway GetGateway(string runtimeId) => gateway;
        public void Invalidate(string runtimeId) { }
        public Task<IReadOnlyList<string>> ListEnabledRuntimeIdsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<string>>(["default"]);
    }

    private sealed class TestRealtimeInvoker(
        Func<CustomerAuthContext, RealtimeExtractRequest, CancellationToken, Task<RealtimeSpiderInvocationOutcome>> handler) : IRealtimeSpiderInvoker
    {
        public Task<RealtimeSpiderInvocationOutcome> InvokeAsync(CustomerAuthContext caller, RealtimeExtractRequest request, CancellationToken ct = default) =>
            handler(caller, request, ct);
    }

    private sealed class FakeOpenApiGateway : IRuntimeControlGateway
    {
        private readonly Dictionary<string, RuntimeRunDto> _runs = new(StringComparer.Ordinal);
        private long _nextRunId = 100;
        public int CreatedRunCount { get; private set; }
        public string? LastRunId { get; private set; }

        public void MarkRunTerminal(string runId, string state)
        {
            if (_runs.TryGetValue(runId, out RuntimeRunDto? r))
            {
                _runs[runId] = r with { State = state, TerminalAtUtc = DateTimeOffset.UtcNow };
            }
        }

        public Task<HostCapabilitiesDto> GetCapabilitiesAsync(CancellationToken ct = default) =>
            Task.FromResult(new HostCapabilitiesDto("Maguire.Host", "net11.0", "sqlite", 11, "all", ["http/1.1"], [], false, false, false, false, false, false, false, false, false, false, JsonSerializer.SerializeToElement(new { })));
        public Task<RuntimeRunDto> CreateRunAsync(string tenantId, string solutionId, string spiderId, string? spiderVersion, bool sealInput, string? idempotencyKey, IReadOnlyList<RuntimeTaskSubmissionDto>? tasks, CancellationToken ct = default) =>
            CreateRunWithSourceAsync(tenantId, solutionId, spiderId, spiderVersion, sealInput, idempotencyKey, tasks, null, null, ct);
        public Task<RuntimeRunDto> CreateRunWithSourceAsync(string tenantId, string solutionId, string spiderId, string? spiderVersion, bool sealInput, string? idempotencyKey, IReadOnlyList<RuntimeTaskSubmissionDto>? tasks, string? sourceKind, string? planId, CancellationToken ct = default)
        {
            CreatedRunCount++;
            string id = Interlocked.Increment(ref _nextRunId).ToString(CultureInfo.InvariantCulture);
            LastRunId = id;
            RuntimeRunDto dto = new(id, tenantId, solutionId, spiderId, spiderId, spiderVersion ?? "1.0.0", "h", "Running", null, 1, 1, sealInput, tasks?.Count ?? 0, 0, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null, sourceKind, planId);
            _runs[id] = dto;
            return Task.FromResult(dto);
        }
        public Task<RuntimeRunDto?> GetRunAsync(string runId, CancellationToken ct = default) => Task.FromResult(_runs.TryGetValue(runId, out RuntimeRunDto? r) ? r : null);
        public Task<RuntimeRunProgressDto?> GetRunProgressAsync(string runId, CancellationToken ct = default) =>
            Task.FromResult<RuntimeRunProgressDto?>(new RuntimeRunProgressDto(runId, _runs.TryGetValue(runId, out var r) ? r.State : "Running", 1, 1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, true, 100, null, null));
        public Task<JsonElement> GetRunResultsAsync(string runId, string? cursor, int limit, string? businessKey, CancellationToken ct = default) => Task.FromResult(JsonSerializer.SerializeToElement(new { items = Array.Empty<object>() }));
        public Task<RuntimeRunAssetsPageDto> GetRunAssetsAsync(string runId, string? cursor = null, int limit = 50, CancellationToken ct = default) => Task.FromResult(new RuntimeRunAssetsPageDto(runId, [], null, false, 0, 0));
        public Task<RuntimeAssetContentHandle?> OpenRunAssetContentAsync(string runId, long referenceId, CancellationToken ct = default) => Task.FromResult<RuntimeAssetContentHandle?>(null);
        public Task<RuntimeMonitoringOverviewDto> GetMonitoringOverviewAsync(CancellationToken ct = default) => Task.FromResult(new RuntimeMonitoringOverviewDto(JsonSerializer.SerializeToElement(new { }), [], [], string.Empty));
        public Task<IReadOnlyList<RuntimeSpiderVersionDto>> ListSpidersAsync(string? packageId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<RuntimeSpiderVersionDto>>([]);
        public Task<RuntimeSpiderOperationsDto> GetSpiderOperationsAsync(string spiderId, string? version, CancellationToken ct = default) => Task.FromResult(new RuntimeSpiderOperationsDto(spiderId, spiderId, version ?? "1.0.0", "h", [], []));
        public Task<RuntimeResourcePolicyDto> UpsertResourcePolicyAsync(string scope, string scopeId, int maxConcurrency, double? maxRequestsPerSecond, long? maxBufferedBytes, long? expectedRevision, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeSpiderVersionDto> InstallSpiderAsync(string sourcePath, bool activate, string? activationMode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeSpiderVersionControlResultDto> ControlSpiderVersionAsync(string spiderId, string version, string action, string? activationMode, string? reason, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<JsonElement> SubmitRunTasksAsync(string runId, IReadOnlyList<RuntimeTaskSubmissionDto> tasks, bool seal, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<JsonElement> GetRunTasksAsync(string runId, string? cursor, int limit, string? state, string? businessKey, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<JsonElement> ControlRunAsync(string runId, string action, string? mode, long? expectedRevision, string? idempotencyKey, CancellationToken ct = default) => throw new NotSupportedException();
        public IAsyncEnumerable<RuntimeSseEventDto> StreamRunEventsAsync(string runId, long? lastEventId, bool once, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<RuntimeTaskAttemptDto>> GetTaskAttemptsAsync(string taskId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeTaskReplayDto> ReplayTaskAsync(string taskId, string? reason, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<JsonElement> CreatePlanAsync(CreateRuntimePlanRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<JsonElement> PatchPlanAsync(string planId, PatchRuntimePlanRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<JsonElement?> GetPlanAsync(string planId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<JsonElement> DrainWorkerAsync(string workerId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<JsonElement> CreateSubscriptionAsync(string subscriptionId, string tenantId, string kind, string destination, string? secretRef, string? eventTypeFilter, bool isActive, CancellationToken ct = default) => throw new NotSupportedException();
        public Task PutTenantSecretAsync(string tenantId, string secretRef, string secretValue, CancellationToken ct = default) => Task.CompletedTask;
        public Task<RuntimeRunsCatalogPageDto> QueryRunsAsync(string? tenantId = null, string? spiderId = null, string? spiderVersion = null, IReadOnlyList<string>? states = null, string? sourceKind = null, string? planId = null, DateTimeOffset? createdFromUtc = null, DateTimeOffset? createdToUtc = null, string? cursor = null, int limit = 50, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeRunsSummaryDto> GetRunsSummaryAsync(string? tenantId = null, string? spiderId = null, string? spiderVersion = null, IReadOnlyList<string>? states = null, string? sourceKind = null, string? planId = null, DateTimeOffset? createdFromUtc = null, DateTimeOffset? createdToUtc = null, IReadOnlyList<string>? spiderIds = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeFailuresCatalogPageDto> QueryFailuresAsync(string mode = "current", string? tenantId = null, string? runId = null, string? spiderId = null, string? businessKey = null, string? eventKind = null, DateTimeOffset? fromUtc = null, DateTimeOffset? toUtc = null, string? cursor = null, int limit = 50, bool includeSummary = true, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimePlansCatalogPageDto> QueryPlansAsync(string? tenantId = null, string? spiderId = null, bool? enabled = null, string? cursor = null, int limit = 50, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimePlanExecutionsPageDto> GetPlanExecutionsAsync(string planId, DateTimeOffset? fromUtc = null, DateTimeOffset? toUtc = null, string? cursor = null, int limit = 50, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeResourcesSnapshotDto> GetResourcesSnapshotAsync(string? scope = null, string? scopeId = null, string? tenantId = null, string? workerId = null, string? runId = null, string? stage = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeWorkerActivityResponseDto?> GetWorkerActivityAsync(string workerId, string? stage = null, string? spiderId = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeRunWorkersResponseDto> GetRunWorkersAsync(string runId, string? stage = null, string? spiderId = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeSpiderVersionDto> UploadSpiderPackageAsync(Stream packageStream, string fileName, bool activate = false, string? activationMode = null, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
