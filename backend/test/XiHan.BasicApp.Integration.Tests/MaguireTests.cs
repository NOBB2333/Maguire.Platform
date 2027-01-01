// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using XiHan.BasicApp.Integration.Tests.Infrastructure;
using XiHan.BasicApp.Maguire;
using XiHan.BasicApp.Maguire.Domain.Entities;
using XiHan.BasicApp.Maguire.Infrastructure;
using XiHan.BasicApp.Maguire.Jobs;
using XiHan.BasicApp.Maguire.Operations.MgPackages;
using XiHan.Framework.Persistence.SqlSugar;
using XiHan.Framework.Security.Abstractions.Permissions;

namespace XiHan.BasicApp.Integration.Tests;

/// <summary>
/// 验证 Maguire 能力包核心契约
/// </summary>
/// <remarks>
/// 覆盖运行域 SSRF 拦截与凭据安全、外部 OpenAPI 网关鉴权与原子配额、告警规则自动评估、属主租户隔离、统一成功率口径与模块开关
/// </remarks>
public sealed class MaguireTests : IDisposable
{
    private const string Admin = "maguire-admin";
    private static readonly string[] _fxColumns = ["baseCurrency", "quoteCurrency", "rate"];
    private static readonly string[] _fxSpiderIds = ["fx.spider"];
    private static readonly string[] _routingCreateZones = ["cn-east", "cn-north"];
    private static readonly string[] _routingBlankZone = ["   "];
    private static readonly string[] _routingDirtyZones = [" cn-east ", "CN-EAST", "ap-sg"];
    private static readonly string[] _routingExpectedZones = ["cn-east", "ap-sg"];
    private static readonly string[] _routingDirtyWorkers = [" w-1 ", "w-1", "w-2"];
    private static readonly string[] _routingExpectedWorkers = ["w-1", "w-2"];
    private static readonly int[] _eligiblePartitions = [0, 2, 5];

    private readonly TestDatabase _database = new();

    /// <inheritdoc />
    public void Dispose() => _database.Dispose();

    private async Task<BasicAppTestServer> StartAsync(
        Dictionary<string, string?>? settings = null,
        Action<Microsoft.AspNetCore.Builder.WebApplicationBuilder>? configure = null)
    {
        var server = await BasicAppTestServer.StartAsync(_database.ConnectionString, settings: settings, configure: configure);
        await server.SeedDefaultsAsync();
        await server.SeedAsync([],
        [
            .. MaguirePermissions.All.Select(static p => new PermissionGrant { Subject = GrantSubject.ForRole(Admin), Permission = p.Code }),
            .. MaguirePermissions.All.Select(static p => new PermissionGrant { Subject = GrantSubject.ForRole(Admin), Permission = p.Code, TenantId = "acme" }),
            .. MaguirePermissions.All.Select(static p => new PermissionGrant { Subject = GrantSubject.ForRole(Admin), Permission = p.Code, TenantId = "globex" }),
        ]);
        return server;
    }

    private static string Json(object value) => JsonSerializer.Serialize(value);

    private static Task<(HttpResponseMessage Response, JsonElement Body)> SendAsync(BasicAppTestServer server, HttpMethod method, string path, string? json, string token)
        => server.SendAsync(BasicAppTestServer.Request(method, path, json, token));

    [Fact]
    public async Task Runtimes_RejectMetadataSsrf_AndNeverEchoCredentials()
    {
        await using var server = await StartAsync();
        var admin = TestTokens.Issue("root", null, Admin);

        var (blocked, _) = await SendAsync(server, HttpMethod.Post, "/api/mg-runtimes", Json(new
        {
            runtimeCode = "ssrf-meta",
            name = "SSRF Metadata",
            baseUrl = "http://169.254.169.254/latest/meta-data",
            authKind = "bearer",
            credential = "secret-token-123",
            isEnabled = true,
        }), admin);
        Assert.Equal(HttpStatusCode.BadRequest, blocked.StatusCode);

        var (created, body) = await SendAsync(server, HttpMethod.Post, "/api/mg-runtimes", Json(new
        {
            runtimeCode = "prod-pg16",
            name = "Production PG16 Cluster",
            baseUrl = "https://maguire.internal.example:5080",
            authKind = "apikey",
            credential = "super-secret-runtime-key",
            isEnabled = true,
        }), admin);
        Assert.True(created.StatusCode == HttpStatusCode.Created, body.ToString());
        Assert.True(body.GetProperty("hasCredential").GetBoolean());
        Assert.DoesNotContain("super-secret-runtime-key", body.GetRawText(), StringComparison.Ordinal);

        var (listResp, listBody) = await SendAsync(server, HttpMethod.Post, "/api/mg-runtimes:list", Json(new { page = new { index = 1, size = 20 } }), admin);
        Assert.Equal(HttpStatusCode.OK, listResp.StatusCode);
        var runtimeItems = listBody.GetProperty("items").EnumerateArray().ToList();
        Assert.Single(runtimeItems);
        var runtimeId = runtimeItems[0].GetProperty("id").GetString()!;

        // Reject unsupported mtls authKind explicitly
        var (mtlsResp, _) = await SendAsync(server, HttpMethod.Post, "/api/mg-runtimes", Json(new
        {
            runtimeCode = "mtls-rt",
            name = "MTLS Runtime",
            baseUrl = "https://mtls.internal.example:5080",
            authKind = "mtls",
            isEnabled = true,
        }), admin);
        Assert.Equal(HttpStatusCode.BadRequest, mtlsResp.StatusCode);

        // Changing BaseUrl origin without providing a new credential must clear stored credential
        var (updatedOrigin, updatedOriginBody) = await SendAsync(server, HttpMethod.Put, $"/api/mg-runtimes/{runtimeId}", Json(new
        {
            id = runtimeId,
            name = "Production PG16 Cluster",
            baseUrl = "https://other-host.internal.example:5080",
            authKind = "apikey",
            isEnabled = true,
        }), admin);
        Assert.True(updatedOrigin.StatusCode == HttpStatusCode.OK, updatedOriginBody.ToString());
        Assert.False(updatedOriginBody.GetProperty("hasCredential").GetBoolean());

        // Write operations without explicit runtimeCode must fail closed with 400
        var (missingRtRun, _) = await SendAsync(server, HttpMethod.Post, "/api/mg-runs", Json(new
        {
            payloadJson = "{\"spiderId\":\"demo.spider\"}",
        }), admin);
        Assert.Equal(HttpStatusCode.BadRequest, missingRtRun.StatusCode);
    }

    [Fact]
    public async Task ServicesAndClients_EnforceForbiddenFields_RecordSixStageTimeline_AndProtectKeys()
    {
        await using var server = await StartAsync();
        var admin = TestTokens.Issue("root", null, Admin);

        var (rtResp, _) = await SendAsync(server, HttpMethod.Post, "/api/mg-runtimes", Json(new
        {
            runtimeCode = "cluster-a",
            name = "Cluster A",
            baseUrl = "https://cluster-a.example:5080",
            authKind = "none",
            isEnabled = true,
        }), admin);
        Assert.Equal(HttpStatusCode.Created, rtResp.StatusCode);

        var (svcResp, svcBody) = await SendAsync(server, HttpMethod.Post, "/api/mg-services", Json(new
        {
            endpointCode = "commerce.sku.extract",
            version = "v1",
            displayName = "SKU Realtime Price Extract",
            mode = "RealtimeInvoke",
            runtimeCode = "cluster-a",
            spiderId = "ecommerce.catalog",
            operationName = "sku.fetch",
            spiderVersion = "1.2.0",
            dataScopeJson = "{\"market\":\"cn\"}",
            fieldProjectionJson = "[\"sku\",\"price\"]",
            inputTemplateJson = "{}",
            timeoutMs = 15000,
            isEnabled = true,
        }), admin);
        Assert.True(svcResp.StatusCode == HttpStatusCode.Created, svcBody.ToString());
        var serviceId = svcBody.GetProperty("id").GetString()!;

        // Injecting forbidden customer control field targetUrl must be blocked with 400
        var (forbiddenResp, _) = await SendAsync(server, HttpMethod.Post, "/api/mg-services:sandbox-try", Json(new
        {
            serviceBindingId = serviceId,
            payloadJson = "{\"sku\":\"SKU-100\",\"targetUrl\":\"http://127.0.0.1:8080/admin\"}",
            dryRun = true,
        }), admin);
        Assert.Equal(HttpStatusCode.BadRequest, forbiddenResp.StatusCode);

        // Legitimate business field productUrl must pass dry-run and record a 6-stage fulfillment timeline
        var (okTry, okBody) = await SendAsync(server, HttpMethod.Post, "/api/mg-services:sandbox-try", Json(new
        {
            serviceBindingId = serviceId,
            payloadJson = "{\"sku\":\"SKU-100\",\"productUrl\":\"https://shop.example/item/100\"}",
            dryRun = true,
        }), admin);
        Assert.True(okTry.StatusCode == HttpStatusCode.OK, okBody.ToString());
        Assert.Equal(6, okBody.GetProperty("stages").GetArrayLength());
        var requestId = okBody.GetProperty("requestId").GetString()!;

        var (tlResp, tlBody) = await SendAsync(server, HttpMethod.Get, $"/api/mg-calls:timeline?requestId={Uri.EscapeDataString(requestId)}", null, admin);
        Assert.Equal(HttpStatusCode.OK, tlResp.StatusCode);
        Assert.Equal(6, tlBody.GetProperty("stages").GetArrayLength());

        // Merchant -> App -> One-time Key -> Rotate -> Revoke -> Grant
        var (clientResp, clientBody) = await SendAsync(server, HttpMethod.Post, "/api/mg-clients", Json(new
        {
            clientCode = "merchant-a",
            name = "Merchant A Enterprise",
            contactEmail = "ops@merchant-a.example",
            billingPlan = "enterprise",
            isActive = true,
        }), admin);
        Assert.Equal(HttpStatusCode.Created, clientResp.StatusCode);
        var clientId = clientBody.GetProperty("id").GetString()!;

        var (appResp, appBody) = await SendAsync(server, HttpMethod.Post, "/api/mg-clients:create-app", Json(new
        {
            clientId,
            appCode = "merchant-a-price",
            name = "Price Compare App",
            runtimeCode = "cluster-a",
            targetTenantId = "tenant-a",
            isActive = true,
        }), admin);
        Assert.True(appResp.StatusCode == HttpStatusCode.OK, appBody.ToString());
        var appId = appBody.GetProperty("id").GetString()!;

        var (keyResp, keyBody) = await SendAsync(server, HttpMethod.Post, "/api/mg-clients:create-key", Json(new
        {
            appId,
            name = "Primary Key",
            expiresInDays = 90,
        }), admin);
        Assert.True(keyResp.StatusCode == HttpStatusCode.OK, keyBody.ToString());
        var plaintext = keyBody.GetProperty("plaintextKey").GetString()!;
        Assert.StartsWith("mgk_", plaintext, StringComparison.Ordinal);
        var keyId = keyBody.GetProperty("key").GetProperty("id").GetString()!;

        // Listing keys must never leak plaintext key
        var (keysListResp, keysListBody) = await SendAsync(server, HttpMethod.Get, $"/api/mg-clients:keys?appId={appId}&includeRevoked=true", null, admin);
        Assert.Equal(HttpStatusCode.OK, keysListResp.StatusCode);
        Assert.DoesNotContain(plaintext, keysListBody.GetRawText(), StringComparison.Ordinal);

        // Rotate key issues a new key and revokes old key
        var (rotResp, rotBody) = await SendAsync(server, HttpMethod.Post, "/api/mg-clients:rotate-key", Json(new { keyId, newName = "Rotated Key", expiresInDays = 90 }), admin);
        Assert.True(rotResp.StatusCode == HttpStatusCode.OK, rotBody.ToString());
        var rotatedKeyId = rotBody.GetProperty("key").GetProperty("id").GetString()!;
        Assert.NotEqual(keyId, rotatedKeyId);

        // Upsert grant
        var (grantResp, grantBody) = await SendAsync(server, HttpMethod.Post, "/api/mg-clients:upsert-grant", Json(new
        {
            appId,
            serviceBindingId = serviceId,
            rpmLimit = 120,
            dailyQuota = 5000,
            monthlyQuota = 100000,
            quotaTimeZone = "Asia/Shanghai",
            billOnFailure = false,
            allowedTenantsJson = "[\"tenant-a\"]",
            isEnabled = true,
        }), admin);
        Assert.True(grantResp.StatusCode == HttpStatusCode.OK, grantBody.ToString());
    }

    [Fact]
    public async Task ModuleToggle_WhenDisabled_ExcludesMaguireRoutesCleanly()
    {
        await using var server = await StartAsync(new Dictionary<string, string?> { ["BasicApp:Modules:Maguire:Enabled"] = "false" });
        var admin = TestTokens.Issue("root", null, Admin);

        var (resp, _) = await SendAsync(server, HttpMethod.Post, "/api/mg-runtimes:list", Json(new { page = new { index = 1, size = 10 } }), admin);
        Assert.Equal(HttpStatusCode.NotFound, resp.StatusCode);

        var (gwResp, _) = await server.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/api/open/v1/any-service"));
        Assert.Equal(HttpStatusCode.NotFound, gwResp.StatusCode);
    }

