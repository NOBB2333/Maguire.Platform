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
}
