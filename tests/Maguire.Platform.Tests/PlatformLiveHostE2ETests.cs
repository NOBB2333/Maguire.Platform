using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Maguire.Abstractions.Identifiers;
using Maguire.Abstractions.Lifecycle;
using Maguire.Abstractions.Ports;
using Maguire.Platform.Application.Contracts;
using Maguire.Platform.Application.Services;
using Maguire.Platform.Domain.Entities;
using Maguire.Platform.Domain.Exceptions;
using Maguire.Platform.Domain.Security;
using Maguire.Platform.Infrastructure.Persistence;
using Maguire.Sdk.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Xunit;
using static Maguire.Platform.Tests.PlatformTestHarness;

namespace Maguire.Platform.Tests;

public sealed class PlatformLiveHostE2ETests
{
    [Fact]
    public async Task WP11_EndToEnd_Platform_Against_Live_MaguireHost_And_Postgres16_Verifies_Rbac_Lifecycle_Disconnect_And_Isolation()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (string platformRoot, string hostDll, string platformApiDll, string ecommerceCsproj) = LocateHostAndEcommerceBinaries();

        string dbName = $"maguire_wp11_{Guid.NewGuid():N}";
        string pgConn = await CreateEphemeralPgDatabaseAsync(dbName, ct);
        string tempRoot = Path.Combine(Path.GetTempPath(), $"maguire_wp11_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        string packagesRoot = Path.Combine(tempRoot, "host_packages");
        string distDir = Path.Combine(tempRoot, "spider_dist");
        Directory.CreateDirectory(packagesRoot);
        Directory.CreateDirectory(distDir);

        const string ecomSigningSecret = "wp11-ecom-storefront-signing-secret";
        const string webhookSecret = "wp11-platform-webhook-secret";
        const string tokenSigningSecret = "wp11-platform-jwt-signing-secret-32chars";
        const string runtimeApiKey = "wp11-runtime-platform-service-key";
        string sharedMasterKeyBase64 = Convert.ToBase64String(SHA256.HashData("wp11-shared-persistent-master-key"u8));

        await using SyntheticEcommerceStorefront storefront = await SyntheticEcommerceStorefront.StartAsync(ecomSigningSecret, ct);

        ProcessHandle? hostProc = null;
        ProcessHandle? platformProc = null;

        try
        {
            // 1. Pack Maguire.Platform.Solutions.Ecommerce via Maguire.Host pack CLI
            string packedArchive = await PackEcommerceSpiderAsync(hostDll, ecommerceCsproj, distDir, ct);
            Assert.True(File.Exists(packedArchive), $"Expected packed archive at {packedArchive}");

            // 2. Start live Maguire.Host (--role all --storage postgres --secret-master-key <shared>)
            string apiKeysEncoded = $"{runtimeApiKey}=tenant-a:true:spiders:write,policies:write,cluster:write,runs:write";
            hostProc = await StartHostProcessAsync(
                hostDll,
                pgConn,
                packagesRoot,
                apiKeysEncoded,
                storefront.Authority,
                sharedMasterKeyBase64,
                ct);

            // 3. Start live Maguire.Platform.Api (--urls http://127.0.0.1:<freeport>)
            string seedUsersJson = JsonSerializer.Serialize(new[]
            {
                new { username = "op-a", displayName = "Tenant A Operator", password = "OpA#Password1", role = "TenantOperator", tenantId = "tenant-a" },
                new { username = "analyst-a", displayName = "Tenant A Analyst", password = "AnalystA#Password1", role = "BusinessAnalyst", tenantId = "tenant-a" },
                new { username = "op-b", displayName = "Tenant B Operator", password = "OpB#Password1", role = "TenantOperator", tenantId = "tenant-b" },
            });

            int platformPort = AllocateFreeLoopbackPort();
            platformProc = await StartPlatformApiProcessAsync(
                platformApiDll,
                pgConn,
                hostProc.HttpUrl,
                runtimeApiKey,
                tokenSigningSecret,
                webhookSecret,
                seedUsersJson,
                ct,
                fixedPort: platformPort,
                ecommerceEnabled: true);

            using HttpClient opAClient = new() { BaseAddress = new Uri(platformProc.HttpUrl) };
            using HttpClient analystAClient = new() { BaseAddress = new Uri(platformProc.HttpUrl) };
            using HttpClient opBClient = new() { BaseAddress = new Uri(platformProc.HttpUrl) };

            string opAToken = await LoginAsync(opAClient, "op-a", "OpA#Password1", ct);
            string analystAToken = await LoginAsync(analystAClient, "analyst-a", "AnalystA#Password1", ct);
            string opBToken = await LoginAsync(opBClient, "op-b", "OpB#Password1", ct);

            opAClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", opAToken);
            analystAClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", analystAToken);
            opBClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", opBToken);

            // Verify DisplayName preserved on login + /auth/me round-trip (P2)
            HttpResponseMessage opALoginDocResp = await opAClient.PostAsJsonAsync("/api/platform/v1/auth/login", new { username = "op-a", password = "OpA#Password1" }, ct);
            opALoginDocResp.EnsureSuccessStatusCode();
            using (JsonDocument loginDoc = JsonDocument.Parse(await opALoginDocResp.Content.ReadAsStringAsync(ct)))
            {
                Assert.Equal("Tenant A Operator", loginDoc.RootElement.GetProperty("user").GetProperty("displayName").GetString());
            }

            // Verify OpenAPI & Health
            HttpResponseMessage readyResp = await opAClient.GetAsync("/health/ready", ct);
            Assert.Equal(HttpStatusCode.OK, readyResp.StatusCode);
            HttpResponseMessage openApiResp = await opAClient.GetAsync("/openapi/platform-v1.json", ct);
            Assert.Equal(HttpStatusCode.OK, openApiResp.StatusCode);

            // 4. RBAC Enforcement: BusinessAnalyst rejected 403 on write/deploy/replay AND governance/cluster read operations
            HttpResponseMessage analystDeployResp = await analystAClient.PostAsJsonAsync("/api/platform/v1/spiders", new
            {
                sourcePath = packedArchive,
                activate = true,
            }, ct);
            Assert.Equal(HttpStatusCode.Forbidden, analystDeployResp.StatusCode);

            HttpResponseMessage analystDsResp = await analystAClient.PostAsJsonAsync("/api/platform/v1/data-sources", new
            {
                dataSourceId = "ecom-denied",
                tenantId = "tenant-a",
                name = "Denied",
                allowedDomains = new[] { storefront.Authority },
                maxConcurrency = 2,
                maxRequestsPerSecond = 10.0,
                protocolAuthorizationNote = "test",
            }, ct);
            Assert.Equal(HttpStatusCode.Forbidden, analystDsResp.StatusCode);

            string[] analystForbiddenGetPaths =
            [
                "/api/platform/v1/data-sources",
                "/api/platform/v1/spiders",
                "/api/platform/v1/runs",
                "/api/platform/v1/alerts/rules",
                "/api/platform/v1/alerts/incidents",
                "/api/platform/v1/monitoring/overview",
            ];
            foreach (string forbiddenPath in analystForbiddenGetPaths)
            {
                HttpResponseMessage resp = await analystAClient.GetAsync(forbiddenPath, ct);
                Assert.Equal(HttpStatusCode.Forbidden, resp.StatusCode);
            }

            // TenantOperator cannot drain shared cluster workers (PlatformAdmin only)
            HttpResponseMessage opADrainResp = await opAClient.PostAsync("/api/platform/v1/workers/worker-1/drain", null, ct);
            Assert.Equal(HttpStatusCode.Forbidden, opADrainResp.StatusCode);

            // 5. Operator A registers DataSource (with server-side encrypted signingSecret) -> deploys & activates Spider -> creates AlertRule -> registers Webhook
            HttpResponseMessage dsResp = await opAClient.PostAsJsonAsync("/api/platform/v1/data-sources", new
            {
                dataSourceId = "ecom-storefront",
                tenantId = "tenant-a",
                name = "Synthetic E-Commerce Storefront",
                allowedDomains = new[] { storefront.Authority },
                maxConcurrency = 6,
                maxRequestsPerSecond = 200.0,
                protocolAuthorizationNote = "Authorized WP11 synthetic e-commerce storefront test harness.",
                secretRef = "config:ecom-storefront",
                signingSecret = ecomSigningSecret,
            }, ct);
            dsResp.EnsureSuccessStatusCode();
            string dsBody = await dsResp.Content.ReadAsStringAsync(ct);
            Assert.DoesNotContain(ecomSigningSecret, dsBody, StringComparison.Ordinal);

            JsonElement listedDs = await GetJsonAsync(opAClient, "/api/platform/v1/data-sources", ct);
            Assert.DoesNotContain(ecomSigningSecret, listedDs.GetRawText(), StringComparison.Ordinal);

            HttpResponseMessage deployResp = await opAClient.PostAsJsonAsync("/api/platform/v1/spiders", new
            {
                sourcePath = packedArchive,
                tenantId = "tenant-a",
                activate = true,
            }, ct);
            Assert.Equal(HttpStatusCode.Created, deployResp.StatusCode);

            JsonElement opsDoc = await GetJsonAsync(opAClient, "/api/platform/v1/spiders/ecommerce-catalog/operations", ct);
            Assert.Equal("ecommerce-catalog", opsDoc.GetProperty("spiderId").GetString());

            HttpResponseMessage alertRuleResp = await opAClient.PostAsJsonAsync("/api/platform/v1/alerts/rules", new
            {
                ruleId = "rule-price-drop-10",
                tenantId = "tenant-a",
                name = "Price Drop >= 10%",
                metricKind = 2, // PriceDropPercent
                thresholdValue = 10,
                isEnabled = true,
            }, ct);
            alertRuleResp.EnsureSuccessStatusCode();

            HttpResponseMessage subResp = await opAClient.PostAsJsonAsync("/api/platform/v1/subscriptions", new
            {
                subscriptionId = "sub-wp11-ecom",
                tenantId = "tenant-a",
                destination = $"{platformProc.HttpUrl.TrimEnd('/')}/api/platform/v1/webhooks/maguire",
                secretRef = (string?)null,
                eventTypeFilter = "ecommerce.product.collected",
                isActive = true,
            }, ct);
            subResp.EnsureSuccessStatusCode();

            // 5b. Batch 3 P0/P1 Cross-Tenant Hijack & Overwrite Defenses (Spiders, AlertRules, Subscriptions, DataSources) + Malformed IDs (400)
            HttpResponseMessage opBHijackDeploy = await opBClient.PostAsJsonAsync("/api/platform/v1/spiders", new
            {
                sourcePath = packedArchive,
                tenantId = "tenant-b",
                activate = true,
            }, ct);
            Assert.Equal(HttpStatusCode.Forbidden, opBHijackDeploy.StatusCode);

            HttpResponseMessage opBHijackControl = await opBClient.PostAsJsonAsync("/api/platform/v1/spiders/ecommerce-catalog/versions/1.0.0/drain", new { }, ct);
            Assert.Equal(HttpStatusCode.Forbidden, opBHijackControl.StatusCode);

            HttpResponseMessage opBSpyOps = await opBClient.GetAsync("/api/platform/v1/spiders/ecommerce-catalog/operations", ct);
            Assert.Equal(HttpStatusCode.Forbidden, opBSpyOps.StatusCode);

            HttpResponseMessage analystSpyOps = await analystAClient.GetAsync("/api/platform/v1/spiders/ecommerce-catalog/operations", ct);
            Assert.Equal(HttpStatusCode.Forbidden, analystSpyOps.StatusCode);

            HttpResponseMessage opBOverwriteRule = await opBClient.PostAsJsonAsync("/api/platform/v1/alerts/rules", new
            {
                ruleId = "rule-price-drop-10",
                tenantId = "tenant-b",
                name = "Hijacked Rule",
                metricKind = 2,
                thresholdValue = 1,
                isEnabled = true,
            }, ct);
            Assert.Equal(HttpStatusCode.Forbidden, opBOverwriteRule.StatusCode);

            HttpResponseMessage opBOverwriteSub = await opBClient.PostAsJsonAsync("/api/platform/v1/subscriptions", new
            {
                subscriptionId = "sub-wp11-ecom",
                tenantId = "tenant-b",
                destination = $"{platformProc.HttpUrl.TrimEnd('/')}/api/platform/v1/webhooks/maguire",
                eventTypeFilter = "ecommerce.product.collected",
                isActive = true,
            }, ct);
            Assert.Equal(HttpStatusCode.Forbidden, opBOverwriteSub.StatusCode);

            HttpResponseMessage badRunIdResp = await opAClient.GetAsync("/api/platform/v1/runs/not-a-number/progress", ct);
            Assert.Equal(HttpStatusCode.BadRequest, badRunIdResp.StatusCode);

            HttpResponseMessage badTaskIdResp = await opAClient.GetAsync("/api/platform/v1/tasks/abc/attempts", ct);
            Assert.Equal(HttpStatusCode.BadRequest, badTaskIdResp.StatusCode);

            // 6. Verify unauthorized domain outside DataSource.AllowedDomains is rejected (403 Forbidden),
            //    raw signingSecret in task/plan input is rejected (400 BadRequest), missing DataSourceId is rejected (400),
            //    and launch Run 1 WITHOUT signingSecret in seed JSON (resolved server-side via secretRef!)
            HttpResponseMessage rawSecretRunResp = await opAClient.PostAsJsonAsync("/api/platform/v1/runs", new
            {
                spiderId = "ecommerce-catalog",
                tenantId = "tenant-a",
                solutionId = "ecommerce",
                dataSourceId = "ecom-storefront",
                sealInput = true,
                tasks = new[]
                {
                    new
                    {
                        kind = "Operation",
                        targetName = "catalog.crawl",
                        input = new { baseUri = storefront.BaseUri, category = "outdoor", pageSize = 3, signingSecret = "forbidden-plaintext" },
                        businessKey = "bad-secret",
                    },
                },
            }, ct);
            Assert.Equal(HttpStatusCode.BadRequest, rawSecretRunResp.StatusCode);

            HttpResponseMessage missingDsRunResp = await opAClient.PostAsJsonAsync("/api/platform/v1/runs", new
            {
                spiderId = "ecommerce-catalog",
                tenantId = "tenant-a",
                solutionId = "ecommerce",
                sealInput = true,
                tasks = new[]
                {
                    new
                    {
                        kind = "Operation",
                        targetName = "catalog.crawl",
                        input = new { baseUri = storefront.BaseUri, category = "outdoor", pageSize = 3 },
                        businessKey = "missing-ds",
                    },
                },
            }, ct);
            Assert.Equal(HttpStatusCode.BadRequest, missingDsRunResp.StatusCode);

            HttpResponseMessage rawSecretPlanResp = await opAClient.PostAsJsonAsync("/api/platform/v1/plans", new
            {
                planId = "plan-bad-secret",
                spiderId = "ecommerce-catalog",
                dataSourceId = "ecom-storefront",
                oneShotAtUtc = DateTimeOffset.UtcNow,
                targetOperation = "catalog.crawl",
                input = new { baseUri = storefront.BaseUri, category = "outdoor", pageSize = 3, signingSecret = "forbidden-plaintext" },
            }, ct);
            Assert.Equal(HttpStatusCode.BadRequest, rawSecretPlanResp.StatusCode);

            HttpResponseMessage missingDsPlanResp = await opAClient.PostAsJsonAsync("/api/platform/v1/plans", new
            {
                planId = "plan-missing-ds",
                spiderId = "ecommerce-catalog",
                oneShotAtUtc = DateTimeOffset.UtcNow,
                targetOperation = "catalog.crawl",
                input = new { baseUri = storefront.BaseUri, category = "outdoor", pageSize = 3 },
            }, ct);
            Assert.Equal(HttpStatusCode.BadRequest, missingDsPlanResp.StatusCode);

            JsonElement badDomainInput = JsonSerializer.SerializeToElement(new
            {
                baseUri = "https://unauthorized.example.invalid",
                category = "outdoor",
                pageSize = 3,
            });
            HttpResponseMessage badDomainResp = await opAClient.PostAsJsonAsync("/api/platform/v1/runs", new
            {
                spiderId = "ecommerce-catalog",
                tenantId = "tenant-a",
                solutionId = "ecommerce",
                dataSourceId = "ecom-storefront",
                sealInput = true,
                tasks = new[]
                {
                    new
                    {
                        kind = "Operation",
                        targetName = "catalog.crawl",
                        input = badDomainInput,
                        businessKey = "bad-domain",
                        sourceId = "ecom-storefront",
                    },
                },
            }, ct);
            Assert.Equal(HttpStatusCode.Forbidden, badDomainResp.StatusCode);

            // 6b. P1 DataSource <-> secretRef consistency across all 3 entry points (LaunchRun, CreatePlan, SubmitTasks)
            HttpResponseMessage mismatchRunResp = await opAClient.PostAsJsonAsync("/api/platform/v1/runs", new
            {
                spiderId = "ecommerce-catalog",
                tenantId = "tenant-a",
                solutionId = "ecommerce",
                dataSourceId = "ecom-storefront",
                sealInput = true,
                tasks = new[]
                {
                    new
                    {
                        kind = "Operation",
                        targetName = "catalog.crawl",
                        input = new { baseUri = storefront.BaseUri, category = "outdoor", pageSize = 3, secretRef = "config:audit-missing" },
                        businessKey = "mismatch-secret-ref-run",
                    },
                },
            }, ct);
            Assert.Equal(HttpStatusCode.BadRequest, mismatchRunResp.StatusCode);

            HttpResponseMessage mismatchPlanResp = await opAClient.PostAsJsonAsync("/api/platform/v1/plans", new
            {
                planId = "plan-mismatch-secret-ref",
                spiderId = "ecommerce-catalog",
                dataSourceId = "ecom-storefront",
                oneShotAtUtc = DateTimeOffset.UtcNow.AddDays(1),
                targetOperation = "catalog.crawl",
                input = new { baseUri = storefront.BaseUri, category = "outdoor", pageSize = 3, secretRef = "config:audit-missing" },
            }, ct);
            Assert.Equal(HttpStatusCode.BadRequest, mismatchPlanResp.StatusCode);

            // Launch an unsealed Run to test SubmitTasks with mismatched secretRef -> 400 and 0 appended tasks
            HttpResponseMessage unsealedLaunchResp = await opAClient.PostAsJsonAsync("/api/platform/v1/runs", new
            {
                spiderId = "ecommerce-catalog",
                tenantId = "tenant-a",
                solutionId = "ecommerce",
                dataSourceId = "ecom-storefront",
                sealInput = false,
                idempotencyKey = "wp11-unsealed-submit-check",
                tasks = new[]
                {
                    new
                    {
                        kind = "Operation",
                        targetName = "sku.quote",
                        input = new { baseUri = storefront.BaseUri, sku = "SKU-01" },
                        businessKey = "quote:SKU-01:initial",
                    },
                },
            }, ct);
            Assert.Equal(HttpStatusCode.Created, unsealedLaunchResp.StatusCode);
            using JsonDocument unsealedLaunchDoc = JsonDocument.Parse(await unsealedLaunchResp.Content.ReadAsStringAsync(ct));
            string unsealedRunId = unsealedLaunchDoc.RootElement.GetProperty("binding").GetProperty("runId").GetString()!;

            HttpResponseMessage mismatchSubmitResp = await opAClient.PostAsJsonAsync($"/api/platform/v1/runs/{unsealedRunId}/tasks", new
            {
                seal = false,
                tasks = new[]
                {
                    new
                    {
                        kind = "Operation",
                        targetName = "sku.quote",
                        input = new { baseUri = storefront.BaseUri, sku = "SKU-02", secretRef = "config:audit-missing" },
                        businessKey = "quote:SKU-02:mismatch",
                    },
                },
            }, ct);
            Assert.Equal(HttpStatusCode.BadRequest, mismatchSubmitResp.StatusCode);

            await using (NpgsqlConnection checkPg = new(pgConn))
            {
                await checkPg.OpenAsync(ct);
                Assert.Equal(0L, await ExecuteScalarInt64Async(checkPg, "SELECT COUNT(*) FROM runtime.plan WHERE plan_id = 'plan-mismatch-secret-ref';", ct));
                Assert.Equal(0L, await ExecuteScalarInt64Async(checkPg, "SELECT COUNT(*) FROM platform.plan_registry WHERE planid = 'plan-mismatch-secret-ref';", ct));
                Assert.Equal(1L, await ExecuteScalarInt64Async(checkPg, "SELECT COUNT(*) FROM runtime.task WHERE run_id = @rid;", ct, ("rid", long.Parse(unsealedRunId, CultureInfo.InvariantCulture))));
            }

            // 6c. P1 Single authoritative bound DataSourceId enforcement (DataSource A vs B in same tenant & domain)
            const string secondSourceSecret = "ecom-second-source-hmac-secret-999";
            HttpResponseMessage dsBResp = await opAClient.PostAsJsonAsync("/api/platform/v1/data-sources", new
            {
                dataSourceId = "ecom-storefront-b",
                tenantId = "tenant-a",
                name = "Ecommerce Synthetic Storefront B",
                allowedDomains = new[] { storefront.Authority },
                maxConcurrency = 4,
                maxRequestsPerSecond = 25.0,
                protocolAuthorizationNote = "Synthetic loopback storefront B for single-DataSourceId binding check.",
                secretRef = "config:ecom-storefront-b",
                signingSecret = secondSourceSecret,
            }, ct);
            dsBResp.EnsureSuccessStatusCode();

            long runRegistryBeforeOverride;
            long tasksBeforeOverride;
            long vaultBeforeOverride;
            long runtimePlansBeforeOverride;
            long platformPlansBeforeOverride;
            await using (NpgsqlConnection beforePg = new(pgConn))
            {
                await beforePg.OpenAsync(ct);
                runRegistryBeforeOverride = await ExecuteScalarInt64Async(beforePg, "SELECT COUNT(*) FROM platform.run_registry;", ct);
                tasksBeforeOverride = await ExecuteScalarInt64Async(beforePg, "SELECT COUNT(*) FROM runtime.task WHERE run_id = @rid;", ct, ("rid", long.Parse(unsealedRunId, CultureInfo.InvariantCulture)));
                vaultBeforeOverride = await ExecuteScalarInt64Async(beforePg, "SELECT COUNT(*) FROM runtime.tenant_secret;", ct);
                runtimePlansBeforeOverride = await ExecuteScalarInt64Async(beforePg, "SELECT COUNT(*) FROM runtime.plan;", ct);
                platformPlansBeforeOverride = await ExecuteScalarInt64Async(beforePg, "SELECT COUNT(*) FROM platform.plan_registry;", ct);
            }

            HttpResponseMessage overrideLaunchResp = await opAClient.PostAsJsonAsync("/api/platform/v1/runs", new
            {
                spiderId = "ecommerce-catalog",
                tenantId = "tenant-a",
                solutionId = "ecommerce",
                dataSourceId = "ecom-storefront",
                sealInput = true,
                tasks = new[]
                {
                    new
                    {
                        kind = "Operation",
                        targetName = "sku.quote",
                        sourceId = "ecom-storefront-b",
                        input = new { baseUri = storefront.BaseUri, sku = "SKU-02", secretRef = "config:ecom-storefront-b" },
                        businessKey = "override-ds-launch-check",
                    },
                },
            }, ct);
            Assert.Equal(HttpStatusCode.BadRequest, overrideLaunchResp.StatusCode);

            HttpResponseMessage overrideSubmitResp = await opAClient.PostAsJsonAsync($"/api/platform/v1/runs/{unsealedRunId}/tasks", new
            {
                seal = false,
                tasks = new[]
                {
                    new
                    {
                        kind = "Operation",
                        targetName = "sku.quote",
                        sourceId = "ecom-storefront-b",
                        input = new { baseUri = storefront.BaseUri, sku = "SKU-02", secretRef = "config:ecom-storefront-b" },
                        businessKey = "override-ds-submit-check",
                    },
                },
            }, ct);
            Assert.Equal(HttpStatusCode.BadRequest, overrideSubmitResp.StatusCode);

            // Duplicate case-variant keys ("sourceId" + "SourceId") in raw JSON payload MUST return 400 and append 0 tasks
            string dupCaseRawSubmitJson = $$"""
                {
                  "seal": false,
                  "tasks": [
                    {
                      "kind": "Operation",
                      "targetName": "sku.quote",
                      "input": {
                        "baseUri": "{{storefront.BaseUri}}",
                        "sku": "SKU-02",
                        "sourceId": "ecom-storefront",
                        "SourceId": "ecom-storefront-b"
                      },
                      "businessKey": "dup-case-submit-check"
                    }
                  ]
                }
                """;
            using StringContent dupCaseSubmitContent = new(dupCaseRawSubmitJson, Encoding.UTF8, "application/json");
            HttpResponseMessage dupCaseSubmitResp = await opAClient.PostAsync($"/api/platform/v1/runs/{unsealedRunId}/tasks", dupCaseSubmitContent, ct);
            Assert.Equal(HttpStatusCode.BadRequest, dupCaseSubmitResp.StatusCode);

            string dupCaseRawLaunchJson = $$"""
                {
                  "spiderId": "ecommerce-catalog",
                  "tenantId": "tenant-a",
                  "solutionId": "ecommerce",
                  "dataSourceId": "ecom-storefront",
                  "sealInput": true,
                  "tasks": [
                    {
                      "kind": "Operation",
                      "targetName": "sku.quote",
                      "input": {
                        "baseUri": "{{storefront.BaseUri}}",
                        "sku": "SKU-02",
                        "sourceId": "ecom-storefront",
                        "SourceId": "ecom-storefront-b"
                      },
                      "businessKey": "dup-case-launch-check"
                    }
                  ]
                }
                """;
            using StringContent dupCaseLaunchContent = new(dupCaseRawLaunchJson, Encoding.UTF8, "application/json");
            HttpResponseMessage dupCaseLaunchResp = await opAClient.PostAsync("/api/platform/v1/runs", dupCaseLaunchContent, ct);
            Assert.Equal(HttpStatusCode.BadRequest, dupCaseLaunchResp.StatusCode);

            // Raw HTTP pre-binding duplicate case-insensitive keys across top-level, tasks[0] envelope (both A/B orders), and CreatePlan
            string[] rawDupPayloads =
            [
                // 1) Top-level LaunchRun duplicate dataSourceId
                $$"""
                {
                  "spiderId": "ecommerce-catalog",
                  "tenantId": "tenant-a",
                  "solutionId": "ecommerce",
                  "dataSourceId": "ecom-storefront",
                  "DataSourceId": "ecom-storefront-b",
                  "sealInput": true,
                  "tasks": [{ "kind": "Operation", "targetName": "sku.quote", "input": { "baseUri": "{{storefront.BaseUri}}", "sku": "SKU-02" } }]
                }
                """,
                // 2) tasks[0] envelope sourceId=B then SourceId=A on LaunchRun
                $$"""
                {
                  "spiderId": "ecommerce-catalog",
                  "tenantId": "tenant-a",
                  "solutionId": "ecommerce",
                  "dataSourceId": "ecom-storefront",
                  "sealInput": true,
                  "tasks": [{ "kind": "Operation", "targetName": "sku.quote", "sourceId": "ecom-storefront-b", "SourceId": "ecom-storefront", "input": { "baseUri": "{{storefront.BaseUri}}", "sku": "SKU-02" } }]
                }
                """,
                // 3) tasks[0] envelope sourceId=A then SourceId=B on LaunchRun
                $$"""
                {
                  "spiderId": "ecommerce-catalog",
                  "tenantId": "tenant-a",
                  "solutionId": "ecommerce",
                  "dataSourceId": "ecom-storefront",
                  "sealInput": true,
                  "tasks": [{ "kind": "Operation", "targetName": "sku.quote", "sourceId": "ecom-storefront", "SourceId": "ecom-storefront-b", "input": { "baseUri": "{{storefront.BaseUri}}", "sku": "SKU-02" } }]
                }
                """,
            ];
            foreach (string rawPayload in rawDupPayloads)
            {
                using StringContent content = new(rawPayload, Encoding.UTF8, "application/json");
                HttpResponseMessage resp = await opAClient.PostAsync("/api/platform/v1/runs", content, ct);
                Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
            }

            string[] rawSubmitEnvelopeDupPayloads =
            [
                $$"""
                {
                  "seal": false,
                  "tasks": [{ "kind": "Operation", "targetName": "sku.quote", "sourceId": "ecom-storefront-b", "SourceId": "ecom-storefront", "input": { "baseUri": "{{storefront.BaseUri}}", "sku": "SKU-02" }, "businessKey": "dup-env-1" }]
                }
                """,
                $$"""
                {
                  "seal": false,
                  "tasks": [{ "kind": "Operation", "targetName": "sku.quote", "sourceId": "ecom-storefront", "SourceId": "ecom-storefront-b", "input": { "baseUri": "{{storefront.BaseUri}}", "sku": "SKU-02" }, "businessKey": "dup-env-2" }]
                }
                """,
            ];
            foreach (string rawPayload in rawSubmitEnvelopeDupPayloads)
            {
                using StringContent content = new(rawPayload, Encoding.UTF8, "application/json");
                HttpResponseMessage resp = await opAClient.PostAsync($"/api/platform/v1/runs/{unsealedRunId}/tasks", content, ct);
                Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
            }

            string[] rawPlanDupPayloads =
            [
                $$"""
                {
                  "planId": "plan-dup-top-1",
                  "spiderId": "ecommerce-catalog",
                  "dataSourceId": "ecom-storefront",
                  "DataSourceId": "ecom-storefront-b",
                  "oneShotAtUtc": "2027-01-01T00:00:00Z",
                  "targetOperation": "catalog.crawl",
                  "input": { "baseUri": "{{storefront.BaseUri}}", "category": "outdoor", "pageSize": 3 }
                }
                """,
                $$"""
                {
                  "planId": "plan-dup-nested-1",
                  "spiderId": "ecommerce-catalog",
                  "dataSourceId": "ecom-storefront",
                  "oneShotAtUtc": "2027-01-01T00:00:00Z",
                  "targetOperation": "catalog.crawl",
                  "input": { "baseUri": "{{storefront.BaseUri}}", "category": "outdoor", "pageSize": 3, "sourceId": "ecom-storefront-b", "SourceId": "ecom-storefront" }
                }
                """,
            ];
            foreach (string rawPayload in rawPlanDupPayloads)
            {
                using StringContent content = new(rawPayload, Encoding.UTF8, "application/json");
                HttpResponseMessage resp = await opAClient.PostAsync("/api/platform/v1/plans", content, ct);
                Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
            }

            await using (NpgsqlConnection afterPg = new(pgConn))
            {
                await afterPg.OpenAsync(ct);
                Assert.Equal(runRegistryBeforeOverride, await ExecuteScalarInt64Async(afterPg, "SELECT COUNT(*) FROM platform.run_registry;", ct));
                Assert.Equal(tasksBeforeOverride, await ExecuteScalarInt64Async(afterPg, "SELECT COUNT(*) FROM runtime.task WHERE run_id = @rid;", ct, ("rid", long.Parse(unsealedRunId, CultureInfo.InvariantCulture))));
                Assert.Equal(vaultBeforeOverride, await ExecuteScalarInt64Async(afterPg, "SELECT COUNT(*) FROM runtime.tenant_secret;", ct));
                Assert.Equal(runtimePlansBeforeOverride, await ExecuteScalarInt64Async(afterPg, "SELECT COUNT(*) FROM runtime.plan;", ct));
                Assert.Equal(platformPlansBeforeOverride, await ExecuteScalarInt64Async(afterPg, "SELECT COUNT(*) FROM platform.plan_registry;", ct));
            }

            // Valid SubmitTasks on unsealed Run with seal=true completes cleanly
            HttpResponseMessage validSubmitResp = await opAClient.PostAsJsonAsync($"/api/platform/v1/runs/{unsealedRunId}/tasks", new
            {
                seal = true,
                tasks = new[]
                {
                    new
                    {
                        kind = "Operation",
                        targetName = "sku.quote",
                        input = new { baseUri = storefront.BaseUri, sku = "SKU-02", secretRef = "config:ecom-storefront" },
                        businessKey = "quote:SKU-02:valid",
                    },
                },
            }, ct);
            validSubmitResp.EnsureSuccessStatusCode();
            await WaitForRunStateAsync(opAClient, unsealedRunId, "Succeeded", TimeSpan.FromSeconds(25), ct);

            storefront.ConfigureFlakySku("SKU-07", failuresBeforeSuccess: 2);

            JsonElement seedInput = JsonSerializer.SerializeToElement(new
            {
                baseUri = storefront.BaseUri,
                category = "outdoor",
                pageSize = 3,
            });

            HttpResponseMessage launchResp = await opAClient.PostAsJsonAsync("/api/platform/v1/runs", new
            {
                spiderId = "ecommerce-catalog",
                tenantId = "tenant-a",
                solutionId = "ecommerce",
                dataSourceId = "ecom-storefront",
                sealInput = true,
                idempotencyKey = "wp11-run-1",
                tasks = new[]
                {
                    new
                    {
                        kind = "Operation",
                        targetName = "catalog.crawl",
                        input = seedInput,
                        businessKey = "outdoor:start",
                        sourceId = "ecom-storefront",
                        authorizationScope = "tenant:tenant-a",
                        sessionAffinityKey = "ecom-sess-1",
                    },
                },
            }, ct);
            Assert.Equal(HttpStatusCode.Created, launchResp.StatusCode);
            using JsonDocument launchDoc = JsonDocument.Parse(await launchResp.Content.ReadAsStringAsync(ct));
            string run1Id = launchDoc.RootElement.GetProperty("binding").GetProperty("runId").GetString()!;

            // Wait for Run 1 to settle in CompletedWithErrors (6 healthy SKUs done, SKU-07 Dead after 2 attempts)
            await WaitForRunStateAsync(opAClient, run1Id, "CompletedWithErrors", TimeSpan.FromSeconds(30), ct);
            string deadTaskId = await WaitForDeadTaskIdAsync(opAClient, run1Id, "SKU-07", TimeSpan.FromSeconds(15), ct);

            // Inspect task attempts via Platform API
            JsonElement attemptsDoc = await GetJsonAsync(opAClient, $"/api/platform/v1/tasks/{deadTaskId}/attempts", ct);
            Assert.True(attemptsDoc.GetProperty("items").GetArrayLength() >= 1);

            // Analyst A cannot replay task (403 Forbidden), and Tenant B cannot replay Tenant A's task (403 Forbidden)
            HttpResponseMessage analystReplayResp = await analystAClient.PostAsJsonAsync($"/api/platform/v1/tasks/{deadTaskId}/replay", new
            {
                reason = "unauthorized analyst attempt",
            }, ct);
            Assert.Equal(HttpStatusCode.Forbidden, analystReplayResp.StatusCode);

            HttpResponseMessage opBReplayResp = await opBClient.PostAsJsonAsync($"/api/platform/v1/tasks/{deadTaskId}/replay", new
            {
                reason = "cross-tenant replay attempt",
            }, ct);
            Assert.Equal(HttpStatusCode.Forbidden, opBReplayResp.StatusCode);

            HttpResponseMessage unknownReplayResp = await opBClient.PostAsJsonAsync("/api/platform/v1/tasks/9999999/replay", new
            {
                reason = "unknown task replay attempt",
            }, ct);
            Assert.Equal(HttpStatusCode.NotFound, unknownReplayResp.StatusCode);

            // Operator A replays failed SKU-07
            HttpResponseMessage replayResp = await opAClient.PostAsJsonAsync($"/api/platform/v1/tasks/{deadTaskId}/replay", new
            {
                reason = "transient upstream 503 cleared",
            }, ct);
            replayResp.EnsureSuccessStatusCode();

            // Wait for Run 1 to reach Succeeded and all 7 webhook deliveries to land in ecommerce_product_snapshot
            await WaitForRunStateAsync(opAClient, run1Id, "Succeeded", TimeSpan.FromSeconds(30), ct);
            await WaitForProductCountAsync(analystAClient, 7, TimeSpan.FromSeconds(20), ct);

            // Verify Analyst A can read products (200) and Tenant B is strictly isolated (0 rows / 403)
            JsonElement productsPage = await GetJsonAsync(analystAClient, "/api/platform/v1/ecommerce/products?pageSize=50", ct);
            Assert.Equal(7, productsPage.GetProperty("totalCount").GetInt64());

            JsonElement opBProducts = await GetJsonAsync(opBClient, "/api/platform/v1/ecommerce/products?pageSize=50", ct);
            Assert.Equal(0, opBProducts.GetProperty("totalCount").GetInt64());

            HttpResponseMessage opBCrossTenant = await opBClient.GetAsync("/api/platform/v1/ecommerce/products?tenantId=tenant-a", ct);
            Assert.Equal(HttpStatusCode.Forbidden, opBCrossTenant.StatusCode);

            HttpResponseMessage opBRunProgress = await opBClient.GetAsync($"/api/platform/v1/runs/{run1Id}/progress", ct);
            Assert.Equal(HttpStatusCode.Forbidden, opBRunProgress.StatusCode);

            HttpResponseMessage analystRunProgress = await analystAClient.GetAsync($"/api/platform/v1/runs/{run1Id}/progress", ct);
            Assert.Equal(HttpStatusCode.Forbidden, analystRunProgress.StatusCode);
            HttpResponseMessage analystRunEvents = await analystAClient.GetAsync($"/api/platform/v1/runs/{run1Id}/events?once=true", ct);
            Assert.Equal(HttpStatusCode.Forbidden, analystRunEvents.StatusCode);

            // Verify AuthorizationScope forgery rejected (403) and SSE Last-Event-ID header accepted (200)
            HttpResponseMessage forgedScopeRun = await opAClient.PostAsJsonAsync("/api/platform/v1/runs", new
            {
                spiderId = "ecommerce-catalog",
                tenantId = "tenant-a",
                solutionId = "ecommerce",
                dataSourceId = "ecom-storefront",
                sealInput = true,
                tasks = new[]
                {
                    new
                    {
                        kind = "Operation",
                        targetName = "catalog.crawl",
                        input = seedInput,
                        authorizationScope = "tenant:tenant-b",
                    },
                },
            }, ct);
            Assert.Equal(HttpStatusCode.Forbidden, forgedScopeRun.StatusCode);

            using (HttpRequestMessage sseReq = new(HttpMethod.Get, $"/api/platform/v1/runs/{run1Id}/events?once=true"))
            {
                sseReq.Headers.TryAddWithoutValidation("Last-Event-ID", "0");
                using HttpResponseMessage sseResp = await opAClient.SendAsync(sseReq, ct);
                Assert.Equal(HttpStatusCode.OK, sseResp.StatusCode);
                string sseBody = await sseResp.Content.ReadAsStringAsync(ct);
                Assert.Contains("event:", sseBody, StringComparison.Ordinal);
            }

            // 7. Round 2 Price-Change Pass -> triggers ecommerce_price_history + PriceDropPercent AlertIncident
            storefront.UpdateSkuPrice("SKU-01", 100.00m); // dropped from 150.00 -> 100.00 (-33.3%)

            HttpResponseMessage launch2Resp = await opAClient.PostAsJsonAsync("/api/platform/v1/runs", new
            {
                spiderId = "ecommerce-catalog",
                tenantId = "tenant-a",
                solutionId = "ecommerce",
                dataSourceId = "ecom-storefront",
                sealInput = true,
                idempotencyKey = "wp11-run-2",
                tasks = new[]
                {
                    new
                    {
                        kind = "Operation",
                        targetName = "catalog.crawl",
                        input = seedInput,
                        businessKey = "outdoor:start",
                        sourceId = "ecom-storefront",
                        authorizationScope = "tenant:tenant-a",
                        sessionAffinityKey = "ecom-sess-2",
                    },
                },
            }, ct);
            launch2Resp.EnsureSuccessStatusCode();
            using JsonDocument launch2Doc = JsonDocument.Parse(await launch2Resp.Content.ReadAsStringAsync(ct));
            string run2Id = launch2Doc.RootElement.GetProperty("binding").GetProperty("runId").GetString()!;

            await WaitForRunStateAsync(opAClient, run2Id, "Succeeded", TimeSpan.FromSeconds(30), ct);
            await WaitForConditionAsync(async () =>
            {
                JsonElement h = await GetJsonAsync(analystAClient, "/api/platform/v1/ecommerce/products/SKU-01/history", ct);
                return h.GetProperty("items").GetArrayLength() >= 2;
            }, TimeSpan.FromSeconds(20), "SKU-01 price history update", ct);

            JsonElement incidentsDoc = await GetJsonAsync(opAClient, "/api/platform/v1/alerts/incidents", ct);
            Assert.True(incidentsDoc.GetProperty("items").GetArrayLength() >= 1);

            // 8. Export CSV & NDJSON + verify audit logs
            HttpResponseMessage csvResp = await analystAClient.GetAsync("/api/platform/v1/ecommerce/products/export?format=csv", ct);
            csvResp.EnsureSuccessStatusCode();
            string csv = await csvResp.Content.ReadAsStringAsync(ct);
            for (int i = 1; i <= 7; i++)
            {
                Assert.Contains($"SKU-0{i}", csv, StringComparison.Ordinal);
            }

            HttpResponseMessage ndjsonResp = await analystAClient.GetAsync("/api/platform/v1/ecommerce/products/export?format=ndjson", ct);
            ndjsonResp.EnsureSuccessStatusCode();
            string ndjson = await ndjsonResp.Content.ReadAsStringAsync(ct);
            string[] ndjsonLines = ndjson.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            Assert.Equal(7, ndjsonLines.Length);

            JsonElement auditDoc = await GetJsonAsync(opAClient, "/api/platform/v1/audit-logs?limit=50", ct);
            string[] actions = auditDoc.GetProperty("items").EnumerateArray()
                .Select(static e => e.GetProperty("action").GetString() ?? string.Empty)
                .ToArray();
            Assert.Contains("datasource.upsert", actions);
            Assert.Contains("spider.deploy", actions);
            Assert.Contains("run.launch", actions);
            Assert.Contains("task.replay", actions);
            Assert.Contains("ecommerce.export", actions);

            // 8b. Cross-Tenant Plan Isolation + Scheduled Plan -> Host Fire (with DataSource secret injection)
            storefront.UpdateSkuPrice("SKU-03", 77.00m);
            HttpResponseMessage planCreateResp = await opAClient.PostAsJsonAsync("/api/platform/v1/plans", new
            {
                planId = "plan-wp11-oneshot",
                spiderId = "ecommerce-catalog",
                dataSourceId = "ecom-storefront",
                oneShotAtUtc = DateTimeOffset.UtcNow,
                targetOperation = "catalog.crawl",
                input = seedInput,
                sealInput = true,
                enabled = true,
            }, ct);
            planCreateResp.EnsureSuccessStatusCode();

            HttpResponseMessage opAGetPlan = await opAClient.GetAsync("/api/platform/v1/plans/plan-wp11-oneshot", ct);
            Assert.Equal(HttpStatusCode.OK, opAGetPlan.StatusCode);
            HttpResponseMessage opBGetPlan = await opBClient.GetAsync("/api/platform/v1/plans/plan-wp11-oneshot", ct);
            Assert.Equal(HttpStatusCode.Forbidden, opBGetPlan.StatusCode);
            HttpResponseMessage opBPatchPlan = await opBClient.PatchAsJsonAsync("/api/platform/v1/plans/plan-wp11-oneshot", new { enabled = false }, ct);
            Assert.Equal(HttpStatusCode.Forbidden, opBPatchPlan.StatusCode);
            HttpResponseMessage missingPlan = await opAClient.GetAsync("/api/platform/v1/plans/plan-does-not-exist", ct);
            Assert.Equal(HttpStatusCode.NotFound, missingPlan.StatusCode);

            await WaitForConditionAsync(async () =>
            {
                JsonElement h = await GetJsonAsync(analystAClient, "/api/platform/v1/ecommerce/products/SKU-03/history", ct);
                return h.GetProperty("items").EnumerateArray().Any(item => item.GetProperty("newPrice").GetDecimal() == 77.00m);
            }, TimeSpan.FromSeconds(25), "Scheduled plan execution reconciled SKU-03=77.00", ct);

            // 9. Platform Disconnect & Recovery Resilience (TECHNICAL-SPEC §13.5):
            //    Update SKU-02 price, launch slow Run via Platform API, immediately stop Maguire.Platform.Api mid-Run,
            //    verify Maguire.Host completes independently, then restart Platform API on the same port and verify
            //    pending Outbox webhook deliveries are reconciled into ecommerce.product_snapshot!
            storefront.UpdateSkuPrice("SKU-02", 88.00m);
            storefront.ItemDelayMs = 350;
            HttpResponseMessage launch3Resp = await opAClient.PostAsJsonAsync("/api/platform/v1/runs", new
            {
                spiderId = "ecommerce-catalog",
                tenantId = "tenant-a",
                solutionId = "ecommerce",
                dataSourceId = "ecom-storefront",
                sealInput = true,
                idempotencyKey = "wp11-run-3-disconnect",
                tasks = new[]
                {
                    new
                    {
                        kind = "Operation",
                        targetName = "catalog.crawl",
                        input = seedInput,
                        businessKey = "outdoor:start",
                        sourceId = "ecom-storefront",
                        authorizationScope = "tenant:tenant-a",
                        sessionAffinityKey = "ecom-sess-3",
                    },
                },
            }, ct);
            launch3Resp.EnsureSuccessStatusCode();
            using JsonDocument launch3Doc = JsonDocument.Parse(await launch3Resp.Content.ReadAsStringAsync(ct));
            string run3Id = launch3Doc.RootElement.GetProperty("binding").GetProperty("runId").GetString()!;

            // Kill Platform API immediately while Host is executing Run 3!
            await platformProc.DisposeAsync();
            platformProc = null;

            // Keep Platform API offline for >= 2.5s (2.7s) while Host executes Run 3 offline, then bring Platform API back online on the same port
            await Task.Delay(2700, ct);

            platformProc = await StartPlatformApiProcessAsync(
                platformApiDll,
                pgConn,
                hostProc.HttpUrl,
                runtimeApiKey,
                tokenSigningSecret,
                webhookSecret,
                seedUsersJson,
                ct,
                fixedPort: platformPort,
                ecommerceEnabled: true);

            using HttpClient restartedOpAClient = new() { BaseAddress = new Uri(platformProc.HttpUrl) };
            string restartedToken = await LoginAsync(restartedOpAClient, "op-a", "OpA#Password1", ct);
            restartedOpAClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", restartedToken);

            using RemoteMaguireClient directHostClient = new(new RemoteMaguireClientOptions
            {
                BaseAddress = new Uri(hostProc.HttpUrl),
                BearerToken = runtimeApiKey,
            });
            RunId run3Parsed = RunId.Parse(run3Id, CultureInfo.InvariantCulture);
            RunProgressSnapshot finalProgress = await WaitForDirectHostRunSucceededAsync(directHostClient, run3Parsed, TimeSpan.FromSeconds(30), ct);
            Assert.Equal(RunState.Succeeded, finalProgress.State);

            RemoteResultsPage hostResults = await directHostClient.QueryRunResultsAsync(run3Parsed, limit: 50, ct: ct);
            Assert.True(hostResults.Items.Count >= 10); // 3 catalog page summaries + 7 product results

            // Verify Outbox webhook deliveries from the Host run & scheduled plan reconciled into Platform ecommerce.product_snapshot
            await WaitForConditionAsync(async () =>
            {
                JsonElement h = await GetJsonAsync(restartedOpAClient, "/api/platform/v1/ecommerce/products/SKU-02/history", ct);
                return h.GetProperty("items").EnumerateArray().Any(item => item.GetProperty("newPrice").GetDecimal() == 88.00m);
            }, TimeSpan.FromSeconds(25), "SKU-02 Outbox webhook recovery after Platform restart", ct);

            // Wait for all 7 Run-3 product events to be reconciled into platform.webhook_inbox with exact 7 == 7 bidirectional reconciliation
            long run3IdNum = long.Parse(run3Id, CultureInfo.InvariantCulture);
            await WaitForConditionAsync(async () =>
            {
                await using NpgsqlConnection checkConn = new(pgConn);
                await checkConn.OpenAsync(ct);
                long run3OutboxDelivered = await ExecuteScalarInt64Async(
                    checkConn,
                    "SELECT COUNT(*) FROM events.outbox WHERE run_id = @rid AND event_type = 'ecommerce.product.collected' AND delivery_state = 1;",
                    ct,
                    ("rid", run3IdNum));
                long run3InboxCount = await ExecuteScalarInt64Async(
                    checkConn,
                    """
                    SELECT COUNT(*)
                    FROM platform.webhook_inbox w
                    JOIN events.outbox o ON w.eventid = o.event_id::text
                    WHERE o.run_id = @rid
                      AND o.event_type = 'ecommerce.product.collected'
                      AND o.delivery_state = 1
                      AND w.eventtype = 'ecommerce.product.collected'
                      AND w.tenantid = 'tenant-a';
                    """,
                    ct,
                    ("rid", run3IdNum));
                long run3Snapshots = await ExecuteScalarInt64Async(
                    checkConn,
                    "SELECT COUNT(DISTINCT sku) FROM ecommerce.product_snapshot WHERE tenantid = 'tenant-a' AND lastrunid = @ridStr;",
                    ct,
                    ("ridStr", run3Id));
                return run3OutboxDelivered == 7 && run3InboxCount == 7 && run3Snapshots == 7;
            }, TimeSpan.FromSeconds(25), "All 7 Run-3 product events delivered and reconciled into tenant-a webhook_inbox & product_snapshot", ct);

            await using (NpgsqlConnection reconcileConn = new(pgConn))
            {
                await reconcileConn.OpenAsync(ct);
                Assert.Equal(7L, await ExecuteScalarInt64Async(
                    reconcileConn,
                    "SELECT COUNT(*) FROM events.outbox WHERE run_id = @rid AND event_type = 'ecommerce.product.collected';",
                    ct,
                    ("rid", run3IdNum)));
                Assert.Equal(7L, await ExecuteScalarInt64Async(
                    reconcileConn,
                    "SELECT COUNT(DISTINCT event_id) FROM events.outbox WHERE run_id = @rid AND event_type = 'ecommerce.product.collected';",
                    ct,
                    ("rid", run3IdNum)));
                Assert.Equal(7L, await ExecuteScalarInt64Async(
                    reconcileConn,
                    "SELECT COUNT(*) FROM events.outbox WHERE run_id = @rid AND event_type = 'ecommerce.product.collected' AND delivery_state = 1;",
                    ct,
                    ("rid", run3IdNum)));
                Assert.Equal(7L, await ExecuteScalarInt64Async(
                    reconcileConn,
                    """
                    SELECT COUNT(*)
                    FROM platform.webhook_inbox w
                    JOIN events.outbox o ON w.eventid = o.event_id::text
                    WHERE o.run_id = @rid
                      AND o.event_type = 'ecommerce.product.collected'
                      AND w.eventtype = 'ecommerce.product.collected'
                      AND w.tenantid = 'tenant-a';
                    """,
                    ct,
                    ("rid", run3IdNum)));
                Assert.Equal(0L, await ExecuteScalarInt64Async(
                    reconcileConn,
                    """
                    SELECT COUNT(*) FROM (
                        SELECT o.event_id::text AS eid
                        FROM events.outbox o
                        WHERE o.run_id = @rid
                          AND o.event_type = 'ecommerce.product.collected'
                        EXCEPT
                        SELECT w.eventid AS eid
                        FROM platform.webhook_inbox w
                        WHERE w.tenantid = 'tenant-a'
                          AND w.eventtype = 'ecommerce.product.collected'
                    ) AS outbox_minus_inbox;
                    """,
                    ct,
                    ("rid", run3IdNum)));
                Assert.Equal(0L, await ExecuteScalarInt64Async(
                    reconcileConn,
                    """
                    SELECT COUNT(*) FROM (
                        SELECT w.eventid AS eid
                        FROM platform.webhook_inbox w
                        JOIN ecommerce.product_snapshot s ON s.lasteventid = w.eventid
                        WHERE w.tenantid = 'tenant-a'
                          AND w.eventtype = 'ecommerce.product.collected'
                          AND s.lastrunid = @ridStr
                        EXCEPT
                        SELECT o.event_id::text AS eid
                        FROM events.outbox o
                        WHERE o.run_id = @rid
                          AND o.event_type = 'ecommerce.product.collected'
                          AND o.delivery_state = 1
                    ) AS inbox_run3_minus_outbox;
                    """,
                    ct,
                    ("rid", run3IdNum),
                    ("ridStr", run3Id)));
                Assert.Equal(7L, await ExecuteScalarInt64Async(
                    reconcileConn,
                    "SELECT COUNT(DISTINCT sku) FROM ecommerce.product_snapshot WHERE tenantid = 'tenant-a' AND lastrunid = @ridStr;",
                    ct,
                    ("ridStr", run3Id)));
                Assert.Equal(7L, await ExecuteScalarInt64Async(
                    reconcileConn,
                    """
                    SELECT COUNT(*)
                    FROM assets.reference r
                    JOIN assets.object o ON r.tenant_id = o.tenant_id AND r.sha256_digest = o.sha256_digest
                    WHERE r.run_id = @rid
                      AND COALESCE(o.object_key, '') <> ''
                      AND o.length_bytes > 0;
                    """,
                    ct,
                    ("rid", run3IdNum)));
            }

            // 10. Strict Database Ownership & P0-3 Zero-Plaintext Secret Scan in PostgreSQL 16
            await VerifyPostgresSchemaOwnershipAsync(pgConn, ct);
            await VerifyZeroPlaintextSecretInPostgresAsync(pgConn, ecomSigningSecret, run3Id, ct);
            VerifyPlatformSourceDoesNotReferenceInternalFrameworkSchemas(platformRoot);
        }
        finally
        {
            if (platformProc is not null)
            {
                await platformProc.DisposeAsync();
            }

            if (hostProc is not null)
            {
                await hostProc.DisposeAsync();
            }

            if (Directory.Exists(tempRoot))
            {
                try
                {
                    Directory.Delete(tempRoot, recursive: true);
                }
                catch
                {
                }
            }

            await DropEphemeralPgDatabaseAsync(dbName);
        }
    }