    [Fact]
    public async Task OpenGateway_EnforcesAuthRevocation_Validation_Projection_Idempotency_AndAtomicQuota()
    {
        var capturedBodies = new ConcurrentQueue<string>();
        var invokeCounter = 0;
        var runState = "Running";
        var invokeFail = false;

        var stub = new StubRuntimeHandler(async (req, body) =>
        {
            var path = req.RequestUri!.AbsolutePath;
            var query = req.RequestUri.Query;
            if (path.EndsWith("/invoke", StringComparison.Ordinal))
            {
                capturedBodies.Enqueue(body);
                Interlocked.Increment(ref invokeCounter);
                if (invokeFail)
                {
                    return (HttpStatusCode.OK, Json(new { invocationId = "inv-fail", runId = "run-fail", state = "Dead", errorCategory = "TARGET_BLOCKED", errorMessage = "Blocked" }));
                }

                return (HttpStatusCode.OK, Json(new { invocationId = "inv-1", runId = "run-rt-1", state = "Succeeded", output = new { sku = "SKU-1", price = 99, secretInternal = "hidden" } }));
            }

            if (path == "/v1/runs" && req.Method == HttpMethod.Get)
            {
                return (HttpStatusCode.OK, Json(new { items = new[] { new { runId = "run-stored-1", state = "Succeeded" } } }));
            }

            if (path == "/v1/runs" && req.Method == HttpMethod.Post)
            {
                capturedBodies.Enqueue(body);
                return (HttpStatusCode.Accepted, Json(new { runId = "run-async-1", state = "Queued" }));
            }

            if (path == "/v1/runs/run-async-1" && req.Method == HttpMethod.Get)
            {
                return (HttpStatusCode.OK, Json(new { runId = "run-async-1", state = runState, errorMessage = runState == "Failed" ? "boom" : null }));
            }

            if (path.StartsWith("/v1/runs/", StringComparison.Ordinal)
                && path.EndsWith("/results", StringComparison.Ordinal)
                && req.Method == HttpMethod.Get)
            {
                _ = query;
                return (HttpStatusCode.OK, Json(new
                {
                    items = new[]
                    {
                        new { market = "cn", sku = "SKU-1", price = 99, secretInternal = "nope" },
                        new { market = "us", sku = "SKU-2", price = 199, secretInternal = "nope" },
                    },
                }));
            }

            await Task.CompletedTask;
            return (HttpStatusCode.NotFound, Json(new { error = "not_found" }));
        });

        await using var server = await StartAsync(configure: builder =>
        {
            builder.Services.AddHttpClient(MaguireRuntimeGateway.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => stub);
        });

        var admin = TestTokens.Issue("root", null, Admin);
        Assert.Equal(HttpStatusCode.Created, (await SendAsync(server, HttpMethod.Post, "/api/mg-runtimes", Json(new
        {
            runtimeCode = "gw-rt",
            name = "Gateway Runtime",
            baseUrl = "https://gw-rt.example:5080",
            authKind = "none",
            isEnabled = true,
        }), admin)).Response.StatusCode);

        // Create RealtimeInvoke, StoredQuery, and AsyncJob bindings
        var (_, rtSvc) = await SendAsync(server, HttpMethod.Post, "/api/mg-services", Json(new
        {
            endpointCode = "sku.realtime",
            version = "v1",
            displayName = "Realtime SKU",
            mode = "RealtimeInvoke",
            runtimeCode = "gw-rt",
            spiderId = "shop.spider",
            operationName = "sku.get",
            dataScopeJson = "{\"market\":\"cn\"}",
            fieldProjectionJson = "[\"sku\",\"price\"]",
            inputTemplateJson = "{\"currency\":\"CNY\",\"market\":\"override-me\"}",
            timeoutMs = 5000,
            isEnabled = true,
        }), admin);
        var rtSvcId = rtSvc.GetProperty("id").GetString()!;

        var (_, sqSvc) = await SendAsync(server, HttpMethod.Post, "/api/mg-services", Json(new
        {
            endpointCode = "sku.stored",
            version = "v1",
            displayName = "Stored SKU",
            mode = "StoredQuery",
            runtimeCode = "gw-rt",
            spiderId = "shop.spider",
            operationName = "sku.list",
            dataScopeJson = "{\"market\":\"cn\"}",
            fieldProjectionJson = "[\"sku\",\"price\"]",
            inputTemplateJson = "{}",
            timeoutMs = 5000,
            isEnabled = true,
        }), admin);
        var sqSvcId = sqSvc.GetProperty("id").GetString()!;

        var (_, ajSvc) = await SendAsync(server, HttpMethod.Post, "/api/mg-services", Json(new
        {
            endpointCode = "sku.async",
            version = "v1",
            displayName = "Async SKU",
            mode = "AsyncJob",
            runtimeCode = "gw-rt",
            spiderId = "shop.spider",
            operationName = "sku.crawl",
            dataScopeJson = "{\"market\":\"cn\"}",
            fieldProjectionJson = "[\"sku\"]",
            inputTemplateJson = "{}",
            timeoutMs = 5000,
            isEnabled = true,
        }), admin);
        var ajSvcId = ajSvc.GetProperty("id").GetString()!;

        var (_, clientBody) = await SendAsync(server, HttpMethod.Post, "/api/mg-clients", Json(new { clientCode = "gw-cli", name = "GW Client", isActive = true }), admin);
        var clientId = clientBody.GetProperty("id").GetString()!;
        var (_, app1Body) = await SendAsync(server, HttpMethod.Post, "/api/mg-clients:create-app", Json(new { clientId, appCode = "app1", name = "App 1", runtimeCode = "gw-rt", targetTenantId = "tenant-a", isActive = true }), admin);
        var app1Id = app1Body.GetProperty("id").GetString()!;
        var (_, app2Body) = await SendAsync(server, HttpMethod.Post, "/api/mg-clients:create-app", Json(new { clientId, appCode = "app2", name = "App 2", runtimeCode = "gw-rt", targetTenantId = "tenant-a", isActive = true }), admin);
        var app2Id = app2Body.GetProperty("id").GetString()!;

        var (_, key1Body) = await SendAsync(server, HttpMethod.Post, "/api/mg-clients:create-key", Json(new { appId = app1Id, name = "K1" }), admin);
        var key1Id = key1Body.GetProperty("key").GetProperty("id").GetString()!;
        var key1 = key1Body.GetProperty("plaintextKey").GetString()!;
        var (_, key2Body) = await SendAsync(server, HttpMethod.Post, "/api/mg-clients:create-key", Json(new { appId = app2Id, name = "K2" }), admin);
        var key2 = key2Body.GetProperty("plaintextKey").GetString()!;

        // 1. Missing key -> 401 RFC 7807
        var (missingKeyResp, missingKeyBody) = await server.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/api/open/v1/sku.realtime") { Content = new StringContent("{}", Encoding.UTF8, "application/json") });
        Assert.Equal(HttpStatusCode.Unauthorized, missingKeyResp.StatusCode);
        Assert.Equal("MAGUIRE_AUTH_001", missingKeyBody.GetProperty("code").GetString());

        // 2. Missing grant -> 403
        var noGrantReq = new HttpRequestMessage(HttpMethod.Post, "/api/open/v1/sku.realtime") { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
        noGrantReq.Headers.Add(MaguireOpenGatewayEndpoints.ApiKeyHeader, key1);
        var (noGrantResp, _) = await server.SendAsync(noGrantReq);
        Assert.Equal(HttpStatusCode.Forbidden, noGrantResp.StatusCode);

        // Grant all 3 services (rtSvc has dailyQuota=3, rpmLimit=10, billOnFailure=false)
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(server, HttpMethod.Post, "/api/mg-clients:upsert-grant", Json(new { appId = app1Id, serviceBindingId = rtSvcId, rpmLimit = 10, dailyQuota = 3, monthlyQuota = 100, quotaTimeZone = "UTC", billOnFailure = false, allowedTenantsJson = "[\"tenant-a\"]", isEnabled = true }), admin)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(server, HttpMethod.Post, "/api/mg-clients:upsert-grant", Json(new { appId = app1Id, serviceBindingId = sqSvcId, rpmLimit = 10, dailyQuota = 10, monthlyQuota = 100, quotaTimeZone = "UTC", billOnFailure = false, allowedTenantsJson = "[\"tenant-a\"]", isEnabled = true }), admin)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(server, HttpMethod.Post, "/api/mg-clients:upsert-grant", Json(new { appId = app1Id, serviceBindingId = ajSvcId, rpmLimit = 10, dailyQuota = 10, monthlyQuota = 100, quotaTimeZone = "UTC", billOnFailure = false, allowedTenantsJson = "[\"tenant-a\"]", isEnabled = true }), admin)).Response.StatusCode);