    [Fact]
    public async Task PG16_L8_Concurrent_FirstWrite_Races_PreInstall_And_TrustedWebhookDestination_Enforce_Tenant_Security()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (_, string hostDll, string platformApiDll, string ecommerceCsproj) = LocateHostAndEcommerceBinaries();

        string dbName = $"maguire_pg_l8_{Guid.NewGuid():N}";
        string pgConn = await CreateEphemeralPgDatabaseAsync(dbName, ct);
        string tempRoot = Path.Combine(Path.GetTempPath(), $"maguire_pg_l8_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        string packagesRoot = Path.Combine(tempRoot, "host_packages");
        string distDir = Path.Combine(tempRoot, "spider_dist");
        Directory.CreateDirectory(packagesRoot);
        Directory.CreateDirectory(distDir);

        const string webhookSecret = "pg-l8-webhook-secret-value";
        const string tokenSigningSecret = "pg-l8-token-signing-secret-32chars!!";
        const string runtimeApiKey = "pg-l8-runtime-service-key";
        string sharedMasterKeyBase64 = Convert.ToBase64String(SHA256.HashData("pg-l8-shared-master-key"u8));

        ProcessHandle? hostProc = null;
        ProcessHandle? platformProc = null;

        try
        {
            string packedArchive = await PackEcommerceSpiderAsync(hostDll, ecommerceCsproj, distDir, ct);
            string apiKeysEncoded = $"{runtimeApiKey}=tenant-a:true:spiders:write,policies:write,cluster:write,runs:write";
            hostProc = await StartHostProcessAsync(
                hostDll,
                pgConn,
                packagesRoot,
                apiKeysEncoded,
                "127.0.0.1:59999",
                sharedMasterKeyBase64,
                ct);

            string seedUsersJson = JsonSerializer.Serialize(new[]
            {
                new { username = "op-a", displayName = "Tenant A Operator", password = "OpA#Password1", role = "TenantOperator", tenantId = "tenant-a" },
                new { username = "op-b", displayName = "Tenant B Operator", password = "OpB#Password1", role = "TenantOperator", tenantId = "tenant-b" },
            });

            int platformPort = AllocateFreeLoopbackPort();
            platformProc = await StartPlatformApiProcessAsync(
                platformApiDll,
                pgConn,
                hostProc.HttpUrl,
                runtimeApiKey,
                tokenSigningSecret,
                webhookSecret,
                seedUsersJson,
                ct,
                fixedPort: platformPort);

            using HttpClient opAClient = new() { BaseAddress = new Uri(platformProc.HttpUrl) };
            using HttpClient opBClient = new() { BaseAddress = new Uri(platformProc.HttpUrl) };
            opAClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await LoginAsync(opAClient, "op-a", "OpA#Password1", ct));
            opBClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await LoginAsync(opBClient, "op-b", "OpB#Password1", ct));

            // 1. In-process PG16 AlertRule first-write race under SHARE lock with pg_locks waiter proof
            using (SqlSugarPlatformDbContext db = new(new PlatformDatabaseOptions
            {
                Provider = PlatformDbProvider.PostgreSql,
                ConnectionString = pgConn,
            }))
            {
                SqlSugarPlatformRepository platformRepo = new(db);
                SqlSugarEcommerceResultRepository ecomRepo = new(db);
                await platformRepo.EnsureInitializedAsync(ct);

                AlertAndWebhookIngestionService ingestion = new(platformRepo, ecomRepo, new NoopRuntimeControlGateway(), webhookSecret);
                PlatformPrincipal opA = new("u-a", "op-a", PlatformRole.TenantOperator, "tenant-a", PlatformRolePermissions.GetPermissions(PlatformRole.TenantOperator));
                PlatformPrincipal opB = new("u-b", "op-b", PlatformRole.TenantOperator, "tenant-b", PlatformRolePermissions.GetPermissions(PlatformRole.TenantOperator));

                await using NpgsqlConnection lockConn = new(pgConn);
                await lockConn.OpenAsync(ct);
                await using NpgsqlTransaction lockTx = await lockConn.BeginTransactionAsync(ct);
                await new NpgsqlCommand("LOCK TABLE platform.alert_rules IN SHARE MODE;", lockConn, lockTx).ExecuteNonQueryAsync(ct);

                Task<AlertRule> taskA = Task.Run(() => ingestion.CreateAlertRuleAsync(
                    opA,
                    new CreateAlertRuleRequest("rule-pg-race-inproc", "tenant-a", "Tenant A InProc", AlertMetricKind.PriceDropPercent, 10m),
                    ct), ct);
                Task<AlertRule> taskB = Task.Run(() => ingestion.CreateAlertRuleAsync(
                    opB,
                    new CreateAlertRuleRequest("rule-pg-race-inproc", "tenant-b", "Tenant B InProc", AlertMetricKind.PriceDropPercent, 20m),
                    ct), ct);

                bool bothWaiting = await WaitForPgLockWaitersAsync(pgConn, "platform.alert_rules", "RowExclusiveLock", expectedWaiters: 2, ct);
                Assert.True(bothWaiting, "Expected both concurrent CreateAlertRuleAsync transactions waiting on RowExclusiveLock in pg_locks.");

                await lockTx.CommitAsync(ct);

                await Task.WhenAll(
                    taskA.ContinueWith(_ => { }, CancellationToken.None),
                    taskB.ContinueWith(_ => { }, CancellationToken.None));

                bool aWon = taskA.IsCompletedSuccessfully;
                bool bWon = taskB.IsCompletedSuccessfully;
                Assert.True(aWon ^ bWon, $"Expected strictly 1 winner; aWon={aWon}, bWon={bWon}");
                await Assert.ThrowsAsync<PlatformForbiddenException>(() => aWon ? taskB : taskA);

                string winnerTenant = aWon ? "tenant-a" : "tenant-b";
                decimal winnerThreshold = aWon ? 10m : 20m;

                AlertRule? persisted = await platformRepo.GetAlertRuleAsync("rule-pg-race-inproc", ct);
                Assert.NotNull(persisted);
                Assert.Equal(winnerTenant, persisted!.TenantId);
                Assert.Equal(winnerThreshold, persisted.ThresholdValue);

                IReadOnlyList<OperationAuditEntry> audits = await platformRepo.ListAuditEntriesAsync(null, 50, ct);
                OperationAuditEntry singleAudit = Assert.Single(audits, a => a.Action == "alert_rule.create" && a.ResourceId == "rule-pg-race-inproc");
                Assert.Equal(winnerTenant, singleAudit.TenantId);
            }