        // 3. Disallowed X-Maguire-Tenant-Id -> 403
        var badTenantReq = new HttpRequestMessage(HttpMethod.Post, "/api/open/v1/sku.realtime") { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
        badTenantReq.Headers.Add(MaguireOpenGatewayEndpoints.ApiKeyHeader, key1);
        badTenantReq.Headers.Add(MaguireOpenGatewayEndpoints.TargetTenantHeader, "tenant-evil");
        var (badTenantResp, _) = await server.SendAsync(badTenantReq);
        Assert.Equal(HttpStatusCode.Forbidden, badTenantResp.StatusCode);

        // 4. Forbidden field -> 400 MAGUIRE_VALIDATION_002
        var badFieldReq = new HttpRequestMessage(HttpMethod.Post, "/api/open/v1/sku.realtime") { Content = new StringContent("{\"nested\":{\"targetUrl\":\"http://evil\"}}", Encoding.UTF8, "application/json") };
        badFieldReq.Headers.Add(MaguireOpenGatewayEndpoints.ApiKeyHeader, key1);
        var (badFieldResp, badFieldBody) = await server.SendAsync(badFieldReq);
        Assert.Equal(HttpStatusCode.BadRequest, badFieldResp.StatusCode);
        Assert.Equal(MaguireErrors.ForbiddenCustomerField, badFieldBody.GetProperty("code").GetString());

        // 5. RealtimeInvoke merges InputTemplate < Customer < locked DataScope and projects output
        var idemReq1 = new HttpRequestMessage(HttpMethod.Post, "/api/open/v1/sku.realtime") { Content = new StringContent("{\"sku\":\"SKU-1\",\"market\":\"us\"}", Encoding.UTF8, "application/json") };
        idemReq1.Headers.Add(MaguireOpenGatewayEndpoints.ApiKeyHeader, key1);
        idemReq1.Headers.Add(MaguireOpenGatewayEndpoints.IdempotencyKeyHeader, "order-1");
        var (rtResp1, rtBody1) = await server.SendAsync(idemReq1);
        Assert.Equal(HttpStatusCode.OK, rtResp1.StatusCode);
        var output = rtBody1.GetProperty("data").GetProperty("output");
        Assert.Equal("SKU-1", output.GetProperty("sku").GetString());
        Assert.False(output.TryGetProperty("secretInternal", out _));
        Assert.True(capturedBodies.TryDequeue(out var sentEnvelope));
        Assert.Contains("\"market\":\"cn\"", sentEnvelope, StringComparison.Ordinal);
        Assert.Contains("\"currency\":\"CNY\"", sentEnvelope, StringComparison.Ordinal);

        // 6. Idempotency replay does not double-charge or double-dispatch
        var idemReq2 = new HttpRequestMessage(HttpMethod.Post, "/api/open/v1/sku.realtime") { Content = new StringContent("{\"sku\":\"SKU-1\",\"market\":\"us\"}", Encoding.UTF8, "application/json") };
        idemReq2.Headers.Add(MaguireOpenGatewayEndpoints.ApiKeyHeader, key1);
        idemReq2.Headers.Add(MaguireOpenGatewayEndpoints.IdempotencyKeyHeader, "order-1");
        var (rtResp2, _) = await server.SendAsync(idemReq2);
        Assert.Equal(HttpStatusCode.OK, rtResp2.StatusCode);
        Assert.Equal("true", rtResp2.Headers.GetValues(MaguireOpenGatewayEndpoints.IdempotencyReplayedHeader).Single());
        Assert.Equal(1, invokeCounter);

        // 7. RealtimeInvoke Dead state triggers idempotent refund (usage remains 1 after failure!)
        invokeFail = true;
        var failReq = new HttpRequestMessage(HttpMethod.Post, "/api/open/v1/sku.realtime") { Content = new StringContent("{\"sku\":\"SKU-FAIL\"}", Encoding.UTF8, "application/json") };
        failReq.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", key1);
        var (failResp, _) = await server.SendAsync(failReq);
        Assert.Equal(HttpStatusCode.BadGateway, failResp.StatusCode);
        invokeFail = false;

        // 8. Concurrent atomic quota reservation: remaining daily quota is 2 (limit 3 - 1 used). Fire 5 concurrent calls -> exactly 2 succeed, 3 hit 429!
        var concurrentTasks = Enumerable.Range(0, 5).Select(async i =>
        {
            var r = new HttpRequestMessage(HttpMethod.Post, "/api/open/v1/sku.realtime") { Content = new StringContent($"{{\"sku\":\"C-{i}\"}}", Encoding.UTF8, "application/json") };
            r.Headers.Add(MaguireOpenGatewayEndpoints.ApiKeyHeader, key1);
            var (resp, _) = await server.SendAsync(r);
            return resp.StatusCode;
        });
        var statuses = await Task.WhenAll(concurrentTasks);
        Assert.Equal(2, statuses.Count(s => s == HttpStatusCode.OK));
        Assert.Equal(3, statuses.Count(s => s == HttpStatusCode.TooManyRequests));

        // 9. StoredQuery (GET) applies DataScope filter & FieldProjection allowlist
        var sqReq = new HttpRequestMessage(HttpMethod.Get, "/api/open/v1/sku.stored");
        sqReq.Headers.Add(MaguireOpenGatewayEndpoints.ApiKeyHeader, key1);
        var (sqResp, sqBody) = await server.SendAsync(sqReq);
        Assert.Equal(HttpStatusCode.OK, sqResp.StatusCode);
        var sqItems = sqBody.GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        Assert.Single(sqItems);
        Assert.Equal("SKU-1", sqItems[0].GetProperty("sku").GetString());
        Assert.False(sqItems[0].TryGetProperty("secretInternal", out _));

        // 10. AsyncJob submit + cross-app isolation + terminal failure idempotent refund
        var ajReq = new HttpRequestMessage(HttpMethod.Post, "/api/open/v1/sku.async") { Content = new StringContent("{\"sku\":\"A-1\"}", Encoding.UTF8, "application/json") };
        ajReq.Headers.Add(MaguireOpenGatewayEndpoints.ApiKeyHeader, key1);
        var (ajResp, ajBody) = await server.SendAsync(ajReq);
        Assert.Equal(HttpStatusCode.Accepted, ajResp.StatusCode);
        var jobRequestId = ajBody.GetProperty("requestId").GetString()!;

        // Other app cannot poll this job
        var otherPoll = new HttpRequestMessage(HttpMethod.Get, $"/api/open/v1/jobs/{jobRequestId}");
        otherPoll.Headers.Add(MaguireOpenGatewayEndpoints.ApiKeyHeader, key2);
        var (otherPollResp, _) = await server.SendAsync(otherPoll);
        Assert.Equal(HttpStatusCode.NotFound, otherPollResp.StatusCode);

        // Terminal failure poll refunds once; second poll does NOT double-refund
        runState = "Failed";
        var poll1 = new HttpRequestMessage(HttpMethod.Get, $"/api/open/v1/jobs/{jobRequestId}");
        poll1.Headers.Add(MaguireOpenGatewayEndpoints.ApiKeyHeader, key1);
        var (poll1Resp, poll1Body) = await server.SendAsync(poll1);
        Assert.Equal(HttpStatusCode.OK, poll1Resp.StatusCode);
        Assert.True(poll1Body.GetProperty("refunded").GetBoolean());

        var poll2 = new HttpRequestMessage(HttpMethod.Get, $"/api/open/v1/jobs/{jobRequestId}");
        poll2.Headers.Add(MaguireOpenGatewayEndpoints.ApiKeyHeader, key1);
        var (poll2Resp, poll2Body) = await server.SendAsync(poll2);
        Assert.Equal(HttpStatusCode.OK, poll2Resp.StatusCode);
        Assert.False(poll2Body.GetProperty("refunded").GetBoolean());

        // 11. RPM rate limiter returns 429 + Retry-After (fresh grant on app2 with rpmLimit = 1)
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(server, HttpMethod.Post, "/api/mg-clients:upsert-grant", Json(new { appId = app2Id, serviceBindingId = sqSvcId, rpmLimit = 1, dailyQuota = 10, monthlyQuota = 100, quotaTimeZone = "UTC", billOnFailure = false, allowedTenantsJson = "[\"tenant-a\"]", isEnabled = true }), admin)).Response.StatusCode);
        var rpm1 = new HttpRequestMessage(HttpMethod.Get, "/api/open/v1/sku.stored");
        rpm1.Headers.Add(MaguireOpenGatewayEndpoints.ApiKeyHeader, key2);
        Assert.Equal(HttpStatusCode.OK, (await server.SendAsync(rpm1)).Response.StatusCode);
        var rpm2 = new HttpRequestMessage(HttpMethod.Get, "/api/open/v1/sku.stored");
        rpm2.Headers.Add(MaguireOpenGatewayEndpoints.ApiKeyHeader, key2);
        var (rpm2Resp, _) = await server.SendAsync(rpm2);
        Assert.Equal(HttpStatusCode.TooManyRequests, rpm2Resp.StatusCode);
        Assert.True(rpm2Resp.Headers.Contains("Retry-After"));

        // 12. Zero-cache instant revocation -> immediate 401
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(server, HttpMethod.Post, "/api/mg-clients:revoke-key", Json(new { keyId = key1Id }), admin)).Response.StatusCode);
        var revokedReq = new HttpRequestMessage(HttpMethod.Get, "/api/open/v1/sku.stored");
        revokedReq.Headers.Add(MaguireOpenGatewayEndpoints.ApiKeyHeader, key1);
        var (revokedResp, _) = await server.SendAsync(revokedReq);
        Assert.Equal(HttpStatusCode.Unauthorized, revokedResp.StatusCode);
    }

    [Fact]
    public async Task AlertEvaluator_OpensDeduplicates_AndAutoResolvesIncidents()
    {
        await using var server = await StartAsync();
        var admin = TestTokens.Issue("root", null, Admin);

        var (rtResp, rtBody) = await SendAsync(server, HttpMethod.Post, "/api/mg-runtimes", Json(new
        {
            runtimeCode = "alert-rt",
            name = "Alert Runtime",
            baseUrl = "https://alert-rt.example:5080",
            authKind = "none",
            isEnabled = true,
        }), admin);
        Assert.Equal(HttpStatusCode.Created, rtResp.StatusCode);
        var runtimeId = Guid.Parse(rtBody.GetProperty("id").GetString()!);

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(server, HttpMethod.Post, "/api/mg-alerts:create-rule", Json(new
        {
            runtimeCode = "alert-rt",
            name = "Runtime Down",
            ruleKind = "runtime_unreachable",
            severity = "critical",
            windowMinutes = 5,
            threshold = 1,
            notificationChannel = "email:ops@example.com",
            isEnabled = true,
        }), admin)).Response.StatusCode);

        // Set runtime unreachable in DB
        await SetRuntimeHealthAsync(server, runtimeId, "unreachable");

        var scopes = server.Services.GetRequiredService<IServiceScopeFactory>();
        var clock = server.Services.GetRequiredService<TimeProvider>();

        // Run #1 opens incident
        var r1 = await MaguireAlertEvaluatorJob.EvaluateAllAsync(scopes, clock, NullLogger.Instance, CancellationToken.None);
        Assert.True(r1.IsSuccess);
        // Run #2 deduplicates (still 1 incident, occurrenceCount == 2)
        var r2 = await MaguireAlertEvaluatorJob.EvaluateAllAsync(scopes, clock, NullLogger.Instance, CancellationToken.None);
        Assert.True(r2.IsSuccess);

        var (_, incBody) = await SendAsync(server, HttpMethod.Post, "/api/mg-alerts:incidents", Json(new { page = new { index = 1, size = 20 } }), admin);
        var items = incBody.GetProperty("items").EnumerateArray().ToList();
        Assert.Single(items);
        Assert.Equal("open", items[0].GetProperty("status").GetString());
        Assert.Equal(2, items[0].GetProperty("occurrenceCount").GetInt32());
        using (var payloadDoc = JsonDocument.Parse(items[0].GetProperty("payloadJson").GetString()!))
        {
            Assert.True(payloadDoc.RootElement.GetProperty("antiStormMerged").GetBoolean());
            Assert.Equal(5, payloadDoc.RootElement.GetProperty("windowMinutes").GetInt32());
            Assert.Equal("email:ops@example.com", payloadDoc.RootElement.GetProperty("notificationChannel").GetString());
            Assert.Equal("skipped_unconfigured", payloadDoc.RootElement.GetProperty("emailDispatchStatus").GetString());
        }

        // Recover runtime -> auto-resolve open incident
        await SetRuntimeHealthAsync(server, runtimeId, "healthy");
        var r3 = await MaguireAlertEvaluatorJob.EvaluateAllAsync(scopes, clock, NullLogger.Instance, CancellationToken.None);
        Assert.True(r3.IsSuccess);

        var (_, resolvedBody) = await SendAsync(server, HttpMethod.Post, "/api/mg-alerts:incidents", Json(new { page = new { index = 1, size = 20 } }), admin);
        var resolved = resolvedBody.GetProperty("items").EnumerateArray().Single();
        Assert.Equal("resolved", resolved.GetProperty("status").GetString());
        Assert.NotEqual(JsonValueKind.Null, resolved.GetProperty("resolvedAtUtc").ValueKind);
    }

    [Fact]
    public async Task PeriodicStatusReport_FiresOnce_SkipsWithinInterval_AndRecordsDigestAndDispatchStatus()
    {
        await using var server = await StartAsync();
        var admin = TestTokens.Issue("root", null, Admin);

        var (rtResp, rtBody) = await SendAsync(server, HttpMethod.Post, "/api/mg-runtimes", Json(new
        {
            runtimeCode = "status-rt",
            name = "Status Runtime",
            baseUrl = "https://status-rt.example:5080",
            authKind = "none",
            isEnabled = true,
        }), admin);
        Assert.Equal(HttpStatusCode.Created, rtResp.StatusCode);
        var runtimeId = Guid.Parse(rtBody.GetProperty("id").GetString()!);
        await SetRuntimeHealthAsync(server, runtimeId, "healthy");

        var (svcResp, svcBody) = await SendAsync(server, HttpMethod.Post, "/api/mg-services", Json(new
        {
            endpointCode = "status.svc",
            version = "v1",
            displayName = "Status Svc",
            mode = "RealtimeInvoke",
            runtimeCode = "status-rt",
            spiderId = "s1",
            operationName = "op1",
            isEnabled = true,
        }), admin);
        Assert.Equal(HttpStatusCode.Created, svcResp.StatusCode);
        var svcId = Guid.Parse(svcBody.GetProperty("id").GetString()!);

        var clock = server.Services.GetRequiredService<TimeProvider>();
        var now = clock.GetUtcNow();
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var uow = scope.ServiceProvider.GetRequiredService<SqlSugarUnitOfWork>();
            var bucketClient = uow.ConnectionFor(typeof(MgMetricBucket));
            var metricSeeds = new (string Name, double Value)[]
            {
                ("active_workers", 2),
                ("queue_wait_ms", 125.5),
                ("active_runs", 3),
                ("succeeded_tasks", 42),
                ("dead_tasks", 1),
            };
            foreach (var (name, value) in metricSeeds)
            {
                await bucketClient.Insertable(new MgMetricBucket
                {
                    Id = Guid.CreateVersion7(),
                    ConcurrencyStamp = Guid.NewGuid().ToString("N"),
                    OwnerTenantId = "platform",
                    RuntimeCode = "status-rt",
                    TargetTenantId = "default",
                    MetricName = name,
                    DimensionKey = "all",
                    BucketUtc = now.AddMinutes(-5),
                    SampleCount = 1,
                    LatestValue = value,
                    MinValue = value,
                    MaxValue = value,
                    DeltaValue = 0,
                }).ExecuteCommandAsync();
            }

            var callClient = uow.ConnectionFor(typeof(MgApiCallLog));
            await callClient.Insertable(new MgApiCallLog
            {
                Id = Guid.CreateVersion7(),
                ConcurrencyStamp = Guid.NewGuid().ToString("N"),
                OwnerTenantId = "platform",
                ServiceBindingId = svcId,
                RequestId = "sr-ok-1",
                EndpointCode = "status.svc",
                HttpStatus = 200,
                BusinessStatus = "succeeded",
                DurationMs = 15,
                OccurredAtUtc = now.AddMinutes(-10),
                CreatedAt = now.AddMinutes(-10),
            }).ExecuteCommandAsync();
            await callClient.Insertable(new MgApiCallLog
            {
                Id = Guid.CreateVersion7(),
                ConcurrencyStamp = Guid.NewGuid().ToString("N"),
                OwnerTenantId = "platform",
                ServiceBindingId = svcId,
                RequestId = "sr-fail-1",
                EndpointCode = "status.svc",
                HttpStatus = 500,
                BusinessStatus = "failed",
                DurationMs = 20,
                OccurredAtUtc = now.AddMinutes(-9),
                CreatedAt = now.AddMinutes(-9),
            }).ExecuteCommandAsync();
            await callClient.Insertable(new MgApiCallLog
            {
                Id = Guid.CreateVersion7(),
                ConcurrencyStamp = Guid.NewGuid().ToString("N"),
                OwnerTenantId = "platform",
                ServiceBindingId = svcId,
                RequestId = "sr-dry-1",
                EndpointCode = "status.svc",
                HttpStatus = 200,
                BusinessStatus = "dry-run",
                DurationMs = 5,
                OccurredAtUtc = now.AddMinutes(-8),
                CreatedAt = now.AddMinutes(-8),
            }).ExecuteCommandAsync();
        }

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(server, HttpMethod.Post, "/api/mg-alerts:create-rule", Json(new
        {
            runtimeCode = "status-rt",
            name = "Hourly Status Report",
            ruleKind = MaguireAlertEvaluatorJob.PeriodicStatusReportRuleKind,
            severity = "info",
            windowMinutes = 60,
            threshold = 0,
            notificationChannel = "webhook:http://169.254.169.254/latest|email:ops@example.com",
            isEnabled = true,
        }), admin)).Response.StatusCode);

        var scopes = server.Services.GetRequiredService<IServiceScopeFactory>();

        // Run #1: due immediately (no previous report)
        var r1 = await MaguireAlertEvaluatorJob.EvaluateAllAsync(scopes, clock, NullLogger.Instance, CancellationToken.None);
        Assert.True(r1.IsSuccess);

        // Run #2: within 60-minute interval -> skipped
        var r2 = await MaguireAlertEvaluatorJob.EvaluateAllAsync(scopes, clock, NullLogger.Instance, CancellationToken.None);
        Assert.True(r2.IsSuccess);

        var (_, incBody) = await SendAsync(server, HttpMethod.Post, "/api/mg-alerts:incidents", Json(new { page = new { index = 1, size = 20 } }), admin);
        var items = incBody.GetProperty("items").EnumerateArray().ToList();
        Assert.Single(items);
        var report = items[0];
        var reportId = Guid.Parse(report.GetProperty("id").GetString()!);
        Assert.Equal("resolved", report.GetProperty("status").GetString());
        Assert.NotEqual(JsonValueKind.Null, report.GetProperty("resolvedAtUtc").ValueKind);
        Assert.Equal("status_report:status-rt", report.GetProperty("targetKey").GetString());
        Assert.Equal(1, report.GetProperty("occurrenceCount").GetInt32());

        using (var payloadDoc = JsonDocument.Parse(report.GetProperty("payloadJson").GetString()!))
        {
            var root = payloadDoc.RootElement;
            Assert.Equal("periodic_status_report", root.GetProperty("ruleKind").GetString());
            Assert.Equal("status-rt", root.GetProperty("runtimeCode").GetString());
            Assert.Equal("healthy", root.GetProperty("healthState").GetString());
            Assert.Equal(60, root.GetProperty("intervalMinutes").GetInt32());
            Assert.Equal(2, root.GetProperty("windowCallsTotal").GetInt32());
            Assert.Equal(1, root.GetProperty("windowCallsFailed").GetInt32());
            Assert.Equal(50.0, root.GetProperty("failureRatePercent").GetDouble());
            Assert.Equal(2, root.GetProperty("activeWorkers").GetInt64());
            Assert.Equal(125.5, root.GetProperty("queueWaitMs").GetDouble());
            Assert.Equal(3, root.GetProperty("activeRuns").GetInt64());
            Assert.Equal(42, root.GetProperty("succeededTasks").GetInt64());
            Assert.Equal(1, root.GetProperty("deadTasks").GetInt64());
            Assert.Contains("运行域 status-rt 定时状态汇报（每 60 分钟）", root.GetProperty("summaryText").GetString(), StringComparison.Ordinal);
            Assert.Equal("invalid_url", root.GetProperty("webhookDispatchStatus").GetString());
            Assert.Equal("skipped_unconfigured", root.GetProperty("emailDispatchStatus").GetString());
            Assert.Equal(2, root.GetProperty("digest").GetProperty("windowCallsTotal").GetInt32());
        }

        // Backdate last report by 61 minutes -> Run #3 fires again and increments OccurrenceCount
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var uow = scope.ServiceProvider.GetRequiredService<SqlSugarUnitOfWork>();
            var client = uow.ConnectionFor(typeof(MgAlertIncident));
            var entity = await client.Queryable<MgAlertIncident>().Where(i => i.Id == reportId).FirstAsync();
            Assert.NotNull(entity);
            entity.LastOccurredAtUtc = now.AddMinutes(-61);
            await client.Updateable(entity).ExecuteCommandAsync();
        }

        var r3 = await MaguireAlertEvaluatorJob.EvaluateAllAsync(scopes, clock, NullLogger.Instance, CancellationToken.None);
        Assert.True(r3.IsSuccess);

        var (_, incBodyAfter) = await SendAsync(server, HttpMethod.Post, "/api/mg-alerts:incidents", Json(new { page = new { index = 1, size = 20 } }), admin);
        var updatedReport = incBodyAfter.GetProperty("items").EnumerateArray().Single();
        Assert.Equal("resolved", updatedReport.GetProperty("status").GetString());
        Assert.Equal(2, updatedReport.GetProperty("occurrenceCount").GetInt32());
    }

    [Fact]
    public async Task AlertEvaluator_WebhookChannel_DispatchesOnceAndPreservesStatusOnMerge()
    {
        await using var server = await StartAsync();
        var admin = TestTokens.Issue("root", null, Admin);

        var (rtResp, rtBody) = await SendAsync(server, HttpMethod.Post, "/api/mg-runtimes", Json(new
        {
            runtimeCode = "wh-alert-rt",
            name = "Webhook Alert Runtime",
            baseUrl = "https://wh-alert-rt.example:5080",
            authKind = "none",
            isEnabled = true,
        }), admin);
        Assert.Equal(HttpStatusCode.Created, rtResp.StatusCode);
        var runtimeId = Guid.Parse(rtBody.GetProperty("id").GetString()!);
        await SetRuntimeHealthAsync(server, runtimeId, "unreachable");

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(server, HttpMethod.Post, "/api/mg-alerts:create-rule", Json(new
        {
            runtimeCode = "wh-alert-rt",
            name = "Webhook Runtime Down",
            ruleKind = "runtime_unreachable",
            severity = "critical",
            windowMinutes = 5,
            threshold = 1,
            notificationChannel = "webhook:http://metadata.google.internal/computeMetadata/v1|email:ops@example.com",
            isEnabled = true,
        }), admin)).Response.StatusCode);

        var scopes = server.Services.GetRequiredService<IServiceScopeFactory>();
        var clock = server.Services.GetRequiredService<TimeProvider>();

        Assert.True((await MaguireAlertEvaluatorJob.EvaluateAllAsync(scopes, clock, NullLogger.Instance, CancellationToken.None)).IsSuccess);
        Assert.True((await MaguireAlertEvaluatorJob.EvaluateAllAsync(scopes, clock, NullLogger.Instance, CancellationToken.None)).IsSuccess);

        var (_, incBody) = await SendAsync(server, HttpMethod.Post, "/api/mg-alerts:incidents", Json(new { page = new { index = 1, size = 20 } }), admin);
        var incident = incBody.GetProperty("items").EnumerateArray().Single();
        Assert.Equal("open", incident.GetProperty("status").GetString());
        Assert.Equal(2, incident.GetProperty("occurrenceCount").GetInt32());

        using var payloadDoc = JsonDocument.Parse(incident.GetProperty("payloadJson").GetString()!);
        Assert.True(payloadDoc.RootElement.GetProperty("antiStormMerged").GetBoolean());
        Assert.Equal("invalid_url", payloadDoc.RootElement.GetProperty("webhookDispatchStatus").GetString());
        Assert.Equal("skipped_unconfigured", payloadDoc.RootElement.GetProperty("emailDispatchStatus").GetString());
    }

    [Fact]
    public async Task OwnershipIsolation_AndUnifiedSuccessRate_AndUnknownPropertiesRejected()
    {
        await using var server = await StartAsync();
        var platform = TestTokens.Issue("root", null, Admin);
        var acme = TestTokens.Issue("acme-u", "acme", Admin);
        var globex = TestTokens.Issue("globex-u", "globex", Admin);

        // Platform creates a runtime + service binding
        var (_, pRtBody) = await SendAsync(server, HttpMethod.Post, "/api/mg-runtimes", Json(new { runtimeCode = "plat-rt", name = "Plat", baseUrl = "https://plat.example", authKind = "none", isEnabled = true }), platform);
        var pRtId = pRtBody.GetProperty("id").GetString()!;
        var (_, pSvcBody) = await SendAsync(server, HttpMethod.Post, "/api/mg-services", Json(new { endpointCode = "plat.svc", version = "v1", displayName = "Plat Svc", mode = "RealtimeInvoke", runtimeCode = "plat-rt", spiderId = "s1", operationName = "op1", isEnabled = true }), platform);
        var pSvcId = pSvcBody.GetProperty("id").GetString()!;

        // Tenant A (acme) creates its own runtime
        var (_, aRtBody) = await SendAsync(server, HttpMethod.Post, "/api/mg-runtimes", Json(new { runtimeCode = "acme-rt", name = "Acme", baseUrl = "https://acme.example", authKind = "none", isEnabled = true }), acme);
        var aRtId = aRtBody.GetProperty("id").GetString()!;

        // Platform only sees platform rows
        var (_, pList) = await SendAsync(server, HttpMethod.Post, "/api/mg-runtimes:list", Json(new { page = new { index = 1, size = 20 } }), platform);
        Assert.Equal(["plat-rt"], pList.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("runtimeCode").GetString()).ToList());

        // Tenant B (globex) sees platform row, CANNOT see Tenant A row, and CANNOT modify Tenant A or platform row
        var (_, gList) = await SendAsync(server, HttpMethod.Post, "/api/mg-runtimes:list", Json(new { page = new { index = 1, size = 20 } }), globex);
        Assert.Equal(["plat-rt"], gList.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("runtimeCode").GetString()).ToList());

        var (crossUpdate, _) = await SendAsync(server, HttpMethod.Put, $"/api/mg-runtimes/{aRtId}", Json(new { id = aRtId, name = "Hacked", baseUrl = "https://evil.example", authKind = "none", isEnabled = true }), globex);
        Assert.Equal(HttpStatusCode.NotFound, crossUpdate.StatusCode);

        var (platUpdateByTenant, _) = await SendAsync(server, HttpMethod.Put, $"/api/mg-runtimes/{pRtId}", Json(new { id = pRtId, name = "HackedPlat", baseUrl = "https://evil.example", authKind = "none", isEnabled = true }), globex);
        Assert.Equal(HttpStatusCode.NotFound, platUpdateByTenant.StatusCode);

        // Unknown JSON property on SandboxTryMgServiceRequest must return 400
        var (unknownPropResp, _) = await SendAsync(server, HttpMethod.Post, "/api/mg-services:sandbox-try", Json(new { serviceBindingId = pSvcId, payload = new { sku = "x" } }), platform);
        Assert.Equal(HttpStatusCode.BadRequest, unknownPropResp.StatusCode);

        // Record a dry-run call + seed one succeeded and one failed call; dashboard and summary must agree (exclude dry-run!)
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(server, HttpMethod.Post, "/api/mg-services:sandbox-try", Json(new { serviceBindingId = pSvcId, payloadJson = "{\"sku\":\"x\"}", dryRun = true }), platform)).Response.StatusCode);
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var uow = scope.ServiceProvider.GetRequiredService<SqlSugarUnitOfWork>();
            var now = DateTimeOffset.UtcNow;
            var client = uow.ConnectionFor(typeof(MgApiCallLog));
            await client.Insertable(new MgApiCallLog
            {
                Id = Guid.CreateVersion7(),
                ConcurrencyStamp = Guid.NewGuid().ToString("N"),
                OwnerTenantId = "platform",
                RequestId = "req-ok-1",
                EndpointCode = "plat.svc",
                HttpStatus = 200,
                BusinessStatus = "succeeded",
                DurationMs = 10,
                OccurredAtUtc = now,
                CreatedAt = now,
            }).ExecuteCommandAsync();
            await client.Insertable(new MgApiCallLog
            {
                Id = Guid.CreateVersion7(),
                ConcurrencyStamp = Guid.NewGuid().ToString("N"),
                OwnerTenantId = "platform",
                RequestId = "req-fail-1",
                EndpointCode = "plat.svc",
                HttpStatus = 502,
                BusinessStatus = "failed",
                DurationMs = 20,
                OccurredAtUtc = now,
                CreatedAt = now,
            }).ExecuteCommandAsync();
        }

        var (_, overview) = await SendAsync(server, HttpMethod.Get, "/api/mg-dashboard:overview", null, platform);
        var (_, summary) = await SendAsync(server, HttpMethod.Get, "/api/mg-calls:summary?hours=24", null, platform);
        Assert.Equal(2, overview.GetProperty("apiCalls24h").GetInt32());
        Assert.Equal(50.0, overview.GetProperty("apiSuccessRate24h").GetDouble());
        Assert.Equal(2, summary.GetProperty("totalCalls").GetInt32());
        Assert.Equal(50.0, summary.GetProperty("successRate").GetDouble());
    }

    [Fact]
    public async Task Traces_Datasets_Upload_EnrichedCalls_StoredQueryPayloadScope_AndPages()
    {
        var uploadedMultipart = false;
        var stub = new StubRuntimeHandler(async (req, _) =>
        {
            var path = req.RequestUri!.AbsolutePath;
            var query = req.RequestUri.Query;

            if (path == "/v1/runs/run-tr-1/requests" && req.Method == HttpMethod.Get)
            {
                return (HttpStatusCode.OK, Json(new
                {
                    runId = "run-tr-1",
                    totalCount = 1,
                    items = new[]
                    {
                        new
                        {
                            exchangeId = "ex-1",
                            runId = "run-tr-1",
                            taskId = "task-1",
                            attemptEpoch = 1,
                            hopIndex = 0,
                            workerId = "worker-a",
                            scheme = "https",
                            method = "GET",
                            url = "https://example.com/fx",
                            originHost = "example.com",
                            finalUrl = "https://example.com/fx",
                            statusCode = 200,
                            requestBytes = 0,
                            responseContentType = "application/json",
                            responseBytes = 42,
                            startedAtUtc = "2026-12-30T00:00:00Z",
                            completedAtUtc = "2026-12-30T00:00:01Z",
                            admissionWaitMs = 5,
                            connectHeadersMs = 40,
                            bodyReadMs = 15,
                            durationMs = 60,
                        },
                    },
                }));
            }

            if (path == "/v1/tasks/task-1/requests" && req.Method == HttpMethod.Get)
            {
                return (HttpStatusCode.OK, Json(new
                {
                    totalCount = 1,
                    items = new[] { new { exchangeId = "ex-1", runId = "run-tr-1", taskId = "task-1", method = "GET", url = "https://example.com/fx", statusCode = 200 } },
                }));
            }

            if (path == "/v1/requests/ex-1" && req.Method == HttpMethod.Get)
            {
                return (HttpStatusCode.OK, Json(new
                {
                    exchangeId = "ex-1",
                    runId = "run-tr-1",
                    taskId = "task-1",
                    attemptEpoch = 1,
                    hopIndex = 0,
                    workerId = "worker-a",
                    workerIncarnation = "inc-1",
                    workerHost = "node-01",
                    workerIp = "10.0.0.1",
                    partitionId = 3,
                    scheme = "https",
                    method = "GET",
                    url = "https://example.com/fx",
                    originHost = "example.com",
                    finalUrl = "https://example.com/fx",
                    remoteIp = "93.184.216.34",
                    protocolVersion = "2.0",
                    requestHeaders = new Dictionary<string, string> { ["Accept"] = "application/json" },
                    requestContentType = "",
                    requestBytes = 0,
                    requestBody = "",
                    requestBodyTruncated = false,
                    statusCode = 200,
                    responseHeaders = new Dictionary<string, string> { ["Content-Type"] = "application/json" },
                    responseContentType = "application/json",
                    responseBytes = 42,
                    responseBody = "{\"rate\":7.25}",
                    responseBodyTruncated = false,
                    startedAtUtc = "2026-12-30T00:00:00Z",
                    completedAtUtc = "2026-12-30T00:00:01Z",
                    admissionWaitMs = 5,
                    connectHeadersMs = 40,
                    bodyReadMs = 15,
                    durationMs = 60,
                }));
            }

            if (path == "/v1/datasets" && req.Method == HttpMethod.Get)
            {
                return (HttpStatusCode.OK, Json(new
                {
                    database = new
                    {
                        engine = "PostgreSQL",
                        databaseName = "maguire_runtime",
                        schemaName = "datasets",
                        serverVersion = "PostgreSQL 16.4",
                        databaseSizeBytes = 12_582_912L,
                        datasetsTotalSizeBytes = 98_304L,
                        tableCount = 1,
                        totalRowCount = 12L,
                    },
                    items = new[]
                    {
                        new
                        {
                            schemaId = "fx_rate_v1",
                            tableName = "mg_ds_fx_rate_v1",
                            spiderId = "fx.spider",
                            packageId = "maguire.samples.fx-rates",
                            displayName = "FX Rates",
                            columns = _fxColumns,
                            rowCount = 12,
                            totalSizeBytes = 98_304L,
                            tableSizeBytes = 32_768L,
                            indexSizeBytes = 65_536L,
                            columnCount = 12,
                            latestRunId = "run-ok-2",
                            latestCollectedAtUtc = "2026-12-30T00:01:00Z",
                        },
                    },
                }));
            }

            if (path == "/v1/datasets/dictionary" && req.Method == HttpMethod.Get)
            {
                if (query.Contains("format=csv", StringComparison.OrdinalIgnoreCase))
                {
                    return (HttpStatusCode.OK, "table_name,column_name,data_type\nmg_ds_fx_rate_v1,baseCurrency,TEXT\n");
                }

                if (query.Contains("format=json", StringComparison.OrdinalIgnoreCase))
                {
                    return (HttpStatusCode.OK, Json(new { database = new { engine = "PostgreSQL" }, tables = Array.Empty<object>() }));
                }

                return (HttpStatusCode.OK, "# Maguire Physical Data Dictionary\n\n- `mg_ds_fx_rate_v1`\n");
            }

            if (path == "/v1/datasets/fx_rate_v1/records" && req.Method == HttpMethod.Get)
            {
                return (HttpStatusCode.OK, Json(new
                {
                    schemaId = "fx_rate_v1",
                    tableName = "mg_ds_fx_rate_v1",
                    spiderId = "fx.spider",
                    columns = _fxColumns,
                    totalCount = 1,
                    items = new[]
                    {
                        new
                        {
                            resultId = "res-1",
                            runId = "run-ok-2",
                            taskId = "task-1",
                            attemptEpoch = 1,
                            exchangeId = "ex-1",
                            businessKey = "USD-CNY",
                            collectedAtUtc = "2026-12-30T00:01:00Z",
                            payload = new { baseCurrency = "USD", quoteCurrency = "CNY", rate = 7.25 },
                        },
                    },
                }));
            }

            if (path == "/v1/datasets/fx_rate_v1/export" && req.Method == HttpMethod.Get)
            {
                var isCsv = query.Contains("format=csv", StringComparison.OrdinalIgnoreCase);
                return (HttpStatusCode.OK, isCsv ? "baseCurrency,quoteCurrency,rate\nUSD,CNY,7.25\n" : "{\"baseCurrency\":\"USD\",\"quoteCurrency\":\"CNY\",\"rate\":7.25}\n");
            }

            if (path == "/v1/packages/uploads" && req.Method == HttpMethod.Post)
            {
                uploadedMultipart = req.Content is MultipartFormDataContent;
                return (HttpStatusCode.Created, Json(new
                {
                    packageId = "fx.demo",
                    version = "2.0.0",
                    contentHash = "abc123",
                    spiderIds = _fxSpiderIds,
                    entryAssembly = "Fx.Demo.dll",
                    sdkVersion = "1.1.1",
                    state = "Active",
                    isDefaultActive = true,
                }));
            }

            if (path == "/v1/runs" && req.Method == HttpMethod.Get)
            {
                // First run failed and empty; second run succeeded and should be preferred!
                return (HttpStatusCode.OK, Json(new
                {
                    items = new[]
                    {
                        new { runId = "run-empty-failed", state = "Failed" },
                        new { runId = "run-ok-2", state = "CompletedWithErrors" },
                    },
                }));
            }

            if (path == "/v1/runs/run-ok-2/results" && req.Method == HttpMethod.Get)
            {
                return (HttpStatusCode.OK, Json(new
                {
                    items = new[]
                    {
                        new { resultId = "r1", payload = new { baseCurrency = "USD", rate = 7.25 } },
                        new { resultId = "r2", payload = new { baseCurrency = "EUR", rate = 7.9 } },
                    },
                }));
            }

            await Task.CompletedTask;
            return (HttpStatusCode.NotFound, Json(new { error = "not_found" }));
        });

        await using var server = await StartAsync(configure: builder =>
        {
            builder.Services.AddHttpClient(MaguireRuntimeGateway.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => stub);
        });

        var admin = TestTokens.Issue("root", null, Admin);
        Assert.Equal(HttpStatusCode.Created, (await SendAsync(server, HttpMethod.Post, "/api/mg-runtimes", Json(new
        {
            runtimeCode = "v2-rt",
            name = "V2 Runtime",
            baseUrl = "https://v2-rt.example:5080",
            authKind = "none",
            isEnabled = true,
        }), admin)).Response.StatusCode);

        // 1. Strong-typed traces
        var (byRunResp, byRunBody) = await SendAsync(server, HttpMethod.Get, "/api/mg-traces:by-run?runtimeCode=v2-rt&runId=run-tr-1", null, admin);
        Assert.True(byRunResp.StatusCode == HttpStatusCode.OK, byRunBody.ToString());
        Assert.Equal(1, byRunBody.GetProperty("totalCount").GetInt64());
        Assert.Equal("ex-1", byRunBody.GetProperty("items")[0].GetProperty("exchangeId").GetString());

        var (byTaskResp, byTaskBody) = await SendAsync(server, HttpMethod.Get, "/api/mg-traces:by-task?runtimeCode=v2-rt&taskId=task-1", null, admin);
        Assert.Equal(HttpStatusCode.OK, byTaskResp.StatusCode);
        Assert.Equal("ex-1", byTaskBody.GetProperty("items")[0].GetProperty("exchangeId").GetString());

        var (detailResp, detailBody) = await SendAsync(server, HttpMethod.Get, "/api/mg-traces/ex-1?runtimeCode=v2-rt", null, admin);
        Assert.True(detailResp.StatusCode == HttpStatusCode.OK, detailBody.ToString());
        Assert.Equal("node-01", detailBody.GetProperty("workerHost").GetString());
        Assert.Equal("application/json", detailBody.GetProperty("requestHeaders").GetProperty("Accept").GetString());
        Assert.Equal("{\"rate\":7.25}", detailBody.GetProperty("responseBody").GetString());

        // 2. Strong-typed dataset catalog, database overview, records, export and data dictionary
        var (dsResp, dsBody) = await SendAsync(server, HttpMethod.Get, "/api/mg-results:datasets?runtimeCode=v2-rt&spiderId=fx.spider&packageId=maguire.samples.fx-rates", null, admin);
        Assert.True(dsResp.StatusCode == HttpStatusCode.OK, dsBody.ToString());
        Assert.Equal("PostgreSQL", dsBody.GetProperty("database").GetProperty("engine").GetString());
        Assert.Equal("maguire_runtime", dsBody.GetProperty("database").GetProperty("databaseName").GetString());
        Assert.Equal(12_582_912L, dsBody.GetProperty("database").GetProperty("databaseSizeBytes").GetInt64());
        Assert.Equal(98_304L, dsBody.GetProperty("database").GetProperty("datasetsTotalSizeBytes").GetInt64());
        Assert.Equal("mg_ds_fx_rate_v1", dsBody.GetProperty("items")[0].GetProperty("tableName").GetString());
        Assert.Equal("maguire.samples.fx-rates", dsBody.GetProperty("items")[0].GetProperty("packageId").GetString());
        Assert.Equal(98_304L, dsBody.GetProperty("items")[0].GetProperty("totalSizeBytes").GetInt64());
        Assert.Equal(32_768L, dsBody.GetProperty("items")[0].GetProperty("tableSizeBytes").GetInt64());
        Assert.Equal(65_536L, dsBody.GetProperty("items")[0].GetProperty("indexSizeBytes").GetInt64());
        Assert.Equal(12, dsBody.GetProperty("items")[0].GetProperty("columnCount").GetInt32());

        var (dictMdResp, dictMdBody) = await SendAsync(server, HttpMethod.Get, "/api/mg-results:dataset-dictionary?runtimeCode=v2-rt&spiderId=fx.spider&format=markdown", null, admin);
        Assert.True(dictMdResp.StatusCode == HttpStatusCode.OK, dictMdBody.ToString());
        Assert.Equal("markdown", dictMdBody.GetProperty("format").GetString());
        Assert.Equal("maguire-dictionary-fx.spider.md", dictMdBody.GetProperty("fileName").GetString());
        Assert.Contains("Maguire Physical Data Dictionary", dictMdBody.GetProperty("content").GetString(), StringComparison.Ordinal);

        var (dictCsvResp, dictCsvBody) = await SendAsync(server, HttpMethod.Get, "/api/mg-results:dataset-dictionary?runtimeCode=v2-rt&format=csv", null, admin);
        Assert.True(dictCsvResp.StatusCode == HttpStatusCode.OK, dictCsvBody.ToString());
        Assert.Contains("mg_ds_fx_rate_v1,baseCurrency,TEXT", dictCsvBody.GetProperty("content").GetString(), StringComparison.Ordinal);

        var (recResp, recBody) = await SendAsync(server, HttpMethod.Get, "/api/mg-results:dataset-records?runtimeCode=v2-rt&schemaId=fx_rate_v1&latestOnly=true", null, admin);
        Assert.True(recResp.StatusCode == HttpStatusCode.OK, recBody.ToString());
        Assert.Equal("USD", recBody.GetProperty("items")[0].GetProperty("fields").GetProperty("baseCurrency").GetString());
        Assert.Equal("7.25", recBody.GetProperty("items")[0].GetProperty("fields").GetProperty("rate").GetString());

        var (expResp, expBody) = await SendAsync(server, HttpMethod.Get, "/api/mg-results:dataset-export?runtimeCode=v2-rt&schemaId=fx_rate_v1&format=csv", null, admin);
        Assert.True(expResp.StatusCode == HttpStatusCode.OK, expBody.ToString());
        Assert.Contains("USD,CNY,7.25", expBody.GetProperty("content").GetString(), StringComparison.Ordinal);

        // 3. Direct multipart package upload proxy
        var fakeSpiderBytes = Convert.ToBase64String(Encoding.UTF8.GetBytes("PK\x03\x04fake-spider"));
        var (upResp, upBody) = await SendAsync(server, HttpMethod.Post, "/api/mg-packages:upload", Json(new
        {
            runtimeCode = "v2-rt",
            fileName = "fx.demo.spider",
            base64Content = fakeSpiderBytes,
            activate = true,
        }), admin);
        Assert.True(upResp.StatusCode == HttpStatusCode.OK, upBody.ToString());
        Assert.True(uploadedMultipart);
        Assert.Equal("fx.demo", upBody.GetProperty("package").GetProperty("packageCode").GetString());
        Assert.Equal("2.0.0", upBody.GetProperty("package").GetProperty("version").GetString());
        Assert.True(upBody.GetProperty("package").GetProperty("isDefaultActive").GetBoolean());

        // 4. StoredQuery picks CompletedWithErrors run over newer Failed run & filters nested payload field
        var (_, svcBody) = await SendAsync(server, HttpMethod.Post, "/api/mg-services", Json(new
        {
            endpointCode = "fx.rates",
            version = "v1",
            displayName = "FX Rates Service",
            mode = "StoredQuery",
            runtimeCode = "v2-rt",
            spiderId = "fx.spider",
            operationName = "fx.list",
            dataScopeJson = "{\"baseCurrency\":\"USD\"}",
            fieldProjectionJson = "[]",
            inputTemplateJson = "{}",
            timeoutMs = 5000,
            isEnabled = true,
        }), admin);
        var svcId = svcBody.GetProperty("id").GetString()!;

        var (_, clientBody) = await SendAsync(server, HttpMethod.Post, "/api/mg-clients", Json(new { clientCode = "acme-fin", name = "Acme Finance", isActive = true }), admin);
        var clientId = clientBody.GetProperty("id").GetString()!;
        var (_, appBody) = await SendAsync(server, HttpMethod.Post, "/api/mg-clients:create-app", Json(new { clientId, appCode = "fx-bot", name = "FX Bot", runtimeCode = "v2-rt", targetTenantId = "t1", isActive = true }), admin);
        var appId = appBody.GetProperty("id").GetString()!;
        var (_, keyBody) = await SendAsync(server, HttpMethod.Post, "/api/mg-clients:create-key", Json(new { appId, name = "Key" }), admin);
        var key = keyBody.GetProperty("plaintextKey").GetString()!;
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(server, HttpMethod.Post, "/api/mg-clients:upsert-grant", Json(new { appId, serviceBindingId = svcId, rpmLimit = 60, dailyQuota = 100, monthlyQuota = 1000, quotaTimeZone = "UTC", billOnFailure = false, allowedTenantsJson = "[\"t1\"]", isEnabled = true }), admin)).Response.StatusCode);

        var gwReq = new HttpRequestMessage(HttpMethod.Get, "/api/open/v1/fx.rates");
        gwReq.Headers.Add(MaguireOpenGatewayEndpoints.ApiKeyHeader, key);
        gwReq.Headers.Add(MaguireOpenGatewayEndpoints.IdempotencyKeyHeader, "fx-idem-1");
        var (gwResp, gwBody) = await server.SendAsync(gwReq);
        Assert.Equal(HttpStatusCode.OK, gwResp.StatusCode);
        Assert.Equal("run-ok-2", gwBody.GetProperty("runId").GetString());
        var filteredItems = gwBody.GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        Assert.Single(filteredItems);
        Assert.Equal("USD", filteredItems[0].GetProperty("payload").GetProperty("baseCurrency").GetString());

        // 5. Enriched human-readable joins on mg-calls.list and mg-calls.reconciliation
        var (_, callsBody) = await SendAsync(server, HttpMethod.Post, "/api/mg-calls:list", Json(new { page = new { index = 1, size = 20 } }), admin);
        var callRow = callsBody.GetProperty("items")[0];
        Assert.Equal("acme-fin", callRow.GetProperty("clientCode").GetString());
        Assert.Equal("Acme Finance", callRow.GetProperty("clientName").GetString());
        Assert.Equal("fx-bot", callRow.GetProperty("appCode").GetString());
        Assert.Equal("FX Bot", callRow.GetProperty("appName").GetString());
        Assert.Equal("FX Rates Service", callRow.GetProperty("displayName").GetString());
        Assert.Contains("run-ok-2", callRow.GetProperty("responseBodyPreview").GetString(), StringComparison.Ordinal);

        var (_, reconBody) = await SendAsync(server, HttpMethod.Get, "/api/mg-calls:reconciliation", null, admin);
        var reconRow = reconBody.GetProperty("items")[0];
        Assert.Equal("acme-fin", reconRow.GetProperty("clientCode").GetString());
        Assert.Equal("fx-bot", reconRow.GetProperty("appCode").GetString());
        Assert.Equal("fx.rates", reconRow.GetProperty("endpointCode").GetString());
        Assert.Equal("FX Rates Service", reconRow.GetProperty("serviceDisplayName").GetString());

        // 6. Streamlined 4-group 11-page menu registration (Deliveries merged into Alerts, Runtimes merged into Cluster)
        Assert.Equal(11, MaguirePages.All.Count);
        Assert.Contains(MaguirePages.All, p => p.Code == "maguire.plans");
        Assert.Contains(MaguirePages.All, p => p.Code == "maguire.alerts");
        Assert.Contains(MaguirePages.All, p => p.Code == "maguire.cluster");
        Assert.DoesNotContain(MaguirePages.All, p => p.Code is "maguire.packages" or "maguire.failures" or "maguire.datasources" or "maguire.deliveries" or "maguire.runtimes");
        Assert.Equal(XiHan.BasicApp.Contracts.Pages.MenuDirectories.MaguireOps, MaguirePages.Alerts.Directory);
        Assert.Equal(XiHan.BasicApp.Contracts.Pages.MenuDirectories.MaguireOps, MaguirePages.Cluster.Directory);
    }

    [Fact]
    public async Task Overview_IsTopLevel_AndListPackages_AutoSyncsRuntimeAndActivates()
    {
        Assert.Null(MaguirePages.Overview.Directory);
        Assert.Equal(50, MaguirePages.Overview.Order);

        var runtimeOffline = false;
        var activatedPaths = new ConcurrentQueue<string>();

        var stub = new StubRuntimeHandler(async (req, _) =>
        {
            await Task.CompletedTask;
            var path = req.RequestUri!.AbsolutePath;
            if (runtimeOffline)
            {
                return (HttpStatusCode.InternalServerError, Json(new { error = "runtime_down" }));
            }

            if (path == "/v1/spiders" && req.Method == HttpMethod.Get)
            {
                return (HttpStatusCode.OK, Json(new
                {
                    items = new[]
                    {
                        new
                        {
                            packageId = "fx.demo",
                            version = "1.0.0",
                            contentHash = "hash-100",
                            sdkVersion = "1.1.0",
                            spiderIds = _fxSpiderIds,
                            state = "Active",
                            isDefaultActive = true,
                        },
                        new
                        {
                            packageId = "fx.demo",
                            version = "1.0.1",
                            contentHash = "hash-101",
                            sdkVersion = "1.1.1",
                            spiderIds = _fxSpiderIds,
                            state = "Loaded",
                            isDefaultActive = false,
                        },
                    },
                }));
            }

            if (path == "/v1/spiders/fx.demo/versions/1.0.1/activate" && req.Method == HttpMethod.Post)
            {
                activatedPaths.Enqueue(path);
                return (HttpStatusCode.OK, Json(new
                {
                    operationId = "op-activate-101",
                    status = "Completed",
                    packageId = "fx.demo",
                    version = "1.0.1",
                    contentHash = "hash-101",
                    state = "Active",
                    isDefaultActive = true,
                }));
            }

            return (HttpStatusCode.NotFound, Json(new { error = "not_found" }));
        });

        await using var server = await StartAsync(configure: builder =>
        {
            builder.Services.AddHttpClient(MaguireRuntimeGateway.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => stub);
        });

        var admin = TestTokens.Issue("root", null, Admin);
        Assert.Equal(HttpStatusCode.Created, (await SendAsync(server, HttpMethod.Post, "/api/mg-runtimes", Json(new
        {
            runtimeCode = "sync-rt",
            name = "Sync Runtime",
            baseUrl = "https://sync-rt.example:5080",
            authKind = "none",
            isEnabled = true,
        }), admin)).Response.StatusCode);

        // Read path MUST NOT synchronously hit remote runtimes (background MaguireMetricSamplerJob owns sync)
        var (beforeSyncResp, beforeSyncBody) = await SendAsync(server, HttpMethod.Post, "/api/mg-packages:list", Json(new
        {
            page = new { index = 1, size = 20 },
            filters = new[] { new { field = "runtimeCode", @operator = "eq", value = "sync-rt" } },
        }), admin);
        Assert.True(beforeSyncResp.StatusCode == HttpStatusCode.OK, beforeSyncBody.ToString());
        Assert.Empty(beforeSyncBody.GetProperty("items").EnumerateArray());

        // Background sync populates runtime-discovered versions into mg_spider_package
        await ListMgPackages.SyncEnabledRuntimesAsync(
            server.Services.GetRequiredService<IServiceScopeFactory>(),
            TestContext.Current.CancellationToken);

        var (listResp, listBody) = await SendAsync(server, HttpMethod.Post, "/api/mg-packages:list", Json(new
        {
            page = new { index = 1, size = 20 },
            filters = new[] { new { field = "runtimeCode", @operator = "eq", value = "sync-rt" } },
        }), admin);
        Assert.True(listResp.StatusCode == HttpStatusCode.OK, listBody.ToString());
        var items = listBody.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(2, items.Count);

        var pkg101 = items.Single(i => i.GetProperty("version").GetString() == "1.0.1");
        var pkg101Id = pkg101.GetProperty("id").GetString()!;
        Assert.Equal("loaded", pkg101.GetProperty("lifecycleState").GetString());
        Assert.False(pkg101.GetProperty("isDefaultActive").GetBoolean());

        // Activating the runtime-discovered package succeeds against /v1/spiders/{packageCode}/versions/{version}/activate
        var (actResp, actBody) = await SendAsync(server, HttpMethod.Post, $"/api/mg-packages/{pkg101Id}:activate", Json(new
        {
            id = pkg101Id,
            syncRuntime = true,
        }), admin);
        Assert.True(actResp.StatusCode == HttpStatusCode.OK, actBody.ToString());
        Assert.Equal("active", actBody.GetProperty("package").GetProperty("lifecycleState").GetString());
        Assert.True(actBody.GetProperty("package").GetProperty("isDefaultActive").GetBoolean());
        Assert.Contains("/v1/spiders/fx.demo/versions/1.0.1/activate", activatedPaths);

        // When runtime is unavailable, listing packages gracefully returns local rows without failing
        runtimeOffline = true;
        var (offlineResp, offlineBody) = await SendAsync(server, HttpMethod.Post, "/api/mg-packages:list", Json(new
        {
            page = new { index = 1, size = 20 },
            filters = new[] { new { field = "runtimeCode", @operator = "eq", value = "sync-rt" } },
        }), admin);
        Assert.True(offlineResp.StatusCode == HttpStatusCode.OK, offlineBody.ToString());
        Assert.Equal(2, offlineBody.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task PackageDocs_AndEnrichedDatasetMetadata_RoundTripThroughGateway()
    {
        var pngBytes = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        var readmeMarkdown = "# FX Demo Docs\n\nOverview content.";
        var guideMarkdown = "# Usage Guide\n\nStep 1.";

        var stub = new StubRawRuntimeHandler((req, _) =>
        {
            var path = req.RequestUri!.AbsolutePath;
            var query = req.RequestUri.Query;

            if (path == "/v1/spiders/fx.demo/versions/1.0.0/docs" && req.Method == HttpMethod.Get)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(Json(new
                    {
                        packageId = "fx.demo",
                        version = "1.0.0",
                        hasDocumentation = true,
                        root = "docs",
                        entry = "README.md",
                        files = new object[]
                        {
                            new { path = "README.md", title = "FX Demo Docs", kind = "markdown", contentType = "text/markdown", sizeBytes = readmeMarkdown.Length },
                            new { path = "guide.md", title = "Usage Guide", kind = "markdown", contentType = "text/markdown", sizeBytes = guideMarkdown.Length },
                            new { path = "images/flow.png", title = "flow.png", kind = "image", contentType = "image/png", sizeBytes = pngBytes.Length },
                        },
                    }), Encoding.UTF8, "application/json"),
                });
            }

            if (path == "/v1/spiders/fx.demo/versions/1.0.0/docs/file" && req.Method == HttpMethod.Get)
            {
                if (query.Contains("path=README.md", StringComparison.OrdinalIgnoreCase))
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(readmeMarkdown, Encoding.UTF8, "text/markdown"),
                    });
                }

                if (query.Contains("path=guide.md", StringComparison.OrdinalIgnoreCase))
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(guideMarkdown, Encoding.UTF8, "text/markdown"),
                    });
                }

                if (query.Contains("path=images%2Fflow.png", StringComparison.OrdinalIgnoreCase)
                    || query.Contains("path=images/flow.png", StringComparison.OrdinalIgnoreCase))
                {
                    var content = new ByteArrayContent(pngBytes);
                    content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
                }

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)
                {
                    Content = new StringContent(Json(new { error = "doc_not_found" }), Encoding.UTF8, "application/json"),
                });
            }

            if (path == "/v1/datasets" && req.Method == HttpMethod.Get)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(Json(new
                    {
                        database = new
                        {
                            engine = "PostgreSQL",
                            databaseName = "maguire_runtime",
                            schemaName = "public",
                            databaseSizeBytes = 1024L,
                            datasetsTotalSizeBytes = 512L,
                            tableCount = 1,
                            totalRowCount = 10L,
                        },
                        items = new[]
                        {
                            new
                            {
                                schemaId = "fx_rate_v1",
                                tableName = "mg_ds_fx_rate_v1",
                                spiderId = "fx.spider",
                                displayName = "FX Rates",
                                description = "Daily spot exchange rates",
                                columns = new object[]
                                {
                                    new
                                    {
                                        name = "status_code",
                                        sourceName = "statusCode",
                                        dataType = "INTEGER",
                                        label = "状态",
                                        description = "Quote status flag",
                                        valueMap = new Dictionary<string, string> { ["1"] = "有效", ["2"] = "过期" },
                                    },
                                    new
                                    {
                                        name = "rate",
                                        sourceName = "rate",
                                        dataType = "DOUBLE PRECISION",
                                        label = "汇率",
                                        description = "Spot rate",
                                    },
                                },
                                rowCount = 10L,
                                columnCount = 2,
                            },
                        },
                    }), Encoding.UTF8, "application/json"),
                });
            }

            if (path == "/v1/datasets/fx_rate_v1/records" && req.Method == HttpMethod.Get)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(Json(new
                    {
                        schemaId = "fx_rate_v1",
                        tableName = "mg_ds_fx_rate_v1",
                        spiderId = "fx.spider",
                        displayName = "FX Rates",
                        description = "Daily spot exchange rates",
                        columns = new object[]
                        {
                            new
                            {
                                name = "status_code",
                                sourceName = "statusCode",
                                dataType = "INTEGER",
                                label = "状态",
                                description = "Quote status flag",
                                valueMap = new Dictionary<string, string> { ["1"] = "有效", ["2"] = "过期" },
                            },
                            new
                            {
                                name = "rate",
                                sourceName = "rate",
                                dataType = "DOUBLE PRECISION",
                                label = "汇率",
                                description = "Spot rate",
                            },
                        },
                        totalCount = 1,
                        items = new[]
                        {
                            new
                            {
                                resultId = "res-1",
                                runId = "run-1",
                                taskId = "task-1",
                                attemptEpoch = 1,
                                businessKey = "USD-CNY",
                                collectedAtUtc = "2026-12-30T00:01:00Z",
                                fields = new { status_code = 1, rate = 7.25 },
                            },
                        },
                    }), Encoding.UTF8, "application/json"),
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)
            {
                Content = new StringContent(Json(new { error = "not_found" }), Encoding.UTF8, "application/json"),
            });
        });

        await using var server = await StartAsync(configure: builder =>
        {
            builder.Services.AddHttpClient(MaguireRuntimeGateway.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => stub);
        });

        var admin = TestTokens.Issue("root", null, Admin);
        Assert.Equal(HttpStatusCode.Created, (await SendAsync(server, HttpMethod.Post, "/api/mg-runtimes", Json(new
        {
            runtimeCode = "docs-rt",
            name = "Docs Runtime",
            baseUrl = "https://docs-rt.example:5080",
            authKind = "none",
            isEnabled = true,
        }), admin)).Response.StatusCode);

        // 1. Package docs index auto-loads entry README.md content in a single call
        var (docsResp, docsBody) = await SendAsync(server, HttpMethod.Get, "/api/mg-packages:docs?runtimeCode=docs-rt&packageId=fx.demo&version=1.0.0", null, admin);
        Assert.True(docsResp.StatusCode == HttpStatusCode.OK, docsBody.ToString());
        Assert.True(docsBody.GetProperty("hasDocumentation").GetBoolean());
        Assert.Equal("docs", docsBody.GetProperty("root").GetString());
        Assert.Equal("README.md", docsBody.GetProperty("entry").GetString());
        Assert.Equal("README.md", docsBody.GetProperty("activePath").GetString());
        Assert.Equal(readmeMarkdown, docsBody.GetProperty("activeContent").GetString());
        Assert.Equal(3, docsBody.GetProperty("files").GetArrayLength());

        // 2. Package docs index with explicit path loads that markdown file
        var (guideResp, guideBody) = await SendAsync(server, HttpMethod.Get, "/api/mg-packages:docs?runtimeCode=docs-rt&packageId=fx.demo&version=1.0.0&path=guide.md", null, admin);
        Assert.True(guideResp.StatusCode == HttpStatusCode.OK, guideBody.ToString());
        Assert.Equal("guide.md", guideBody.GetProperty("activePath").GetString());
        Assert.Equal(guideMarkdown, guideBody.GetProperty("activeContent").GetString());

        // 3. Package doc-file returns text for markdown and base64 for binary image
        var (mdFileResp, mdFileBody) = await SendAsync(server, HttpMethod.Get, "/api/mg-packages:doc-file?runtimeCode=docs-rt&packageId=fx.demo&version=1.0.0&path=guide.md", null, admin);
        Assert.True(mdFileResp.StatusCode == HttpStatusCode.OK, mdFileBody.ToString());
        Assert.False(mdFileBody.GetProperty("isBinary").GetBoolean());
        Assert.Equal("text/markdown", mdFileBody.GetProperty("contentType").GetString());
        Assert.Equal(guideMarkdown, mdFileBody.GetProperty("textContent").GetString());
        Assert.Equal(guideMarkdown.Length, mdFileBody.GetProperty("sizeBytes").GetInt64());

        var (imgFileResp, imgFileBody) = await SendAsync(server, HttpMethod.Get, "/api/mg-packages:doc-file?runtimeCode=docs-rt&packageId=fx.demo&version=1.0.0&path=images%2Fflow.png", null, admin);
        Assert.True(imgFileResp.StatusCode == HttpStatusCode.OK, imgFileBody.ToString());
        Assert.True(imgFileBody.GetProperty("isBinary").GetBoolean());
        Assert.Equal("image/png", imgFileBody.GetProperty("contentType").GetString());
        Assert.Equal(Convert.ToBase64String(pngBytes), imgFileBody.GetProperty("base64Content").GetString());
        Assert.Equal(pngBytes.Length, imgFileBody.GetProperty("sizeBytes").GetInt64());

        // 4. Enriched dataset description and column metadata on both catalog and records endpoints
        var (dsResp, dsBody) = await SendAsync(server, HttpMethod.Get, "/api/mg-results:datasets?runtimeCode=docs-rt", null, admin);
        Assert.True(dsResp.StatusCode == HttpStatusCode.OK, dsBody.ToString());
        var dsItem = dsBody.GetProperty("items")[0];
        Assert.Equal("FX Rates", dsItem.GetProperty("displayName").GetString());
        Assert.Equal("Daily spot exchange rates", dsItem.GetProperty("description").GetString());
        Assert.Equal("status_code", dsItem.GetProperty("columns")[0].GetString());
        var dsCol0 = dsItem.GetProperty("columnMetadata")[0];
        Assert.Equal("status_code", dsCol0.GetProperty("name").GetString());
        Assert.Equal("statusCode", dsCol0.GetProperty("sourceName").GetString());
        Assert.Equal("INTEGER", dsCol0.GetProperty("dataType").GetString());
        Assert.Equal("状态", dsCol0.GetProperty("label").GetString());
        Assert.Equal("Quote status flag", dsCol0.GetProperty("description").GetString());
        Assert.Equal("有效", dsCol0.GetProperty("valueMap").GetProperty("1").GetString());
        Assert.Equal("过期", dsCol0.GetProperty("valueMap").GetProperty("2").GetString());

        var (recResp, recBody) = await SendAsync(server, HttpMethod.Get, "/api/mg-results:dataset-records?runtimeCode=docs-rt&schemaId=fx_rate_v1", null, admin);
        Assert.True(recResp.StatusCode == HttpStatusCode.OK, recBody.ToString());
        Assert.Equal("FX Rates", recBody.GetProperty("displayName").GetString());
        Assert.Equal("Daily spot exchange rates", recBody.GetProperty("description").GetString());
        Assert.Equal("status_code", recBody.GetProperty("columns")[0].GetString());
        var recCol0 = recBody.GetProperty("columnMetadata")[0];
        Assert.Equal("状态", recCol0.GetProperty("label").GetString());
        Assert.Equal("Quote status flag", recCol0.GetProperty("description").GetString());
        Assert.Equal("有效", recCol0.GetProperty("valueMap").GetProperty("1").GetString());
    }

    [Fact]
    public async Task RunTasks_ForwardsPaginationAndFilters_AndTriggerPlanForwardsOutcomePayload()
    {
        var seenQueries = new ConcurrentQueue<string>();
        var triggerMode = "skipped";

        var stub = new StubRuntimeHandler((req, _) =>
        {
            var path = req.RequestUri!.AbsolutePath;
            var query = req.RequestUri.Query;
            seenQueries.Enqueue($"{path}{query}");

            if (path == "/v1/runs/1001/tasks")
            {
                return Task.FromResult((HttpStatusCode.OK, Json(new
                {
                    items = new[]
                    {
                        new
                        {
                            taskId = "2001",
                            runId = "1001",
                            state = "Succeeded",
                            businessKey = "BK-01",
                        },
                    },
                    nextCursor = "2001",
                    hasMore = true,
                    totalCount = 42,
                })));
            }

            if (path == "/v1/plans/plan-demo/trigger" && req.Method == HttpMethod.Post)
            {
                if (triggerMode == "fired")
                {
                    return Task.FromResult((HttpStatusCode.Created, Json(new
                    {
                        planId = "plan-demo",
                        fireId = "fire-1",
                        status = "Fired",
                        reason = "ManualTrigger",
                        runId = "9001",
                    })));
                }

                return Task.FromResult((HttpStatusCode.OK, Json(new
                {
                    planId = "plan-demo",
                    fireId = "fire-2",
                    status = "SkippedPluginNotActive",
                    reason = "PluginNotActive",
                    runId = (string?)null,
                })));
            }

            return Task.FromResult((HttpStatusCode.NotFound, Json(new { error = "not_found" })));
        });

        await using var server = await StartAsync(configure: builder =>
        {
            builder.Services.AddHttpClient(MaguireRuntimeGateway.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => stub);
        });

        var admin = TestTokens.Issue("root", null, Admin);
        Assert.Equal(HttpStatusCode.Created, (await SendAsync(server, HttpMethod.Post, "/api/mg-runtimes", Json(new
        {
            runtimeCode = "tasks-rt",
            name = "Tasks Runtime",
            baseUrl = "https://tasks-rt.example:5080",
            authKind = "none",
            isEnabled = true,
        }), admin)).Response.StatusCode);

        // 1. Paginated run tasks forwards limit, cursor, state, businessKey and tenantId
        var (tasksResp, tasksBody) = await SendAsync(
            server,
            HttpMethod.Get,
            "/api/mg-runs:tasks?runId=1001&runtimeCode=tasks-rt&targetTenantId=t-1&state=Succeeded&businessKey=BK-01&cursor=2000&limit=25",
            null,
            admin);
        Assert.True(tasksResp.StatusCode == HttpStatusCode.OK, tasksBody.ToString());
        Assert.Equal("tasks-rt", tasksBody.GetProperty("runtimeCode").GetString());
        Assert.Equal("1001", tasksBody.GetProperty("runId").GetString());
        Assert.Equal("complete", tasksBody.GetProperty("coverage").GetString());
        var tasksData = tasksBody.GetProperty("data");
        Assert.Equal("2001", tasksData.GetProperty("nextCursor").GetString());
        Assert.True(tasksData.GetProperty("hasMore").GetBoolean());
        Assert.Equal(42, tasksData.GetProperty("totalCount").GetInt32());
        Assert.Equal("2001", tasksData.GetProperty("items")[0].GetProperty("taskId").GetString());

        Assert.Contains(seenQueries, q =>
            q.StartsWith("/v1/runs/1001/tasks?", StringComparison.Ordinal)
            && q.Contains("limit=25", StringComparison.Ordinal)
            && q.Contains("cursor=2000", StringComparison.Ordinal)
            && q.Contains("state=Succeeded", StringComparison.Ordinal)
            && q.Contains("businessKey=BK-01", StringComparison.Ordinal)
            && q.Contains("tenantId=t-1", StringComparison.Ordinal));

        // 2. Trigger plan forwards skipped (200, runId == null) and fired (201, runId != null) payloads cleanly
        var (skipResp, skipBody) = await SendAsync(
            server,
            HttpMethod.Post,
            "/api/mg-plans:trigger",
            Json(new { planId = "plan-demo", runtimeCode = "tasks-rt" }),
            admin);
        Assert.True(skipResp.StatusCode == HttpStatusCode.OK, skipBody.ToString());
        Assert.Equal(200, skipBody.GetProperty("httpStatus").GetInt32());
        Assert.Equal("SkippedPluginNotActive", skipBody.GetProperty("data").GetProperty("status").GetString());
        Assert.Equal("PluginNotActive", skipBody.GetProperty("data").GetProperty("reason").GetString());
        Assert.Equal(JsonValueKind.Null, skipBody.GetProperty("data").GetProperty("runId").ValueKind);

        triggerMode = "fired";
        var (fireResp, fireBody) = await SendAsync(
            server,
            HttpMethod.Post,
            "/api/mg-plans:trigger",
            Json(new { planId = "plan-demo", runtimeCode = "tasks-rt" }),
            admin);
        Assert.True(fireResp.StatusCode == HttpStatusCode.OK, fireBody.ToString());
        Assert.Equal(201, fireBody.GetProperty("httpStatus").GetInt32());
        Assert.Equal("Fired", fireBody.GetProperty("data").GetProperty("status").GetString());
        Assert.Equal("9001", fireBody.GetProperty("data").GetProperty("runId").GetString());
    }

    [Fact]
    public async Task NotificationChannels_CrudValidation_AndTestChannelRenderTemplate()
    {
        var capturedWebhookBodies = new ConcurrentQueue<string>();
        var stub = new StubRuntimeHandler(async (req, body) =>
        {
            if (req.Method == HttpMethod.Post && req.RequestUri!.AbsolutePath == "/hooks/feishu")
            {
                capturedWebhookBodies.Enqueue(body);
                return (HttpStatusCode.OK, Json(new { code = 0, msg = "ok" }));
            }

            await Task.CompletedTask;
            return (HttpStatusCode.NotFound, Json(new { error = "not_found" }));
        });

        await using var server = await StartAsync(configure: builder =>
        {
            builder.Services.AddHttpClient(string.Empty).ConfigurePrimaryHttpMessageHandler(() => stub);
        });
        var admin = TestTokens.Issue("root", null, Admin);

        // Reject invalid channelKind, missing email target, and SSRF webhook target
        var (badKind, _) = await SendAsync(server, HttpMethod.Post, "/api/mg-alerts:create-channel", Json(new
        {
            name = "Bad Kind",
            channelKind = "sms",
        }), admin);
        Assert.Equal(HttpStatusCode.BadRequest, badKind.StatusCode);

        var (badEmail, _) = await SendAsync(server, HttpMethod.Post, "/api/mg-alerts:create-channel", Json(new
        {
            name = "Bad Email",
            channelKind = "email",
            target = "not-an-email",
        }), admin);
        Assert.Equal(HttpStatusCode.BadRequest, badEmail.StatusCode);

        var (badWebhook, _) = await SendAsync(server, HttpMethod.Post, "/api/mg-alerts:create-channel", Json(new
        {
            name = "Bad Webhook",
            channelKind = "webhook",
            target = "http://169.254.169.254/latest/meta-data",
        }), admin);
        Assert.Equal(HttpStatusCode.BadRequest, badWebhook.StatusCode);

        // Create in_app, email, and webhook channels
        var (inAppResp, inAppBody) = await SendAsync(server, HttpMethod.Post, "/api/mg-alerts:create-channel", Json(new
        {
            name = "InApp Ops",
            channelKind = "in_app",
            defaultTemplate = "[{{severity}}] {{ ruleName }} @ {{runtimeCode}}",
            description = "站内告警通道",
            isEnabled = true,
        }), admin);
        Assert.True(inAppResp.StatusCode == HttpStatusCode.OK, inAppBody.ToString());
        var inAppId = inAppBody.GetProperty("id").GetString()!;

        // Duplicate name within same tenant returns 409 Conflict
        var (dupResp, _) = await SendAsync(server, HttpMethod.Post, "/api/mg-alerts:create-channel", Json(new
        {
            name = "InApp Ops",
            channelKind = "in_app",
        }), admin);
        Assert.Equal(HttpStatusCode.Conflict, dupResp.StatusCode);

        var (emailResp, emailBody) = await SendAsync(server, HttpMethod.Post, "/api/mg-alerts:create-channel", Json(new
        {
            name = "Email Ops",
            channelKind = "email",
            target = "ops1@example.com; ops2@example.com",
            isEnabled = true,
        }), admin);
        Assert.True(emailResp.StatusCode == HttpStatusCode.OK, emailBody.ToString());
        Assert.Equal("ops1@example.com, ops2@example.com", emailBody.GetProperty("target").GetString());

        var (whResp, whBody) = await SendAsync(server, HttpMethod.Post, "/api/mg-alerts:create-channel", Json(new
        {
            name = "Feishu Bot",
            channelKind = "webhook",
            target = "https://bot.internal.example/hooks/feishu",
            defaultTemplate = "{\"msg_type\":\"interactive\",\"card\":{\"header\":{\"title\":{\"tag\":\"plain_text\",\"content\":\"{{ruleName}}\"}},\"elements\":[{\"tag\":\"markdown\",\"content\":\"{{summaryText}}\"}]}}",
            isEnabled = true,
        }), admin);
        Assert.True(whResp.StatusCode == HttpStatusCode.OK, whBody.ToString());
        var whId = whBody.GetProperty("id").GetString()!;

        // Filter list by channelKind and keyword
        var (listResp, listBody) = await SendAsync(server, HttpMethod.Post, "/api/mg-alerts:channels", Json(new
        {
            page = new { index = 1, size = 20 },
            keyword = "Feishu",
            filters = new[] { new { field = "channelKind", @operator = "eq", value = "webhook" } },
        }), admin);
        Assert.Equal(HttpStatusCode.OK, listResp.StatusCode);
        Assert.Single(listBody.GetProperty("items").EnumerateArray());

        // Update channel
        var (updResp, updBody) = await SendAsync(server, HttpMethod.Post, $"/api/mg-alerts/{inAppId}:update-channel", Json(new
        {
            id = inAppId,
            name = "InApp Ops Updated",
            channelKind = "in_app",
            defaultTemplate = "[{{severity}}] {{runtimeCode}} - {{activeWorkers}} workers",
            description = "已更新",
            isEnabled = true,
        }), admin);
        Assert.True(updResp.StatusCode == HttpStatusCode.OK, updBody.ToString());
        Assert.Equal("InApp Ops Updated", updBody.GetProperty("name").GetString());

        // Test in_app channel with default template and with templateOverride
        var (testInAppResp, testInAppBody) = await SendAsync(server, HttpMethod.Post, $"/api/mg-alerts/{inAppId}:test-channel", Json(new
        {
            id = inAppId,
        }), admin);
        Assert.True(testInAppResp.StatusCode == HttpStatusCode.OK, testInAppBody.ToString());
        Assert.True(testInAppBody.GetProperty("succeeded").GetBoolean());
        Assert.Equal("ok", testInAppBody.GetProperty("status").GetString());
        Assert.Equal("[warning] prod-cluster - 3 workers", testInAppBody.GetProperty("renderedPreview").GetString());

        var (testOverrideResp, testOverrideBody) = await SendAsync(server, HttpMethod.Post, $"/api/mg-alerts/{inAppId}:test-channel", Json(new
        {
            id = inAppId,
            templateOverride = "Override: {{ ruleKind }} / {{ failureRatePercent }}%",
        }), admin);
        Assert.True(testOverrideResp.StatusCode == HttpStatusCode.OK, testOverrideBody.ToString());
        Assert.Equal("Override: failure_rate / 5.0%", testOverrideBody.GetProperty("renderedPreview").GetString());

        // Test webhook channel posts valid raw JSON card directly
        var (testWhResp, testWhBody) = await SendAsync(server, HttpMethod.Post, $"/api/mg-alerts/{whId}:test-channel", Json(new
        {
            id = whId,
        }), admin);
        Assert.True(testWhResp.StatusCode == HttpStatusCode.OK, testWhBody.ToString());
        Assert.True(testWhBody.GetProperty("succeeded").GetBoolean());
        Assert.Equal("sent", testWhBody.GetProperty("status").GetString());
        Assert.True(capturedWebhookBodies.TryDequeue(out var postedJson));
        using (var cardDoc = JsonDocument.Parse(postedJson))
        {
            Assert.Equal("interactive", cardDoc.RootElement.GetProperty("msg_type").GetString());
            Assert.Equal("通道连通性测试", cardDoc.RootElement.GetProperty("card").GetProperty("header").GetProperty("title").GetProperty("content").GetString());
        }

        // Delete channel
        var (delResp, delBody) = await SendAsync(server, HttpMethod.Post, $"/api/mg-alerts/{inAppId}:delete-channel", Json(new
        {
            id = inAppId,
        }), admin);
        Assert.True(delResp.StatusCode == HttpStatusCode.OK, delBody.ToString());
        Assert.True(delBody.GetProperty("deleted").GetBoolean());

        var (_, afterList) = await SendAsync(server, HttpMethod.Post, "/api/mg-alerts:channels", Json(new { page = new { index = 1, size = 20 } }), admin);
        Assert.Equal(2, afterList.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task AlertRules_BindMultipleChannels_AndEvaluatorDispatchesCustomTemplate()
    {
        var capturedBodies = new ConcurrentQueue<string>();
        var stub = new StubRuntimeHandler(async (req, body) =>
        {
            if (req.Method == HttpMethod.Post && req.RequestUri!.AbsolutePath == "/hooks/dingtalk")
            {
                capturedBodies.Enqueue(body);
                return (HttpStatusCode.OK, Json(new { errcode = 0, errmsg = "ok" }));
            }

            await Task.CompletedTask;
            return (HttpStatusCode.NotFound, Json(new { error = "not_found" }));
        });

        await using var server = await StartAsync(configure: builder =>
        {
            builder.Services.AddHttpClient(string.Empty).ConfigurePrimaryHttpMessageHandler(() => stub);
        });
        var admin = TestTokens.Issue("root", null, Admin);

        var (rtResp, rtBody) = await SendAsync(server, HttpMethod.Post, "/api/mg-runtimes", Json(new
        {
            runtimeCode = "multi-ch-rt",
            name = "Multi Channel Runtime",
            baseUrl = "https://multi-ch-rt.example:5080",
            authKind = "none",
            isEnabled = true,
        }), admin);
        Assert.Equal(HttpStatusCode.Created, rtResp.StatusCode);
        var runtimeId = Guid.Parse(rtBody.GetProperty("id").GetString()!);
        await SetRuntimeHealthAsync(server, runtimeId, "unreachable");

        var (_, c1) = await SendAsync(server, HttpMethod.Post, "/api/mg-alerts:create-channel", Json(new
        {
            name = "站内通道",
            channelKind = "in_app",
            isEnabled = true,
        }), admin);
        var c1Id = c1.GetProperty("id").GetString()!;

        var (_, c2) = await SendAsync(server, HttpMethod.Post, "/api/mg-alerts:create-channel", Json(new
        {
            name = "值班邮箱",
            channelKind = "email",
            target = "oncall@example.com",
            isEnabled = true,
        }), admin);
        var c2Id = c2.GetProperty("id").GetString()!;

        var (_, c3) = await SendAsync(server, HttpMethod.Post, "/api/mg-alerts:create-channel", Json(new
        {
            name = "钉钉机器人",
            channelKind = "webhook",
            target = "https://ding.internal.example/hooks/dingtalk",
            defaultTemplate = "{\"msgtype\":\"markdown\",\"markdown\":{\"title\":\"{{ruleName}}\",\"text\":\"### {{ruleName}}\\n运行域: {{runtimeCode}}\"}}",
            isEnabled = true,
        }), admin);
        var c3Id = c3.GetProperty("id").GetString()!;

        var ruleTemplate = "{\"msgtype\":\"text\",\"text\":{\"content\":\"Rule={{ruleName}}\\nRuntime={{runtimeCode}}\\nSeverity={{severity}}\"}}";
        var (ruleResp, ruleBody) = await SendAsync(server, HttpMethod.Post, "/api/mg-alerts:create-rule", Json(new
        {
            runtimeCode = "multi-ch-rt",
            name = "Runtime \"Critical\" Down",
            ruleKind = "runtime_unreachable",
            severity = "critical",
            windowMinutes = 5,
            threshold = 1,
            channelIds = new[] { c1Id, c2Id, c3Id },
            templateContent = ruleTemplate,
            isEnabled = true,
        }), admin);
        Assert.True(ruleResp.StatusCode == HttpStatusCode.OK, ruleBody.ToString());
        Assert.Equal(3, ruleBody.GetProperty("channelIds").GetArrayLength());
        Assert.Equal(ruleTemplate, ruleBody.GetProperty("templateContent").GetString());

        // Rule list must return non-null channelIds and templateContent
        var (_, rulesList) = await SendAsync(server, HttpMethod.Post, "/api/mg-alerts:rules", Json(new { page = new { index = 1, size = 20 } }), admin);
        var listedRule = rulesList.GetProperty("items").EnumerateArray().Single();
        Assert.Equal(3, listedRule.GetProperty("channelIds").GetArrayLength());
        Assert.Equal(ruleTemplate, listedRule.GetProperty("templateContent").GetString());

        // Trigger evaluation
        var scopes = server.Services.GetRequiredService<IServiceScopeFactory>();
        var clock = server.Services.GetRequiredService<TimeProvider>();
        Assert.True((await MaguireAlertEvaluatorJob.EvaluateAllAsync(scopes, clock, NullLogger.Instance, CancellationToken.None)).IsSuccess);

        var (_, incBody) = await SendAsync(server, HttpMethod.Post, "/api/mg-alerts:incidents", Json(new { page = new { index = 1, size = 20 } }), admin);
        var incident = incBody.GetProperty("items").EnumerateArray().Single();
        using (var payloadDoc = JsonDocument.Parse(incident.GetProperty("payloadJson").GetString()!))
        {
            var dispatched = payloadDoc.RootElement.GetProperty("dispatchedChannels").EnumerateArray().ToList();
            Assert.Equal(3, dispatched.Count);
            Assert.Equal("recorded", dispatched[0].GetProperty("status").GetString());
            Assert.Equal("skipped_unconfigured", dispatched[1].GetProperty("status").GetString());
            Assert.Equal("sent", dispatched[2].GetProperty("status").GetString());
        }

        // Rule template takes precedence over channel default template and escapes quotes in ruleName
        Assert.True(capturedBodies.TryDequeue(out var postedBody));
        using (var dingDoc = JsonDocument.Parse(postedBody))
        {
            Assert.Equal("text", dingDoc.RootElement.GetProperty("msgtype").GetString());
            var content = dingDoc.RootElement.GetProperty("text").GetProperty("content").GetString()!;
            Assert.Contains("Rule=Runtime \"Critical\" Down", content, StringComparison.Ordinal);
            Assert.Contains("Runtime=multi-ch-rt", content, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void TemplateEngine_RenderTemplate_AndJsonAwareCardEscaping()
    {
        var vars = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["runtimeCode"] = "prod-01",
            ["ruleName"] = "失败率 \"飙升\"\n请立即排查",
            ["severity"] = "critical",
            ["summaryText"] = "第一行\n第二行 \"引号\" \\反斜杠",
            ["failureRatePercent"] = "42.5",
        };

        // Plain text ignores inner whitespace and preserves unknown placeholders
        var plain = MaguireAlertEvaluatorJob.RenderTemplate(
            "[{{ severity }}] {{  runtimeCode  }} rate={{failureRatePercent}}% {{unknownVar}}",
            vars);
        Assert.Equal("[critical] prod-01 rate=42.5% {{unknownVar}}", plain);

        // Plain text starting with '[' keeps literal newlines without JSON escaping
        var bracketText = MaguireAlertEvaluatorJob.RenderJsonAwareTemplate(
            "[{{severity}}] {{runtimeCode}}\n{{summaryText}}",
            vars);
        Assert.Contains("\n第一行\n第二行", bracketText, StringComparison.Ordinal);

        // Feishu interactive card JSON template safely escapes quotes, backslashes, and newlines
        var feishuTemplate = """
            {"msg_type":"interactive","card":{"header":{"title":{"tag":"plain_text","content":"{{ ruleName }}"}},"elements":[{"tag":"markdown","content":"{{summaryText}}"}]}}
            """;
        var feishuRendered = MaguireAlertEvaluatorJob.RenderJsonAwareTemplate(feishuTemplate, vars);
        using (var doc = JsonDocument.Parse(feishuRendered))
        {
            Assert.Equal("失败率 \"飙升\"\n请立即排查", doc.RootElement.GetProperty("card").GetProperty("header").GetProperty("title").GetProperty("content").GetString());
            Assert.Equal("第一行\n第二行 \"引号\" \\反斜杠", doc.RootElement.GetProperty("card").GetProperty("elements")[0].GetProperty("content").GetString());
        }

        // DingTalk markdown JSON template stays valid JSON with readable Chinese characters
        var dingTemplate = """
            {"msgtype":"markdown","markdown":{"title":"{{runtimeCode}} 告警","text":"### {{ruleName}}\n\n> {{summaryText}}"}}
            """;
        var dingRendered = MaguireAlertEvaluatorJob.RenderJsonAwareTemplate(dingTemplate, vars);
        Assert.Contains("告警", dingRendered, StringComparison.Ordinal);
        using (var doc = JsonDocument.Parse(dingRendered))
        {
            Assert.Equal("markdown", doc.RootElement.GetProperty("msgtype").GetString());
            Assert.Contains("失败率 \"飙升\"\n请立即排查", doc.RootElement.GetProperty("markdown").GetProperty("text").GetString(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task ClusterRebalance_AndRunRoutingPolicy_ValidateAndForwardToRuntime()
    {
        var captured = new ConcurrentQueue<(HttpMethod Method, string Path, string Body)>();
        var stub = new StubRuntimeHandler(async (req, body) =>
        {
            captured.Enqueue((req.Method, req.RequestUri!.AbsolutePath, body));
            await Task.CompletedTask;

            if (req.Method == HttpMethod.Post && req.RequestUri.AbsolutePath == "/v1/runs")
            {
                return (HttpStatusCode.Accepted, Json(new { runId = "1001", state = "Queued" }));
            }

            if (req.Method == HttpMethod.Patch && req.RequestUri.AbsolutePath == "/v1/runs/1001/routing")
            {
                using var bodyDoc = JsonDocument.Parse(body);
                return (HttpStatusCode.OK, Json(new
                {
                    runId = "1001",
                    routingPolicy = bodyDoc.RootElement.Clone(),
                    reassignedTaskCount = 4,
                    eligiblePartitions = _eligiblePartitions,
                }));
            }

            if (req.Method == HttpMethod.Post && req.RequestUri.AbsolutePath == "/v1/cluster/rebalance")
            {
                return (HttpStatusCode.OK, Json(new
                {
                    rebalancedCount = 6,
                    activeWorkerCount = 3,
                    partitionCount = 12,
                    partitions = new[]
                    {
                        new { partitionId = 0, ownerWorkerId = "w-1", ownerEpoch = 2, phase = "Owned" },
                    },
                }));
            }

            return (HttpStatusCode.NotFound, Json(new { error = "not_found" }));
        });

        await using var server = await StartAsync(configure: builder =>
        {
            builder.Services.AddHttpClient(MaguireRuntimeGateway.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => stub);
        });
        var admin = TestTokens.Issue("root", null, Admin);

        var (rtResp, _) = await SendAsync(server, HttpMethod.Post, "/api/mg-runtimes", Json(new
        {
            runtimeCode = "dist-rt",
            name = "Distributed Runtime",
            baseUrl = "https://dist-rt.example:5080",
            authKind = "none",
            isEnabled = true,
        }), admin);
        Assert.Equal(HttpStatusCode.Created, rtResp.StatusCode);

        // 1. mg-runs.create preserves routingPolicy verbatim
        var (createResp, createBody) = await SendAsync(server, HttpMethod.Post, "/api/mg-runs", Json(new
        {
            runtimeCode = "dist-rt",
            payloadJson = Json(new
            {
                spiderId = "demo.spider",
                routingPolicy = new
                {
                    strategy = "Zone",
                    targetZones = _routingCreateZones,
                },
            }),
        }), admin);
        Assert.True(createResp.StatusCode == HttpStatusCode.Created, createBody.ToString());
        Assert.True(captured.TryDequeue(out var createCall));
        Assert.Equal(HttpMethod.Post, createCall.Method);
        Assert.Equal("/v1/runs", createCall.Path);
        using (var createDoc = JsonDocument.Parse(createCall.Body))
        {
            var policy = createDoc.RootElement.GetProperty("routingPolicy");
            Assert.Equal("Zone", policy.GetProperty("strategy").GetString());
            Assert.Equal(_routingCreateZones, policy.GetProperty("targetZones").EnumerateArray().Select(static x => x.GetString()!).ToArray());
        }

        // 2. mg-runs.update-routing rejects invalid strategies and missing target lists
        var (badStrategy, _) = await SendAsync(server, HttpMethod.Post, "/api/mg-runs:update-routing", Json(new
        {
            runtimeCode = "dist-rt",
            runId = "1001",
            strategy = "Random",
        }), admin);
        Assert.Equal(HttpStatusCode.BadRequest, badStrategy.StatusCode);

        var (missingZones, _) = await SendAsync(server, HttpMethod.Post, "/api/mg-runs:update-routing", Json(new
        {
            runtimeCode = "dist-rt",
            runId = "1001",
            strategy = "Zone",
            targetZones = _routingBlankZone,
        }), admin);
        Assert.Equal(HttpStatusCode.BadRequest, missingZones.StatusCode);

        var (missingWorkers, _) = await SendAsync(server, HttpMethod.Post, "/api/mg-runs:update-routing", Json(new
        {
            runtimeCode = "dist-rt",
            runId = "1001",
            strategy = "PinnedWorkers",
            targetWorkerIds = Array.Empty<string>(),
        }), admin);
        Assert.Equal(HttpStatusCode.BadRequest, missingWorkers.StatusCode);

        // 3. mg-runs.update-routing normalizes Zone strategy and forwards PATCH
        var (zoneResp, zoneBody) = await SendAsync(server, HttpMethod.Post, "/api/mg-runs:update-routing", Json(new
        {
            runtimeCode = "dist-rt",
            runId = "1001",
            strategy = "zone",
            targetZones = _routingDirtyZones,
        }), admin);
        Assert.True(zoneResp.StatusCode == HttpStatusCode.OK, zoneBody.ToString());
        Assert.Equal("update-routing", zoneBody.GetProperty("action").GetString());
        Assert.Equal(4, zoneBody.GetProperty("data").GetProperty("reassignedTaskCount").GetInt32());
        Assert.Equal(3, zoneBody.GetProperty("data").GetProperty("eligiblePartitions").GetArrayLength());
        Assert.True(captured.TryDequeue(out var zoneCall));
        Assert.Equal(HttpMethod.Patch, zoneCall.Method);
        Assert.Equal("/v1/runs/1001/routing", zoneCall.Path);
        using (var zoneDoc = JsonDocument.Parse(zoneCall.Body))
        {
            Assert.Equal("Zone", zoneDoc.RootElement.GetProperty("strategy").GetString());
            Assert.Equal(_routingExpectedZones, zoneDoc.RootElement.GetProperty("targetZones").EnumerateArray().Select(static x => x.GetString()!).ToArray());
        }

        // 4. mg-runs.update-routing forwards PinnedWorkers and AutoBalanced
        var (pinnedResp, pinnedBody) = await SendAsync(server, HttpMethod.Post, "/api/mg-runs:update-routing", Json(new
        {
            runtimeCode = "dist-rt",
            runId = "1001",
            strategy = "pinnedworkers",
            targetWorkerIds = _routingDirtyWorkers,
        }), admin);
        Assert.True(pinnedResp.StatusCode == HttpStatusCode.OK, pinnedBody.ToString());
        Assert.True(captured.TryDequeue(out var pinnedCall));
        using (var pinnedDoc = JsonDocument.Parse(pinnedCall.Body))
        {
            Assert.Equal("PinnedWorkers", pinnedDoc.RootElement.GetProperty("strategy").GetString());
            Assert.Equal(_routingExpectedWorkers, pinnedDoc.RootElement.GetProperty("targetWorkerIds").EnumerateArray().Select(static x => x.GetString()!).ToArray());
        }

        var (autoResp, autoBody) = await SendAsync(server, HttpMethod.Post, "/api/mg-runs:update-routing", Json(new
        {
            runtimeCode = "dist-rt",
            runId = "1001",
            strategy = "autobalanced",
        }), admin);
        Assert.True(autoResp.StatusCode == HttpStatusCode.OK, autoBody.ToString());
        Assert.True(captured.TryDequeue(out var autoCall));
        using (var autoDoc = JsonDocument.Parse(autoCall.Body))
        {
            Assert.Equal("AutoBalanced", autoDoc.RootElement.GetProperty("strategy").GetString());
            Assert.False(autoDoc.RootElement.TryGetProperty("targetZones", out _));
            Assert.False(autoDoc.RootElement.TryGetProperty("targetWorkerIds", out _));
        }

        // 5. mg-cluster.rebalance forwards POST /v1/cluster/rebalance
        var (badRebalance, _) = await SendAsync(server, HttpMethod.Post, "/api/mg-cluster:rebalance", Json(new { }), admin);
        Assert.Equal(HttpStatusCode.BadRequest, badRebalance.StatusCode);

        var (rebalanceResp, rebalanceBody) = await SendAsync(server, HttpMethod.Post, "/api/mg-cluster:rebalance", Json(new
        {
            runtimeCode = "dist-rt",
        }), admin);
        Assert.True(rebalanceResp.StatusCode == HttpStatusCode.OK, rebalanceBody.ToString());
        Assert.Equal("dist-rt", rebalanceBody.GetProperty("runtimeCode").GetString());
        Assert.Equal(200, rebalanceBody.GetProperty("httpStatus").GetInt32());
        Assert.Equal(6, rebalanceBody.GetProperty("data").GetProperty("rebalancedCount").GetInt32());
        Assert.Equal(3, rebalanceBody.GetProperty("data").GetProperty("activeWorkerCount").GetInt32());
        Assert.True(captured.TryDequeue(out var rebalanceCall));
        Assert.Equal(HttpMethod.Post, rebalanceCall.Method);
        Assert.Equal("/v1/cluster/rebalance", rebalanceCall.Path);
        Assert.Equal("{}", rebalanceCall.Body);
    }

    [Fact]
    public async Task OpenGateway_Uses_RedisRateLimitStore_When_Redis_Configured()
    {
        var redis = Environment.GetEnvironmentVariable("XIHAN_TEST_REDIS");
        if (string.IsNullOrWhiteSpace(redis))
        {
            Assert.Skip("Set XIHAN_TEST_REDIS (e.g. 127.0.0.1:6379) to run real Redis OpenAPI gateway RPM test.");
            return;
        }

        var stub = new StubRuntimeHandler((req, _) =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path == "/v1/runs" && req.Method == HttpMethod.Get)
            {
                return Task.FromResult((HttpStatusCode.OK, Json(new
                {
                    items = new[]
                    {
                        new { run = new { runId = "run-redis-1", spiderId = "shop.spider", state = "Succeeded", createdAtUtc = DateTimeOffset.UtcNow } },
                    },
                })));
            }

            if (path == "/v1/runs/run-redis-1/results" && req.Method == HttpMethod.Get)
            {
                return Task.FromResult((HttpStatusCode.OK, Json(new
                {
                    items = new[]
                    {
                        new { businessKey = "sku-1", payload = new { sku = "SKU-REDIS", market = "cn" } },
                    },
                })));
            }

            return Task.FromResult((HttpStatusCode.NotFound, Json(new { error = "not_found" })));
        });

        var settings = new Dictionary<string, string?>
        {
            ["XiHan:Bindings:cache:value"] = redis,
            ["XiHan:Caching:Redis:KeyPrefix"] = $"maguire-gw-test-{Guid.NewGuid():N}:",
            ["XiHan:Bindings:queue:value"] = "",
        };

        await using var server = await StartAsync(settings: settings, configure: builder =>
        {
            builder.Services.AddHttpClient(MaguireRuntimeGateway.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => stub);
        });

        var rpmLimiter = server.Services.GetRequiredService<IMaguireRpmLimiter>();
        Assert.Equal("XiHan.BasicApp.Host.RedisMaguireRpmLimiter", rpmLimiter.GetType().FullName);

        var admin = TestTokens.Issue("root", null, Admin);
        Assert.Equal(HttpStatusCode.Created, (await SendAsync(server, HttpMethod.Post, "/api/mg-runtimes", Json(new
        {
            runtimeCode = "redis-gw-rt",
            name = "Redis GW Runtime",
            baseUrl = "https://redis-gw.example:5080",
            authKind = "none",
            isEnabled = true,
        }), admin)).Response.StatusCode);

        var (_, svcBody) = await SendAsync(server, HttpMethod.Post, "/api/mg-services", Json(new
        {
            endpointCode = "sku.redis",
            version = "v1",
            displayName = "Redis SKU",
            mode = "StoredQuery",
            runtimeCode = "redis-gw-rt",
            spiderId = "shop.spider",
            operationName = "sku.list",
            dataScopeJson = "{\"market\":\"cn\"}",
            fieldProjectionJson = "[\"sku\"]",
            inputTemplateJson = "{}",
            timeoutMs = 5000,
            isEnabled = true,
        }), admin);
        var svcId = svcBody.GetProperty("id").GetString()!;

        var (_, cliBody) = await SendAsync(server, HttpMethod.Post, "/api/mg-clients", Json(new { clientCode = "redis-cli", name = "Redis Client", isActive = true }), admin);
        var cliId = cliBody.GetProperty("id").GetString()!;
        var (_, appBody) = await SendAsync(server, HttpMethod.Post, "/api/mg-clients:create-app", Json(new { clientId = cliId, appCode = "redis-app", name = "Redis App", runtimeCode = "redis-gw-rt", targetTenantId = "t1", isActive = true }), admin);
        var appId = appBody.GetProperty("id").GetString()!;
        var (_, keyBody) = await SendAsync(server, HttpMethod.Post, "/api/mg-clients:create-key", Json(new { appId, name = "RK" }), admin);
        var apiKey = keyBody.GetProperty("plaintextKey").GetString()!;
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(server, HttpMethod.Post, "/api/mg-clients:upsert-grant", Json(new { appId, serviceBindingId = svcId, rpmLimit = 1, dailyQuota = 10, monthlyQuota = 100, quotaTimeZone = "UTC", billOnFailure = false, allowedTenantsJson = "[\"t1\"]", isEnabled = true }), admin)).Response.StatusCode);

        var req1 = new HttpRequestMessage(HttpMethod.Get, "/api/open/v1/sku.redis");
        req1.Headers.Add(MaguireOpenGatewayEndpoints.ApiKeyHeader, apiKey);
        var (resp1, _) = await server.SendAsync(req1);
        Assert.Equal(HttpStatusCode.OK, resp1.StatusCode);

        var req2 = new HttpRequestMessage(HttpMethod.Get, "/api/open/v1/sku.redis");
        req2.Headers.Add(MaguireOpenGatewayEndpoints.ApiKeyHeader, apiKey);
        var (resp2, _) = await server.SendAsync(req2);
        Assert.Equal(HttpStatusCode.TooManyRequests, resp2.StatusCode);
        Assert.True(resp2.Headers.Contains("Retry-After"));

        // RPM handled strictly by Redis Lua GCRA (zero rpm rows in DB); authoritative day/month billing quota persisted in DB!
        await using var scope = server.Services.CreateAsyncScope();
        var uow = scope.ServiceProvider.GetRequiredService<SqlSugarUnitOfWork>();
        var usages = await uow.ConnectionFor(typeof(MgQuotaUsage)).Queryable<MgQuotaUsage>().ToListAsync();
        Assert.DoesNotContain(usages, u => u.PeriodKind == "rpm");
        Assert.Contains(usages, u => u.PeriodKind == "daily" && u.UsedCount == 1);
        Assert.Contains(usages, u => u.PeriodKind == "monthly" && u.UsedCount == 1);
    }

    [Fact]
    public async Task RerunRun_ForwardsScrubbedAndRawModes_AndRejectsInvalidMode()
    {
        var captured = new ConcurrentQueue<(HttpMethod Method, string Path, string Body)>();
        var stub = new StubRuntimeHandler(async (req, body) =>
        {
            captured.Enqueue((req.Method, req.RequestUri!.AbsolutePath, body));
            await Task.CompletedTask;

            if (req.Method == HttpMethod.Post && req.RequestUri.AbsolutePath == "/v1/runs/1089/rerun")
            {
                using var bodyDoc = JsonDocument.Parse(body);
                var scrub = bodyDoc.RootElement.GetProperty("scrubSecrets").GetBoolean();
                return (HttpStatusCode.Created, Json(new
                {
                    runId = scrub ? "2001" : "2002",
                    state = "Running",
                    commandRevision = 1,
                    sourceRunId = "1089",
                    scrubSecrets = scrub,
                    scrubbedFieldCount = scrub ? 2 : 0,
                    clonedTaskCount = 1,
                }));
            }

            return (HttpStatusCode.NotFound, Json(new { error = "not_found" }));
        });

        await using var server = await StartAsync(configure: builder =>
        {
            builder.Services.AddHttpClient(MaguireRuntimeGateway.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => stub);
        });
        var admin = TestTokens.Issue("root", null, Admin);

        var (rtResp, _) = await SendAsync(server, HttpMethod.Post, "/api/mg-runtimes", Json(new
        {
            runtimeCode = "rerun-rt",
            name = "Rerun Runtime",
            baseUrl = "https://rerun-rt.example:5080",
            authKind = "none",
            isEnabled = true,
        }), admin);
        Assert.Equal(HttpStatusCode.Created, rtResp.StatusCode);

        // 1. Default / null mode => scrubSecrets = true
        var (scrubResp, scrubBody) = await SendAsync(server, HttpMethod.Post, "/api/mg-runs:rerun", Json(new
        {
            runtimeCode = "rerun-rt",
            runId = "1089",
            idempotencyKey = "idem-scrub-1",
            reason = "test scrub",
        }), admin);
        Assert.True(scrubResp.StatusCode == HttpStatusCode.OK, scrubBody.ToString());
        Assert.True(captured.TryDequeue(out var scrubCall));
        Assert.Equal(HttpMethod.Post, scrubCall.Method);
        Assert.Equal("/v1/runs/1089/rerun", scrubCall.Path);
        using (var callDoc = JsonDocument.Parse(scrubCall.Body))
        {
            Assert.True(callDoc.RootElement.GetProperty("scrubSecrets").GetBoolean());
            Assert.Equal("idem-scrub-1", callDoc.RootElement.GetProperty("idempotencyKey").GetString());
            Assert.Equal("test scrub", callDoc.RootElement.GetProperty("reason").GetString());
        }

        using (var respDoc = JsonDocument.Parse(scrubBody.ToString()))
        {
            Assert.Equal("2001", respDoc.RootElement.GetProperty("runId").GetString());
            Assert.Equal("rerun_scrubbed", respDoc.RootElement.GetProperty("action").GetString());
        }

        // 2. Explicit raw mode => scrubSecrets = false
        var (rawResp, rawBody) = await SendAsync(server, HttpMethod.Post, "/api/mg-runs:rerun", Json(new
        {
            runtimeCode = "rerun-rt",
            runId = "1089",
            mode = "raw",
            idempotencyKey = "idem-raw-1",
        }), admin);
        Assert.True(rawResp.StatusCode == HttpStatusCode.OK, rawBody.ToString());
        Assert.True(captured.TryDequeue(out var rawCall));
        using (var callDoc = JsonDocument.Parse(rawCall.Body))
        {
            Assert.False(callDoc.RootElement.GetProperty("scrubSecrets").GetBoolean());
        }

        using (var respDoc = JsonDocument.Parse(rawBody.ToString()))
        {
            Assert.Equal("2002", respDoc.RootElement.GetProperty("runId").GetString());
            Assert.Equal("rerun", respDoc.RootElement.GetProperty("action").GetString());
        }

        // 3. Invalid mode => 400 validation error
        var (badResp, _) = await SendAsync(server, HttpMethod.Post, "/api/mg-runs:rerun", Json(new
        {
            runtimeCode = "rerun-rt",
            runId = "1089",
            mode = "unsupported",
        }), admin);
        Assert.Equal(HttpStatusCode.BadRequest, badResp.StatusCode);
    }

    private static async Task SetRuntimeHealthAsync(BasicAppTestServer server, Guid runtimeId, string state)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var uow = scope.ServiceProvider.GetRequiredService<SqlSugarUnitOfWork>();
        await uow.ConnectionFor(typeof(MgRuntimeConnection))
            .Updateable<MgRuntimeConnection>()
            .SetColumns(r => new MgRuntimeConnection { LastHealthState = state })
            .Where(r => r.Id == runtimeId)
            .ExecuteCommandAsync();
    }

    private sealed class StubRuntimeHandler(Func<HttpRequestMessage, string, Task<(HttpStatusCode Status, string Json)>> handler) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            var (status, json) = await handler(request, body);
            return new HttpResponseMessage(status)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
        }
    }

    private sealed class StubRawRuntimeHandler(Func<HttpRequestMessage, string, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            return await handler(request, body);
        }
    }
}