            // 2. Live HTTP POST /api/platform/v1/alerts/rules race under SHARE lock with pg_locks waiter proof
            {
                await using NpgsqlConnection lockConn = new(pgConn);
                await lockConn.OpenAsync(ct);
                await using NpgsqlTransaction lockTx = await lockConn.BeginTransactionAsync(ct);
                await new NpgsqlCommand("LOCK TABLE platform.alert_rules IN SHARE MODE;", lockConn, lockTx).ExecuteNonQueryAsync(ct);

                Task<HttpResponseMessage> httpA = opAClient.PostAsJsonAsync("/api/platform/v1/alerts/rules", new
                {
                    ruleId = "rule-pg-race-http",
                    tenantId = "tenant-a",
                    name = "HTTP Rule A",
                    metricKind = 2,
                    thresholdValue = 10,
                    isEnabled = true,
                }, ct);
                Task<HttpResponseMessage> httpB = opBClient.PostAsJsonAsync("/api/platform/v1/alerts/rules", new
                {
                    ruleId = "rule-pg-race-http",
                    tenantId = "tenant-b",
                    name = "HTTP Rule B",
                    metricKind = 2,
                    thresholdValue = 20,
                    isEnabled = true,
                }, ct);

                bool bothHttpWaiting = await WaitForPgLockWaitersAsync(pgConn, "platform.alert_rules", "RowExclusiveLock", expectedWaiters: 2, ct);
                Assert.True(bothHttpWaiting, "Expected both HTTP POST /alerts/rules requests waiting on RowExclusiveLock in pg_locks.");

                await lockTx.CommitAsync(ct);

                using HttpResponseMessage respA = await httpA;
                using HttpResponseMessage respB = await httpB;
                Assert.True(
                    (respA.StatusCode == HttpStatusCode.OK && respB.StatusCode == HttpStatusCode.Forbidden) ||
                    (respB.StatusCode == HttpStatusCode.OK && respA.StatusCode == HttpStatusCode.Forbidden),
                    $"Expected strictly one 200 OK and one 403 Forbidden; got A={(int)respA.StatusCode}, B={(int)respB.StatusCode}");

                string winnerTenant = respA.StatusCode == HttpStatusCode.OK ? "tenant-a" : "tenant-b";
                decimal winnerThreshold = respA.StatusCode == HttpStatusCode.OK ? 10m : 20m;

                await using NpgsqlConnection verifyPg = new(pgConn);
                await verifyPg.OpenAsync(ct);
                Assert.Equal(1L, await ExecuteScalarInt64Async(verifyPg, "SELECT COUNT(*) FROM platform.audit_logs WHERE action = 'alert_rule.create' AND resourceid = 'rule-pg-race-http';", ct));
                Assert.Equal(winnerTenant, await ExecuteScalarStringAsync(verifyPg, "SELECT tenantid FROM platform.audit_logs WHERE action = 'alert_rule.create' AND resourceid = 'rule-pg-race-http';", ct));
                Assert.Equal(winnerTenant, await ExecuteScalarStringAsync(verifyPg, "SELECT tenantid FROM platform.alert_rules WHERE ruleid = 'rule-pg-race-http';", ct));
                Assert.Equal(1L, await ExecuteScalarInt64Async(verifyPg, $"SELECT COUNT(*) FROM platform.alert_rules WHERE ruleid = 'rule-pg-race-http' AND thresholdvalue = {(int)winnerThreshold};", ct));
            }

            // 3. Live HTTP DataSource concurrent first-write race under SHARE lock
            {
                await using NpgsqlConnection lockConn = new(pgConn);
                await lockConn.OpenAsync(ct);
                await using NpgsqlTransaction lockTx = await lockConn.BeginTransactionAsync(ct);
                await new NpgsqlCommand("LOCK TABLE platform.datasources IN SHARE MODE;", lockConn, lockTx).ExecuteNonQueryAsync(ct);

                Task<HttpResponseMessage> dsA = opAClient.PostAsJsonAsync("/api/platform/v1/data-sources", new
                {
                    dataSourceId = "ds-pg-race-http",
                    tenantId = "tenant-a",
                    name = "PG Race DS A",
                    allowedDomains = new[] { "a.example.com" },
                    maxConcurrency = 2,
                    maxRequestsPerSecond = 10.0,
                    protocolAuthorizationNote = "race-a",
                    secretRef = "config:ds-pg-race",
                    signingSecret = "secret-a",
                }, ct);
                Task<HttpResponseMessage> dsB = opBClient.PostAsJsonAsync("/api/platform/v1/data-sources", new
                {
                    dataSourceId = "ds-pg-race-http",
                    tenantId = "tenant-b",
                    name = "PG Race DS B",
                    allowedDomains = new[] { "b.example.com" },
                    maxConcurrency = 4,
                    maxRequestsPerSecond = 20.0,
                    protocolAuthorizationNote = "race-b",
                    secretRef = "config:ds-pg-race",
                    signingSecret = "secret-b",
                }, ct);

                bool dsWaiters = await WaitForPgLockWaitersAsync(pgConn, "platform.datasources", "RowExclusiveLock", expectedWaiters: 1, ct);
                Assert.True(dsWaiters, "Expected DataSource reservation waiting on RowExclusiveLock in pg_locks.");

                await lockTx.CommitAsync(ct);

                using HttpResponseMessage respA = await dsA;
                using HttpResponseMessage respB = await dsB;
                Assert.True(
                    (respA.StatusCode == HttpStatusCode.OK && respB.StatusCode == HttpStatusCode.Forbidden) ||
                    (respB.StatusCode == HttpStatusCode.OK && respA.StatusCode == HttpStatusCode.Forbidden),
                    $"Expected strictly one 200 OK and one 403 Forbidden for DataSource race; got A={(int)respA.StatusCode}, B={(int)respB.StatusCode}");

                string winnerTenant = respA.StatusCode == HttpStatusCode.OK ? "tenant-a" : "tenant-b";
                await using NpgsqlConnection verifyPg = new(pgConn);
                await verifyPg.OpenAsync(ct);
                Assert.Equal(1L, await ExecuteScalarInt64Async(verifyPg, "SELECT COUNT(*) FROM platform.audit_logs WHERE action = 'datasource.upsert' AND resourceid = 'ds-pg-race-http';", ct));
                Assert.Equal(winnerTenant, await ExecuteScalarStringAsync(verifyPg, "SELECT tenantid FROM platform.datasources WHERE datasourceid = 'ds-pg-race-http';", ct));
            }

            // 4. Item E live HTTP subscription checks: untrusted destination / path spoof / explicit reserved secretRef -> 400; exact callback -> 200
            using (HttpResponseMessage badHostSub = await opAClient.PostAsJsonAsync("/api/platform/v1/subscriptions", new
            {
                subscriptionId = "sub-pg-bad-host",
                tenantId = "tenant-a",
                destination = "https://other.invalid/api/platform/v1/webhooks/maguire",
                secretRef = (string?)null,
                isActive = true,
            }, ct))
            {
                Assert.Equal(HttpStatusCode.BadRequest, badHostSub.StatusCode);
            }

            using (HttpResponseMessage badPrefixSub = await opAClient.PostAsJsonAsync("/api/platform/v1/subscriptions", new
            {
                subscriptionId = "sub-pg-bad-prefix",
                tenantId = "tenant-a",
                destination = $"{platformProc.HttpUrl.TrimEnd('/')}/evil/api/platform/v1/webhooks/maguire",
                secretRef = (string?)null,
                isActive = true,
            }, ct))
            {
                Assert.Equal(HttpStatusCode.BadRequest, badPrefixSub.StatusCode);
            }

            using (HttpResponseMessage badReservedRefSub = await opAClient.PostAsJsonAsync("/api/platform/v1/subscriptions", new
            {
                subscriptionId = "sub-pg-bad-reserved-ref",
                tenantId = "tenant-a",
                destination = "https://other.invalid/hook",
                secretRef = "platform-webhook-signing",
                isActive = true,
            }, ct))
            {
                Assert.Equal(HttpStatusCode.BadRequest, badReservedRefSub.StatusCode);
            }

            using (HttpResponseMessage okSelfSub = await opAClient.PostAsJsonAsync("/api/platform/v1/subscriptions", new
            {
                subscriptionId = "sub-pg-ok-self",
                tenantId = "tenant-a",
                destination = $"{platformProc.HttpUrl.TrimEnd('/')}/api/platform/v1/webhooks/maguire",
                secretRef = (string?)null,
                isActive = true,
            }, ct))
            {
                Assert.Equal(HttpStatusCode.OK, okSelfSub.StatusCode);
            }

            // 5. Item D live HTTP spider pre-verification & concurrent first-deploy race under SHARE lock
            using (HttpResponseMessage missingPkgResp = await opAClient.PostAsJsonAsync("/api/platform/v1/spiders", new
            {
                sourcePath = Path.Combine(tempRoot, "nonexistent.spider"),
                tenantId = "tenant-a",
                activate = true,
            }, ct))
            {
                Assert.Equal(HttpStatusCode.BadRequest, missingPkgResp.StatusCode);
            }

            {
                await using NpgsqlConnection lockConn = new(pgConn);
                await lockConn.OpenAsync(ct);
                await using NpgsqlTransaction lockTx = await lockConn.BeginTransactionAsync(ct);
                await new NpgsqlCommand("LOCK TABLE platform.spider_artifacts IN SHARE MODE;", lockConn, lockTx).ExecuteNonQueryAsync(ct);

                Task<HttpResponseMessage> depA = opAClient.PostAsJsonAsync("/api/platform/v1/spiders", new
                {
                    sourcePath = packedArchive,
                    tenantId = "tenant-a",
                    activate = true,
                }, ct);
                Task<HttpResponseMessage> depB = opBClient.PostAsJsonAsync("/api/platform/v1/spiders", new
                {
                    sourcePath = packedArchive,
                    tenantId = "tenant-b",
                    activate = true,
                }, ct);

                bool spiderWaiter = await WaitForPgLockWaitersAsync(pgConn, "platform.spider_artifacts", "RowExclusiveLock", expectedWaiters: 1, ct);
                Assert.True(spiderWaiter, "Expected spider reservation waiting on RowExclusiveLock in pg_locks.");

                await lockTx.CommitAsync(ct);

                using HttpResponseMessage respA = await depA;
                using HttpResponseMessage respB = await depB;
                Assert.True(
                    (respA.StatusCode == HttpStatusCode.Created && respB.StatusCode == HttpStatusCode.Forbidden) ||
                    (respB.StatusCode == HttpStatusCode.Created && respA.StatusCode == HttpStatusCode.Forbidden),
                    $"Expected strictly one 201 Created and one 403 Forbidden for Spider race; got A={(int)respA.StatusCode}, B={(int)respB.StatusCode}");

                string winnerTenant = respA.StatusCode == HttpStatusCode.Created ? "tenant-a" : "tenant-b";
                await using NpgsqlConnection verifyPg = new(pgConn);
                await verifyPg.OpenAsync(ct);
                Assert.Equal(1L, await ExecuteScalarInt64Async(verifyPg, "SELECT COUNT(*) FROM platform.spider_artifacts WHERE packageid = 'ecommerce.solutions';", ct));
                Assert.Equal(winnerTenant, await ExecuteScalarStringAsync(verifyPg, "SELECT tenantid FROM platform.spider_artifacts WHERE packageid = 'ecommerce.solutions';", ct));
                Assert.Equal(1L, await ExecuteScalarInt64Async(verifyPg, "SELECT COUNT(*) FROM platform.audit_logs WHERE action = 'spider.deploy';", ct));
                Assert.Equal(1L, await ExecuteScalarInt64Async(verifyPg, "SELECT COUNT(*) FROM runtime.plugin_version WHERE package_id = 'ecommerce.solutions';", ct));
            }
        }
        finally
        {
            if (platformProc is not null)
            {
                await platformProc.DisposeAsync();
            }

            if (hostProc is not null)
            {
                await hostProc.DisposeAsync();
            }

            if (Directory.Exists(tempRoot))
            {
                try
                {
                    Directory.Delete(tempRoot, recursive: true);
                }
                catch
                {
                }
            }

            await DropEphemeralPgDatabaseAsync(dbName);
        }
    }

    [Fact]
    public async Task PG16_Split_Process_Api_And_Worker_And_Host_Restart_Decrypt_Persisted_Secret()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (_, string hostDll, _, string ecommerceCsproj) = LocateHostAndEcommerceBinaries();

        string dbName = $"maguire_wp11_split_{Guid.NewGuid():N}";
        string pgConn = await CreateEphemeralPgDatabaseAsync(dbName, ct);
        string tempRoot = Path.Combine(Path.GetTempPath(), $"maguire_wp11_split_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        string packagesRoot = Path.Combine(tempRoot, "host_packages");
        string distDir = Path.Combine(tempRoot, "spider_dist");
        Directory.CreateDirectory(packagesRoot);
        Directory.CreateDirectory(distDir);

        const string ecomSigningSecret = "split-process-persisted-secret-2026";
        const string runtimeApiKey = "split-process-api-key";
        string sharedMasterKeyBase64 = Convert.ToBase64String(SHA256.HashData("split-process-master-key-seed"u8));

        await using SyntheticEcommerceStorefront storefront = await SyntheticEcommerceStorefront.StartAsync(ecomSigningSecret, ct);

        ProcessHandle? apiProc = null;
        ProcessHandle? coordProc = null;
        ProcessHandle? workerProc = null;
        ProcessHandle? restartedProc = null;

        try
        {
            string packedArchive = await PackEcommerceSpiderAsync(hostDll, ecommerceCsproj, distDir, ct);
            string apiKeysEncoded = $"{runtimeApiKey}=tenant-a:true:spiders:write,policies:write,cluster:write,runs:write";

            // 1. Start separate API, Coordinator, and Worker Host processes sharing the persistent --secret-master-key
            apiProc = await StartHostProcessAsync(
                hostDll, pgConn, packagesRoot, apiKeysEncoded, storefront.Authority, sharedMasterKeyBase64, ct,
                role: "api", workerId: "host-api-1", incarnation: 101);
            coordProc = await StartHostProcessAsync(
                hostDll, pgConn, packagesRoot, apiKeysEncoded, storefront.Authority, sharedMasterKeyBase64, ct,
                role: "coordinator", workerId: "host-coord-1", incarnation: 102);
            workerProc = await StartHostProcessAsync(
                hostDll, pgConn, packagesRoot, apiKeysEncoded, storefront.Authority, sharedMasterKeyBase64, ct,
                role: "worker", workerId: "host-worker-1", incarnation: 103);

            using HttpClient rawApiHttp = new() { BaseAddress = new Uri(apiProc.HttpUrl) };
            rawApiHttp.DefaultRequestHeaders.TryAddWithoutValidation("X-Maguire-Api-Key", runtimeApiKey);
            using RemoteMaguireClient apiClient = new(new RemoteMaguireClientOptions
            {
                BaseAddress = new Uri(apiProc.HttpUrl),
                ApiKey = runtimeApiKey,
            });

            // API process installs spider package, writes secret via PUT /v1/secrets/{secretRef}, and submits Run 1
            using HttpResponseMessage installResp = await rawApiHttp.PostAsJsonAsync("/v1/spiders", new
            {
                sourcePath = packedArchive,
                activate = true,
            }, ct);
            installResp.EnsureSuccessStatusCode();

            await apiClient.PutSecretAsync("tenant-a", "config:split-storefront", ecomSigningSecret, ct);

            using HttpResponseMessage createRun1Resp = await rawApiHttp.PostAsJsonAsync("/v1/runs", new
            {
                tenantId = "tenant-a",
                solutionId = "ecommerce",
                spiderId = "ecommerce-catalog",
                sealInput = true,
                idempotencyKey = "split-run-1",
                tasks = new[]
                {
                    new
                    {
                        kind = "Operation",
                        targetName = "sku.quote",
                        input = new { baseUri = storefront.BaseUri, sku = "SKU-01", secretRef = "config:split-storefront" },
                        businessKey = "split:SKU-01",
                        sourceId = "ecom-split",
                        authorizationScope = "tenant:tenant-a",
                    },
                },
            }, ct);
            Assert.Equal(HttpStatusCode.Created, createRun1Resp.StatusCode);
            using JsonDocument run1Doc = JsonDocument.Parse(await createRun1Resp.Content.ReadAsStringAsync(ct));
            RunId run1Id = RunId.Parse(run1Doc.RootElement.GetProperty("runId").GetString()!, CultureInfo.InvariantCulture);

            // Separate Worker process MUST decrypt the secret via SpiderContext.ResolveSecretAsync and succeed!
            RunProgressSnapshot p1 = await WaitForDirectHostRunSucceededAsync(apiClient, run1Id, TimeSpan.FromSeconds(30), ct);
            Assert.Equal(RunState.Succeeded, p1.State);
            RemoteResultsPage r1Results = await apiClient.QueryRunResultsAsync(run1Id, limit: 10, ct: ct);
            Assert.Single(r1Results.Items);
            Assert.Equal("SKU-01", r1Results.Items[0].Payload.GetProperty("sku").GetString());

            // 2. Stop all 3 processes and start a fresh Host process with the SAME --secret-master-key
            //    WITHOUT re-uploading the secret, verifying persisted ciphertext decrypts across Host restart!
            await workerProc.DisposeAsync();
            workerProc = null;
            await coordProc.DisposeAsync();
            coordProc = null;
            await apiProc.DisposeAsync();
            apiProc = null;

            restartedProc = await StartHostProcessAsync(
                hostDll, pgConn, packagesRoot, apiKeysEncoded, storefront.Authority, sharedMasterKeyBase64, ct,
                role: "all", workerId: "host-worker-1", incarnation: 201);

            using HttpClient restartedHttp = new() { BaseAddress = new Uri(restartedProc.HttpUrl) };
            restartedHttp.DefaultRequestHeaders.TryAddWithoutValidation("X-Maguire-Api-Key", runtimeApiKey);
            using RemoteMaguireClient restartedClient = new(new RemoteMaguireClientOptions
            {
                BaseAddress = new Uri(restartedProc.HttpUrl),
                ApiKey = runtimeApiKey,
            });

            using HttpResponseMessage createRun2Resp = await restartedHttp.PostAsJsonAsync("/v1/runs", new
            {
                tenantId = "tenant-a",
                solutionId = "ecommerce",
                spiderId = "ecommerce-catalog",
                sealInput = true,
                idempotencyKey = "split-run-2-post-restart",
                tasks = new[]
                {
                    new
                    {
                        kind = "Operation",
                        targetName = "sku.quote",
                        input = new { baseUri = storefront.BaseUri, sku = "SKU-02", secretRef = "config:split-storefront" },
                        businessKey = "split:SKU-02",
                        sourceId = "ecom-split",
                        authorizationScope = "tenant:tenant-a",
                    },
                },
            }, ct);
            Assert.Equal(HttpStatusCode.Created, createRun2Resp.StatusCode);
            using JsonDocument run2Doc = JsonDocument.Parse(await createRun2Resp.Content.ReadAsStringAsync(ct));
            RunId run2Id = RunId.Parse(run2Doc.RootElement.GetProperty("runId").GetString()!, CultureInfo.InvariantCulture);

            RunProgressSnapshot p2 = await WaitForDirectHostRunSucceededAsync(restartedClient, run2Id, TimeSpan.FromSeconds(30), ct);
            Assert.Equal(RunState.Succeeded, p2.State);
            RemoteResultsPage r2Results = await restartedClient.QueryRunResultsAsync(run2Id, limit: 10, ct: ct);
            Assert.Single(r2Results.Items);
            Assert.Equal("SKU-02", r2Results.Items[0].Payload.GetProperty("sku").GetString());

            // Verify vault envelope key_id and zero plaintext leakage in decoded inputBytes
            await using NpgsqlConnection pg = new(pgConn);
            await pg.OpenAsync(ct);
            Assert.Equal(1L, await ExecuteScalarInt64Async(pg, "SELECT COUNT(*) FROM runtime.tenant_secret WHERE key_id = 'configured-aes256-v1';", ct));

            string secretB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(ecomSigningSecret));
            await using NpgsqlCommand taskCmd = new("SELECT spec_json FROM runtime.task;", pg);
            await using NpgsqlDataReader reader = await taskCmd.ExecuteReaderAsync(ct);
            int taskRows = 0;
            int decodedRows = 0;
            while (await reader.ReadAsync(ct))
            {
                taskRows++;
                byte[] specBytes = (byte[])reader[0];
                Assert.False(TaskSpecContainsSecretOrForbiddenProperty(specBytes, ecomSigningSecret, secretB64, out bool decoded));
                if (decoded)
                {
                    decodedRows++;
                }
            }

            Assert.Equal(2, taskRows);
            Assert.Equal(2, decodedRows);
        }
        finally
        {
            if (restartedProc is not null)
            {
                await restartedProc.DisposeAsync();
            }

            if (workerProc is not null)
            {
                await workerProc.DisposeAsync();
            }

            if (coordProc is not null)
            {
                await coordProc.DisposeAsync();
            }

            if (apiProc is not null)
            {
                await apiProc.DisposeAsync();
            }

            if (Directory.Exists(tempRoot))
            {
                try
                {
                    Directory.Delete(tempRoot, recursive: true);
                }
                catch
                {
                }
            }

            await DropEphemeralPgDatabaseAsync(dbName);
        }
    }

    private static async Task<bool> WaitForPgLockWaitersAsync(
        string pgConn,
        string qualifiedRelation,
        string mode,
        int expectedWaiters,
        CancellationToken ct)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(10);
        await using NpgsqlConnection conn = new(pgConn);
        await conn.OpenAsync(ct);

        while (DateTimeOffset.UtcNow < deadline)
        {
            await using NpgsqlCommand cmd = new(
                "SELECT COUNT(*) FROM pg_locks WHERE relation = to_regclass(@rel) AND mode = @mode AND NOT granted;",
                conn);
            cmd.Parameters.AddWithValue("@rel", qualifiedRelation);
            cmd.Parameters.AddWithValue("@mode", mode);
            long waiters = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture);
            if (waiters >= expectedWaiters)
            {
                return true;
            }

            await Task.Delay(25, ct);
        }

        return false;
    }

    private static async Task VerifyPostgresSchemaOwnershipAsync(string pgConn, CancellationToken ct)
    {
        await using NpgsqlConnection conn = new(pgConn);
        await conn.OpenAsync(ct);

        await using NpgsqlCommand cmd = new("""
            SELECT table_schema, table_name
            FROM information_schema.tables
            WHERE table_type = 'BASE TABLE'
              AND table_schema NOT IN ('pg_catalog', 'information_schema')
            ORDER BY table_schema, table_name;
            """, conn);

        HashSet<string> publicTables = new(StringComparer.Ordinal);
        HashSet<string> platformSchemaTables = new(StringComparer.Ordinal);
        HashSet<string> ecommerceSchemaTables = new(StringComparer.Ordinal);
        HashSet<string> schemas = new(StringComparer.Ordinal);
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            string schema = reader.GetString(0);
            string table = reader.GetString(1);
            schemas.Add(schema);
            if (string.Equals(schema, "public", StringComparison.Ordinal))
            {
                publicTables.Add(table);
            }
            else if (string.Equals(schema, "platform", StringComparison.Ordinal))
            {
                platformSchemaTables.Add(table);
            }
            else if (string.Equals(schema, "ecommerce", StringComparison.Ordinal))
            {
                ecommerceSchemaTables.Add(table);
            }
        }

        Assert.DoesNotContain(publicTables, static t => t.StartsWith("platform_", StringComparison.Ordinal) || t.StartsWith("ecommerce_", StringComparison.Ordinal));

        string[] expectedPlatformTables =
        [
            "users",
            "roles",
            "datasources",
            "spider_artifacts",
            "run_registry",
            "plan_registry",
            "alert_rules",
            "alert_incidents",
            "audit_logs",
            "webhook_inbox",
        ];

        foreach (string table in expectedPlatformTables)
        {
            Assert.Contains(table, platformSchemaTables);
        }

        Assert.Contains("product_snapshot", ecommerceSchemaTables);
        Assert.Contains("price_history", ecommerceSchemaTables);

        Assert.Contains("runtime", schemas);
        Assert.Contains("frontier", schemas);
        Assert.Contains("cluster", schemas);
        Assert.Contains("assets", schemas);
        Assert.Contains("events", schemas);
    }

    private static async Task VerifyZeroPlaintextSecretInPostgresAsync(
        string pgConn,
        string secretValue,
        string run3Id,
        CancellationToken ct)
    {
        string secretBase64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(secretValue));

        await using NpgsqlConnection conn = new(pgConn);
        await conn.OpenAsync(ct);

        // 1. Encrypted vault MUST have >= 1 row and ZERO plaintext leakage
        long vaultRows = await ExecuteScalarInt64Async(conn, "SELECT COUNT(*) FROM runtime.tenant_secret;", ct);
        Assert.True(vaultRows >= 1, $"Expected >= 1 encrypted row in runtime.tenant_secret, found {vaultRows}");

        await using (NpgsqlCommand vaultCmd = new("SELECT ciphertext FROM runtime.tenant_secret;", conn))
        await using (NpgsqlDataReader reader = await vaultCmd.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                byte[] cipher = (byte[])reader[0];
                string rawEscaped = Encoding.UTF8.GetString(cipher);
                Assert.DoesNotContain(secretValue, rawEscaped, StringComparison.Ordinal);
            }
        }

        // 2. Positive self-check: prove the scanner actually decodes TaskSpecJsonCodec 'inputBytes'
        //    (shifted Base64 alignment so raw outer JSON never contains secretValue or secretBase64)
        byte[] syntheticInputUtf8 = Encoding.UTF8.GetBytes($"{{\"baseUri\":\"https://example.invalid\",\"secretRef\":\"config:ecom-storefront\",\"marker\":\"{secretValue}\"}}");
        byte[] syntheticSpecJson = JsonSerializer.SerializeToUtf8Bytes(new
        {
            kind = 1,
            spiderId = "ecommerce-catalog",
            inputBytes = Convert.ToBase64String(syntheticInputUtf8),
        });
        Assert.DoesNotContain(secretValue, Encoding.UTF8.GetString(syntheticSpecJson), StringComparison.Ordinal);
        Assert.DoesNotContain(secretBase64, Encoding.UTF8.GetString(syntheticSpecJson), StringComparison.Ordinal);
        bool positiveHit = TaskSpecContainsSecretOrForbiddenProperty(
            syntheticSpecJson,
            secretValue,
            secretBase64,
            out bool positiveDecoded);
        Assert.True(positiveDecoded, "Positive self-check must decode TaskSpecJsonCodec 'inputBytes'.");
        Assert.True(positiveHit, "Positive self-check must detect secret marker inside decoded 'inputBytes'.");

        // 3. runtime.task MUST have >= 40 tasks, ALL of which decode 'inputBytes' with ZERO plaintext or signingSecret leakage
        long taskCount = 0;
        long decodedTaskInputsCount = 0;
        await using (NpgsqlCommand taskCmd = new("SELECT task_id, spec_json FROM runtime.task;", conn))
        await using (NpgsqlDataReader reader = await taskCmd.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                taskCount++;
                byte[] specBytes = (byte[])reader[1];
                bool leaked = TaskSpecContainsSecretOrForbiddenProperty(
                    specBytes,
                    secretValue,
                    secretBase64,
                    out bool decodedInputBytes);
                Assert.False(leaked, $"Task {reader[0]} spec_json leaked plaintext secret or forbidden 'signingSecret'.");
                if (decodedInputBytes)
                {
                    decodedTaskInputsCount++;
                }
            }
        }

        Assert.True(taskCount >= 40, $"Expected >= 40 tasks across Run 1 + Run 2 + Plan + Run 3, found {taskCount}");
        Assert.Equal(taskCount, decodedTaskInputsCount);

        // 4. runtime.plan MUST have >= 1 plan and ZERO plaintext matches
        long planCount = 0;
        await using (NpgsqlCommand planCmd = new("SELECT plan_id, input_json FROM runtime.plan;", conn))
        await using (NpgsqlDataReader reader = await planCmd.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                planCount++;
                if (reader[1] is byte[] planInputBytes)
                {
                    string planInputText = Encoding.UTF8.GetString(planInputBytes);
                    Assert.DoesNotContain(secretValue, planInputText, StringComparison.Ordinal);
                    Assert.DoesNotContain(secretBase64, planInputText, StringComparison.Ordinal);
                    Assert.DoesNotContain("signingSecret", planInputText, StringComparison.OrdinalIgnoreCase);
                }
            }
        }

        Assert.True(planCount >= 1, $"Expected >= 1 plan in runtime.plan, found {planCount}");

        // 5. runtime.result and events.outbox MUST have ZERO plaintext matches
        long resultMatches = await ExecuteScalarInt64Async(
            conn,
            "SELECT COUNT(*) FROM runtime.result WHERE encode(payload_json, 'escape') LIKE '%' || @s || '%' OR convert_from(payload_json, 'UTF8') LIKE '%' || @s || '%';",
            ct,
            ("s", secretValue));
        Assert.Equal(0L, resultMatches);

        long outboxMatches = await ExecuteScalarInt64Async(
            conn,
            "SELECT COUNT(*) FROM events.outbox WHERE encode(payload_json, 'escape') LIKE '%' || @s || '%' OR convert_from(payload_json, 'UTF8') LIKE '%' || @s || '%';",
            ct,
            ("s", secretValue));
        Assert.Equal(0L, outboxMatches);

        // 6. Run-3 assets.reference MUST have 7 non-empty linked asset objects
        long run3Assets = await ExecuteScalarInt64Async(
            conn,
            """
            SELECT COUNT(*)
            FROM assets.reference r
            JOIN assets.object o ON r.tenant_id = o.tenant_id AND r.sha256_digest = o.sha256_digest
            WHERE r.run_id = @rid
              AND COALESCE(o.object_key, '') <> ''
              AND o.length_bytes > 0;
            """,
            ct,
            ("rid", long.Parse(run3Id, CultureInfo.InvariantCulture)));
        Assert.Equal(7L, run3Assets);

        // 7. Full scan of all text/varchar/bytea columns in platform.* and ecommerce.* for ZERO plaintext secret leakage
        List<(string Schema, string Table, string Column, string DataType)> columns = [];
        await using (NpgsqlCommand colCmd = new("""
            SELECT table_schema, table_name, column_name, data_type
            FROM information_schema.columns
            WHERE table_schema IN ('platform', 'ecommerce')
              AND data_type IN ('text', 'character varying', 'bytea');
            """, conn))
        await using (NpgsqlDataReader reader = await colCmd.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                columns.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3)));
            }
        }

        foreach ((string Schema, string Table, string Column, string DataType) col in columns)
        {
            string expr = string.Equals(col.DataType, "bytea", StringComparison.OrdinalIgnoreCase)
                ? $"encode(\"{col.Column}\", 'escape')"
                : $"\"{col.Column}\"";
            long hits = await ExecuteScalarInt64Async(
                conn,
                $"SELECT COUNT(*) FROM \"{col.Schema}\".\"{col.Table}\" WHERE {expr} LIKE '%' || @s || '%';",
                ct,
                ("s", secretValue));
            Assert.Equal(0L, hits);
        }
    }

    private static bool TaskSpecContainsSecretOrForbiddenProperty(
        ReadOnlySpan<byte> specUtf8Json,
        string secretValue,
        string secretBase64,
        out bool decodedInputBytes)
    {
        decodedInputBytes = false;
        string specText = Encoding.UTF8.GetString(specUtf8Json);
        if (specText.Contains(secretValue, StringComparison.Ordinal) ||
            specText.Contains(secretBase64, StringComparison.Ordinal) ||
            specText.Contains("signingSecret", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        using JsonDocument specDoc = JsonDocument.Parse(specUtf8Json.ToArray());
        if (specDoc.RootElement.TryGetProperty("inputBytes", out JsonElement inputEl) &&
            inputEl.ValueKind == JsonValueKind.String)
        {
            string? b64 = inputEl.GetString();
            if (!string.IsNullOrEmpty(b64))
            {
                decodedInputBytes = true;
                string decodedInput = Encoding.UTF8.GetString(Convert.FromBase64String(b64));
                if (decodedInput.Contains(secretValue, StringComparison.Ordinal) ||
                    decodedInput.Contains("signingSecret", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static void VerifyPlatformSourceDoesNotReferenceInternalFrameworkSchemas(string platformRoot)
    {
        string platformSrc = Path.Combine(platformRoot, "src");
        string[] forbiddenSqlRefs =
        [
            "runtime.run",
            "runtime.task",
            "runtime.attempt",
            "runtime.plan",
            "runtime.checkpoint",
            "runtime.result",
            "runtime.invocation",
            "runtime.plugin_version",
            "frontier.",
            "cluster.",
            "assets.",
            "events.",
        ];

        foreach (string csFile in Directory.EnumerateFiles(platformSrc, "*.cs", SearchOption.AllDirectories))
        {
            string content = File.ReadAllText(csFile);
            foreach (string forbidden in forbiddenSqlRefs)
            {
                Assert.DoesNotContain(forbidden, content, StringComparison.Ordinal);
            }
        }
    }

    private sealed class SyntheticEcommerceStorefront : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly ConcurrentDictionary<string, decimal> _prices = new(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, int> _flakyRemaining = new(StringComparer.Ordinal);

        private SyntheticEcommerceStorefront(WebApplication app, string baseUri, string authority)
        {
            _app = app;
            BaseUri = baseUri;
            Authority = authority;

            for (int i = 1; i <= 7; i++)
            {
                _prices[$"SKU-0{i}"] = 100.00m + (i * 25.00m);
            }

            // Make SKU-01 start at 150.00 for clean price drop assertion (150 -> 100 = -33.3%)
            _prices["SKU-01"] = 150.00m;
        }

        public string BaseUri { get; }
        public string Authority { get; }
        public int ItemDelayMs { get; set; }

        public void ConfigureFlakySku(string sku, int failuresBeforeSuccess) =>
            _flakyRemaining[sku] = failuresBeforeSuccess;

        public void UpdateSkuPrice(string sku, decimal newPrice) =>
            _prices[sku] = newPrice;

        public static async Task<SyntheticEcommerceStorefront> StartAsync(string signingSecret, CancellationToken ct)
        {
            WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            WebApplication app = builder.Build();

            SyntheticEcommerceStorefront? holder = null;

            app.MapPost("/api/ecom/session", (HttpContext ctx) =>
            {
                if (!VerifySignature(ctx, signingSecret, "/api/ecom/session"))
                {
                    return Results.StatusCode(StatusCodes.Status403Forbidden);
                }

                ctx.Response.Headers.Append("Set-Cookie", "ecom_sid=wp11-ecom-session-token; Path=/");
                return Results.Ok(new { authenticated = true });
            });

            app.MapGet("/api/ecom/catalog", (HttpContext ctx, string category, string? cursor, int? pageSize) =>
            {
                if (!ctx.Request.Headers.Cookie.ToString().Contains("ecom_sid=wp11-ecom-session-token", StringComparison.Ordinal))
                {
                    return Results.Unauthorized();
                }

                (object[] items, string? nextCursor) = cursor switch
                {
                    null or "" => (
                        [
                            new { sku = "SKU-01", title = "Alpine Tent", category },
                            new { sku = "SKU-02", title = "Summit Pack", category },
                            new { sku = "SKU-03", title = "Titanium Stove", category },
                        ],
                        "page-2"
                    ),
                    "page-2" => (
                        [
                            new { sku = "SKU-04", title = "Carbon Poles", category },
                            new { sku = "SKU-05", title = "Down Quilt", category },
                            new { sku = "SKU-06", title = "Storm Jacket", category },
                        ],
                        "page-3"
                    ),
                    "page-3" => (
                        [
                            new { sku = "SKU-07", title = "Glacier Crampons", category },
                        ],
                        (string?)null
                    ),
                    _ => (Array.Empty<object>(), (string?)null),
                };

                return Results.Ok(new { category, items, nextCursor });
            });

            app.MapGet("/api/ecom/item/{sku}", async (HttpContext ctx, string sku) =>
            {
                if (!ctx.Request.Headers.Cookie.ToString().Contains("ecom_sid=wp11-ecom-session-token", StringComparison.Ordinal))
                {
                    return Results.Unauthorized();
                }

                if (!VerifySignature(ctx, signingSecret, $"/api/ecom/item/{sku}"))
                {
                    return Results.StatusCode(StatusCodes.Status403Forbidden);
                }

                if (holder is { ItemDelayMs: > 0 } hDelay)
                {
                    await Task.Delay(hDelay.ItemDelayMs, ctx.RequestAborted).ConfigureAwait(false);
                }

                if (holder is not null &&
                    holder._flakyRemaining.TryGetValue(sku, out int rem) &&
                    rem > 0)
                {
                    holder._flakyRemaining.AddOrUpdate(sku, 0, static (_, current) => Math.Max(0, current - 1));
                    return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
                }

                decimal price = holder?._prices.GetValueOrDefault(sku, 99.00m) ?? 99.00m;
                return Results.Ok(new
                {
                    sku,
                    title = $"Outdoor Gear {sku}",
                    category = "outdoor",
                    price,
                    currency = "USD",
                    inStock = true,
                });
            });

            app.MapGet("/api/ecom/spec/{sku}.txt", (string sku) =>
                Results.Text($"Product Specification Sheet\nSKU: {sku}\nCompliance: Verified\n", "text/plain"));

            await app.StartAsync(ct).ConfigureAwait(false);
            string baseUri = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First().TrimEnd('/');
            Uri parsed = new(baseUri);
            holder = new SyntheticEcommerceStorefront(app, baseUri, $"{parsed.Host}:{parsed.Port}");
            return holder;
        }

        private static bool VerifySignature(HttpContext ctx, string secret, string path)
        {
            string ts = ctx.Request.Headers["X-Ecom-Timestamp"].FirstOrDefault() ?? string.Empty;
            string sig = ctx.Request.Headers["X-Ecom-Signature"].FirstOrDefault() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(ts) || string.IsNullOrWhiteSpace(sig))
            {
                return false;
            }

            byte[] key = Encoding.UTF8.GetBytes(secret);
            byte[] msg = Encoding.UTF8.GetBytes($"{ts}:{path}");
            using IncrementalHash hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, key);
            hmac.AppendData(msg);
            Span<byte> mac = stackalloc byte[32];
            hmac.GetHashAndReset(mac);
            string expected = Convert.ToHexStringLower(mac);
            return string.Equals(sig, expected, StringComparison.Ordinal);
        }

        public async ValueTask DisposeAsync()
        {
            await _app.StopAsync(CancellationToken.None).ConfigureAwait(false);
            await _app.DisposeAsync().ConfigureAwait(false);
        }
    }
}
