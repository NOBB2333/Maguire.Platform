using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Maguire.Platform.Application.Contracts;
using Maguire.Platform.Application.Services;
using Maguire.Platform.Domain.Entities;
using Maguire.Platform.Infrastructure.Persistence;
using Npgsql;
using Xunit;
using static Maguire.Platform.Tests.PlatformTestHarness;

namespace Maguire.Platform.Tests;

public sealed class PlatformPostgresIntegrationTests
{
    [Fact]
    public async Task PG16_Webhook_Atomic_Inbox_Fault_Injection_And_Monotonic_OutOfOrder_Handling()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (_, string platformApiDll) = LocatePlatformApiBinary();

        string dbName = $"maguire_wp11_pgfault_{Guid.NewGuid():N}";
        string pgConn = await CreateEphemeralPgDatabaseAsync(dbName, ct);
        const string webhookSecret = "pg16-fault-webhook-secret";
        const string tokenSigningSecret = "pg16-fault-jwt-signing-secret-32chars";

        ProcessHandle? platformProc = null;
        try
        {
            string seedUsersJson = JsonSerializer.Serialize(new[]
            {
                new { username = "op-a", displayName = "Tenant A Operator", password = "OpA#Password1", role = "TenantOperator", tenantId = "tenant-a" },
            });

            platformProc = await StartPlatformApiProcessAsync(
                platformApiDll,
                pgConn,
                "http://127.0.0.1:19999",
                "unused-runtime-key",
                tokenSigningSecret,
                webhookSecret,
                seedUsersJson,
                ct,
                ecommerceEnabled: true);

            using HttpClient client = new() { BaseAddress = new Uri(platformProc.HttpUrl) };
            string token = await LoginAsync(client, "op-a", "OpA#Password1", ct);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

            // Create PriceDropPercent >= 10% alert rule
            HttpResponseMessage ruleResp = await client.PostAsJsonAsync("/api/platform/v1/alerts/rules", new
            {
                ruleId = "pg-rule-drop-10",
                tenantId = "tenant-a",
                name = "PG Drop >= 10%",
                metricKind = 2,
                thresholdValue = 10,
                isEnabled = true,
            }, ct);
            ruleResp.EnsureSuccessStatusCode();

            // 1. Inject temporary CHECK constraint failure on ecommerce.product_snapshot
            await using (NpgsqlConnection pg = new(pgConn))
            {
                await pg.OpenAsync(ct);
                await using NpgsqlCommand addChk = new(
                    "ALTER TABLE ecommerce.product_snapshot ADD CONSTRAINT chk_wp11_inject_fail CHECK (price < 0);",
                    pg);
                await addChk.ExecuteNonQueryAsync(ct);
            }

            DateTimeOffset t2 = new(2026, 12, 18, 10, 0, 0, TimeSpan.Zero);
            byte[] payload1 = JsonSerializer.SerializeToUtf8Bytes(new
            {
                tenantId = "tenant-a",
                runId = "9001",
                sku = "SKU-PG-1",
                title = "PG Atomic Item",
                category = "gear",
                price = 200.00m,
                currency = "USD",
                inStock = true,
                specSha256 = "pg-sha-1",
                collectedAtUtc = t2,
            });
            long pgBaseTsMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            string ts1 = (pgBaseTsMs + 1000).ToString(CultureInfo.InvariantCulture);
            string sig1 = $"sha256={ComputeHmacHex(webhookSecret, ts1, "pg-evt-1", payload1)}";

            using HttpResponseMessage failResp = await SendSignedWebhookAsync(client, "pg-evt-1", "ecommerce.product.collected", ts1, sig1, payload1, ct);
            Assert.Equal(HttpStatusCode.InternalServerError, failResp.StatusCode);

            // Both platform.webhook_inbox AND ecommerce.product_snapshot MUST remain 0!
            await using (NpgsqlConnection pg = new(pgConn))
            {
                await pg.OpenAsync(ct);
                Assert.Equal(0L, await ExecuteScalarInt64Async(pg, "SELECT COUNT(*) FROM platform.webhook_inbox;", ct));
                Assert.Equal(0L, await ExecuteScalarInt64Async(pg, "SELECT COUNT(*) FROM ecommerce.product_snapshot;", ct));

                await using NpgsqlCommand dropChk = new(
                    "ALTER TABLE ecommerce.product_snapshot DROP CONSTRAINT chk_wp11_inject_fail;",
                    pg);
                await dropChk.ExecuteNonQueryAsync(ct);
            }

            // 2. Redeliver exact same EventId + HMAC signature -> succeeds and is NOT deduplicated
            using HttpResponseMessage retryResp = await SendSignedWebhookAsync(client, "pg-evt-1", "ecommerce.product.collected", ts1, sig1, payload1, ct);
            retryResp.EnsureSuccessStatusCode();
            using (JsonDocument retryDoc = JsonDocument.Parse(await retryResp.Content.ReadAsStringAsync(ct)))
            {
                Assert.True(retryDoc.RootElement.GetProperty("accepted").GetBoolean());
                Assert.False(retryDoc.RootElement.GetProperty("deduplicated").GetBoolean());
            }

            await using (NpgsqlConnection pg = new(pgConn))
            {
                await pg.OpenAsync(ct);
                Assert.Equal(1L, await ExecuteScalarInt64Async(pg, "SELECT COUNT(*) FROM platform.webhook_inbox;", ct));
                Assert.Equal(1L, await ExecuteScalarInt64Async(pg, "SELECT COUNT(*) FROM ecommerce.product_snapshot;", ct));
            }

            // 3. 3rd delivery of same EventId -> Deduplicated = true
            using HttpResponseMessage thirdResp = await SendSignedWebhookAsync(client, "pg-evt-1", "ecommerce.product.collected", ts1, sig1, payload1, ct);
            thirdResp.EnsureSuccessStatusCode();
            using (JsonDocument thirdDoc = JsonDocument.Parse(await thirdResp.Content.ReadAsStringAsync(ct)))
            {
                Assert.True(thirdDoc.RootElement.GetProperty("accepted").GetBoolean());
                Assert.True(thirdDoc.RootElement.GetProperty("deduplicated").GetBoolean());
            }

            // 4. Late failure rollback on platform.alert_incidents, then redelivery + out-of-order observations:
            //    200@10:00 -> failed 150@10:05 (incident rejected -> full rollback) -> retry same EventId 150@10:05 -> late 200@09:55
            DateTimeOffset t3 = new(2026, 12, 18, 10, 5, 0, TimeSpan.Zero);
            byte[] payloadNewer = JsonSerializer.SerializeToUtf8Bytes(new
            {
                tenantId = "tenant-a",
                runId = "9002",
                sku = "SKU-PG-1",
                title = "PG Atomic Item",
                category = "gear",
                price = 150.00m,
                currency = "USD",
                inStock = true,
                specSha256 = "pg-sha-2",
                collectedAtUtc = t3,
            });
            string ts2 = (pgBaseTsMs + 2000).ToString(CultureInfo.InvariantCulture);
            string sig2 = $"sha256={ComputeHmacHex(webhookSecret, ts2, "pg-evt-newer", payloadNewer)}";

            await using (NpgsqlConnection pg = new(pgConn))
            {
                await pg.OpenAsync(ct);
                await using NpgsqlCommand addIncidentChk = new(
                    "ALTER TABLE platform.alert_incidents ADD CONSTRAINT chk_reject_incident CHECK (severity = '__impossible__');",
                    pg);
                await addIncidentChk.ExecuteNonQueryAsync(ct);
            }

            using HttpResponseMessage incidentFailResp = await SendSignedWebhookAsync(client, "pg-evt-newer", "ecommerce.product.collected", ts2, sig2, payloadNewer, ct);
            Assert.Equal(HttpStatusCode.InternalServerError, incidentFailResp.StatusCode);

            await using (NpgsqlConnection pg = new(pgConn))
            {
                await pg.OpenAsync(ct);
                Assert.Equal(1L, await ExecuteScalarInt64Async(pg, "SELECT COUNT(*) FROM platform.webhook_inbox;", ct));
                Assert.Equal(1L, await ExecuteScalarInt64Async(pg, "SELECT COUNT(*) FROM ecommerce.price_history;", ct));
                Assert.Equal(1L, await ExecuteScalarInt64Async(pg, "SELECT COUNT(*) FROM ecommerce.product_snapshot WHERE sku = 'SKU-PG-1' AND price = 200.00;", ct));
                Assert.Equal(0L, await ExecuteScalarInt64Async(pg, "SELECT COUNT(*) FROM platform.alert_incidents;", ct));

                await using NpgsqlCommand dropIncidentChk = new(
                    "ALTER TABLE platform.alert_incidents DROP CONSTRAINT chk_reject_incident;",
                    pg);
                await dropIncidentChk.ExecuteNonQueryAsync(ct);
            }

            using HttpResponseMessage newerResp = await SendSignedWebhookAsync(client, "pg-evt-newer", "ecommerce.product.collected", ts2, sig2, payloadNewer, ct);
            newerResp.EnsureSuccessStatusCode();
            using (JsonDocument newerDoc = JsonDocument.Parse(await newerResp.Content.ReadAsStringAsync(ct)))
            {
                Assert.True(newerDoc.RootElement.GetProperty("accepted").GetBoolean());
                Assert.False(newerDoc.RootElement.GetProperty("deduplicated").GetBoolean());
                Assert.Equal(1, newerDoc.RootElement.GetProperty("incidentsCreated").GetInt32());
            }

            await using (NpgsqlConnection pg = new(pgConn))
            {
                await pg.OpenAsync(ct);
                Assert.Equal(2L, await ExecuteScalarInt64Async(pg, "SELECT COUNT(*) FROM platform.webhook_inbox;", ct));
                Assert.Equal(2L, await ExecuteScalarInt64Async(pg, "SELECT COUNT(*) FROM ecommerce.price_history;", ct));
                Assert.Equal(1L, await ExecuteScalarInt64Async(pg, "SELECT COUNT(*) FROM ecommerce.product_snapshot WHERE sku = 'SKU-PG-1' AND price = 150.00;", ct));
                Assert.Equal(1L, await ExecuteScalarInt64Async(pg, "SELECT COUNT(*) FROM platform.alert_incidents;", ct));
            }

            DateTimeOffset t1 = new(2026, 12, 18, 9, 55, 0, TimeSpan.Zero);
            byte[] payloadOlder = JsonSerializer.SerializeToUtf8Bytes(new
            {
                tenantId = "tenant-a",
                runId = "9000",
                sku = "SKU-PG-1",
                title = "PG Atomic Item (Late Old)",
                category = "gear",
                price = 200.00m,
                currency = "USD",
                inStock = true,
                specSha256 = "pg-sha-0",
                collectedAtUtc = t1,
            });
            string ts3 = (pgBaseTsMs + 3000).ToString(CultureInfo.InvariantCulture);
            string sig3 = $"sha256={ComputeHmacHex(webhookSecret, ts3, "pg-evt-late-older", payloadOlder)}";
            using HttpResponseMessage olderResp = await SendSignedWebhookAsync(client, "pg-evt-late-older", "ecommerce.product.collected", ts3, sig3, payloadOlder, ct);
            olderResp.EnsureSuccessStatusCode();
            using (JsonDocument olderDoc = JsonDocument.Parse(await olderResp.Content.ReadAsStringAsync(ct)))
            {
                Assert.True(olderDoc.RootElement.GetProperty("accepted").GetBoolean());
                Assert.False(olderDoc.RootElement.GetProperty("deduplicated").GetBoolean());
                Assert.Equal(0, olderDoc.RootElement.GetProperty("incidentsCreated").GetInt32());
            }

            // Snapshot & CSV/NDJSON exports MUST remain 150.00; price history has all 3 records; only 1 alert incident
            JsonElement productsDoc = await GetJsonAsync(client, "/api/platform/v1/ecommerce/products?pageSize=20", ct);
            Assert.Equal(1, productsDoc.GetProperty("items").GetArrayLength());
            Assert.Equal(150.00m, productsDoc.GetProperty("items")[0].GetProperty("price").GetDecimal());

            string csvText = await (await client.GetAsync("/api/platform/v1/ecommerce/products/export?format=csv", ct)).Content.ReadAsStringAsync(ct);
            Assert.Contains("150.00", csvText, StringComparison.Ordinal);
            Assert.DoesNotContain("200.00", csvText, StringComparison.Ordinal);

            JsonElement historyDoc = await GetJsonAsync(client, "/api/platform/v1/ecommerce/products/SKU-PG-1/history", ct);
            Assert.Equal(3, historyDoc.GetProperty("items").GetArrayLength());

            JsonElement incidentsDoc = await GetJsonAsync(client, "/api/platform/v1/alerts/incidents", ct);
            Assert.Equal(1, incidentsDoc.GetProperty("items").GetArrayLength());

            // 5. P0-4 regression on PG16: validly HMAC-signed event with NEWER collectedAtUtc and MISSING 'price'
            //    (plus negative price) MUST return HTTP 400 and leave inbox, snapshot (150.00), and alert_incidents untouched!
            DateTimeOffset t4 = new(2026, 12, 18, 10, 10, 0, TimeSpan.Zero);
            byte[] missingPricePayload = JsonSerializer.SerializeToUtf8Bytes(new
            {
                tenantId = "tenant-a",
                runId = "9003",
                sku = "SKU-PG-1",
                title = "PG Atomic Item (Missing Price)",
                category = "gear",
                currency = "USD",
                inStock = true,
                specSha256 = "pg-sha-missing-price",
                collectedAtUtc = t4,
            });
            string ts4 = (pgBaseTsMs + 4000).ToString(CultureInfo.InvariantCulture);
            string sig4 = $"sha256={ComputeHmacHex(webhookSecret, ts4, "pg-evt-missing-price", missingPricePayload)}";
            using HttpResponseMessage missingPriceResp = await SendSignedWebhookAsync(client, "pg-evt-missing-price", "ecommerce.product.collected", ts4, sig4, missingPricePayload, ct);
            Assert.Equal(HttpStatusCode.BadRequest, missingPriceResp.StatusCode);

            // Stale 10-minute-old valid HMAC timestamp MUST be rejected with 401 Unauthorized
            string staleTs = DateTimeOffset.UtcNow.AddMinutes(-10).ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
            string staleSig = $"sha256={ComputeHmacHex(webhookSecret, staleTs, "pg-evt-stale-replay", payload1)}";
            using HttpResponseMessage staleResp = await SendSignedWebhookAsync(client, "pg-evt-stale-replay", "ecommerce.product.collected", staleTs, staleSig, payload1, ct);
            Assert.Equal(HttpStatusCode.Unauthorized, staleResp.StatusCode);

            byte[] negativePricePayload = JsonSerializer.SerializeToUtf8Bytes(new
            {
                tenantId = "tenant-a",
                runId = "9004",
                sku = "SKU-PG-1",
                title = "PG Atomic Item (Negative Price)",
                category = "gear",
                price = -5.00m,
                currency = "USD",
                inStock = true,
                specSha256 = "pg-sha-neg-price",
                collectedAtUtc = t4,
            });
            string sig5 = $"sha256={ComputeHmacHex(webhookSecret, ts4, "pg-evt-neg-price", negativePricePayload)}";
            using HttpResponseMessage negPriceResp = await SendSignedWebhookAsync(client, "pg-evt-neg-price", "ecommerce.product.collected", ts4, sig5, negativePricePayload, ct);
            Assert.Equal(HttpStatusCode.BadRequest, negPriceResp.StatusCode);

            // P1 strict RFC 3339 / ISO-8601 timestamp regression on PG16:
            // locale-style and timezone-less timestamps with lower price (50.00 < 150.00) MUST return HTTP 400
            // and produce ZERO delta across all 4 tables (webhook_inbox, product_snapshot, price_history, alert_incidents).
            string[] badTimestamps =
            [
                "12/18/2026 10:05:00",
                "2026-12-18T10:05:00",
                "2026-12-18 10:05:00",
                "2026/12/18 10:05:00",
            ];
            for (int i = 0; i < badTimestamps.Length; i++)
            {
                byte[] badTsPayload = JsonSerializer.SerializeToUtf8Bytes(new
                {
                    tenantId = "tenant-a",
                    runId = $"9005-{i}",
                    sku = "SKU-PG-1",
                    title = "PG Atomic Item (Bad Timestamp)",
                    category = "gear",
                    price = 50.00m,
                    currency = "USD",
                    inStock = true,
                    specSha256 = "pg-sha-bad-ts",
                    collectedAtUtc = badTimestamps[i],
                });
                string badSig = $"sha256={ComputeHmacHex(webhookSecret, ts4, $"pg-evt-bad-ts-{i}", badTsPayload)}";
                using HttpResponseMessage badTsResp = await SendSignedWebhookAsync(client, $"pg-evt-bad-ts-{i}", "ecommerce.product.collected", ts4, badSig, badTsPayload, ct);
                Assert.Equal(HttpStatusCode.BadRequest, badTsResp.StatusCode);
            }

            byte[] dupWebhookPayload = """
                {
                  "tenantId": "tenant-a",
                  "runId": "9006",
                  "sku": "SKU-PG-1",
                  "Sku": "SKU-PG-2",
                  "title": "PG Atomic Item (Dup Key)",
                  "category": "gear",
                  "price": 50.00,
                  "currency": "USD",
                  "inStock": true,
                  "specSha256": "pg-sha-dup-key",
                  "collectedAtUtc": "2026-12-18T10:10:00Z"
                }
                """u8.ToArray();
            string dupWebhookSig = $"sha256={ComputeHmacHex(webhookSecret, ts4, "pg-evt-dup-key", dupWebhookPayload)}";
            using HttpResponseMessage dupWebhookResp = await SendSignedWebhookAsync(
                client,
                "pg-evt-dup-key",
                "ecommerce.product.collected",
                ts4,
                dupWebhookSig,
                dupWebhookPayload,
                ct);
            Assert.Equal(HttpStatusCode.BadRequest, dupWebhookResp.StatusCode);

            await using (NpgsqlConnection pg = new(pgConn))
            {
                await pg.OpenAsync(ct);
                Assert.Equal(3L, await ExecuteScalarInt64Async(pg, "SELECT COUNT(*) FROM platform.webhook_inbox;", ct));
                Assert.Equal(3L, await ExecuteScalarInt64Async(pg, "SELECT COUNT(*) FROM ecommerce.price_history WHERE sku = 'SKU-PG-1';", ct));
                Assert.Equal(1L, await ExecuteScalarInt64Async(pg, "SELECT COUNT(*) FROM platform.alert_incidents;", ct));
                Assert.Equal(0L, await ExecuteScalarInt64Async(pg, "SELECT COUNT(*) FROM ecommerce.product_snapshot WHERE price = 0 OR price = 50;", ct));
            }

            JsonElement productsAfterInvalid = await GetJsonAsync(client, "/api/platform/v1/ecommerce/products?pageSize=20", ct);
            Assert.Equal(150.00m, productsAfterInvalid.GetProperty("items")[0].GetProperty("price").GetDecimal());
        }
        finally
        {
            if (platformProc is not null)
            {
                await platformProc.DisposeAsync();
            }

            await DropEphemeralPgDatabaseAsync(dbName);
        }
    }

    [Fact]
    public async Task PG16_Concurrent_New_Sku_Webhooks_Serialize_Without_Unique_Violation()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (_, string platformApiDll) = LocatePlatformApiBinary();

        string dbName = $"maguire_wp11_conc_{Guid.NewGuid():N}";
        string pgConn = await CreateEphemeralPgDatabaseAsync(dbName, ct);
        const string webhookSecret = "pg16-conc-webhook-secret";
        const string tokenSigningSecret = "pg16-conc-jwt-signing-secret-32chars";

        ProcessHandle? platformProc = null;
        try
        {
            string seedUsersJson = JsonSerializer.Serialize(new[]
            {
                new { username = "op-a", displayName = "Tenant A Operator", password = "OpA#Password1", role = "TenantOperator", tenantId = "tenant-a" },
            });

            platformProc = await StartPlatformApiProcessAsync(
                platformApiDll,
                pgConn,
                "http://127.0.0.1:19999",
                "unused-runtime-key",
                tokenSigningSecret,
                webhookSecret,
                seedUsersJson,
                ct,
                ecommerceEnabled: true);

            using HttpClient client = new() { BaseAddress = new Uri(platformProc.HttpUrl) };
            string token = await LoginAsync(client, "op-a", "OpA#Password1", ct);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

            // Part A: 2 concurrent first-time requests for SKU-CONC-1 (220@10:00 and 180@10:05) behind a barrier
            TaskCompletionSource barrier2 = new(TaskCreationOptions.RunContinuationsAsynchronously);
            byte[] p1 = JsonSerializer.SerializeToUtf8Bytes(new
            {
                tenantId = "tenant-a",
                runId = "9101",
                sku = "SKU-CONC-1",
                title = "Concurrent Item",
                category = "gear",
                price = 220.00m,
                currency = "USD",
                inStock = true,
                specSha256 = "conc-sha-1",
                collectedAtUtc = new DateTimeOffset(2026, 12, 18, 10, 0, 0, TimeSpan.Zero),
            });
            byte[] p2 = JsonSerializer.SerializeToUtf8Bytes(new
            {
                tenantId = "tenant-a",
                runId = "9102",
                sku = "SKU-CONC-1",
                title = "Concurrent Item",
                category = "gear",
                price = 180.00m,
                currency = "USD",
                inStock = true,
                specSha256 = "conc-sha-2",
                collectedAtUtc = new DateTimeOffset(2026, 12, 18, 10, 5, 0, TimeSpan.Zero),
            });

            async Task<HttpResponseMessage> SendAtBarrierAsync(TaskCompletionSource gate, string evtId, byte[] body)
            {
                await gate.Task.ConfigureAwait(false);
                string ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
                string sig = $"sha256={ComputeHmacHex(webhookSecret, ts, evtId, body)}";
                return await SendSignedWebhookAsync(client, evtId, "ecommerce.product.collected", ts, sig, body, ct).ConfigureAwait(false);
            }

            Task<HttpResponseMessage> tA = SendAtBarrierAsync(barrier2, "conc-evt-1", p1);
            Task<HttpResponseMessage> tB = SendAtBarrierAsync(barrier2, "conc-evt-2", p2);
            barrier2.SetResult();

            HttpResponseMessage[] twoResponses = await Task.WhenAll(tA, tB);
            foreach (HttpResponseMessage resp in twoResponses)
            {
                Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
                resp.Dispose();
            }

            // Part B: 8-way concurrent burst on brand-new SKU-BURST-8
            TaskCompletionSource barrier8 = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Task<HttpResponseMessage>[] burstTasks = new Task<HttpResponseMessage>[8];
            for (int i = 0; i < 8; i++)
            {
                int idx = i;
                byte[] burstBody = JsonSerializer.SerializeToUtf8Bytes(new
                {
                    tenantId = "tenant-a",
                    runId = $"920{idx}",
                    sku = "SKU-BURST-8",
                    title = "Burst Item",
                    category = "gear",
                    price = 800.00m - (idx * 100.00m),
                    currency = "USD",
                    inStock = true,
                    specSha256 = $"burst-sha-{idx}",
                    collectedAtUtc = new DateTimeOffset(2026, 12, 18, 11, 0, idx + 1, TimeSpan.Zero),
                });
                burstTasks[idx] = SendAtBarrierAsync(barrier8, $"burst-evt-{idx}", burstBody);
            }

            barrier8.SetResult();
            HttpResponseMessage[] burstResponses = await Task.WhenAll(burstTasks);
            foreach (HttpResponseMessage resp in burstResponses)
            {
                Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
                resp.Dispose();
            }

            await using NpgsqlConnection pg = new(pgConn);
            await pg.OpenAsync(ct);

            Assert.Equal(10L, await ExecuteScalarInt64Async(pg, "SELECT COUNT(*) FROM platform.webhook_inbox;", ct));
            Assert.Equal(1L, await ExecuteScalarInt64Async(pg, "SELECT COUNT(*) FROM ecommerce.product_snapshot WHERE sku = 'SKU-CONC-1';", ct));
            Assert.Equal(2L, await ExecuteScalarInt64Async(pg, "SELECT COUNT(*) FROM ecommerce.price_history WHERE sku = 'SKU-CONC-1';", ct));
            Assert.Equal(1L, await ExecuteScalarInt64Async(pg, "SELECT COUNT(*) FROM ecommerce.product_snapshot WHERE sku = 'SKU-BURST-8';", ct));
            Assert.Equal(8L, await ExecuteScalarInt64Async(pg, "SELECT COUNT(*) FROM ecommerce.price_history WHERE sku = 'SKU-BURST-8';", ct));

            JsonElement concHistory = await GetJsonAsync(client, "/api/platform/v1/ecommerce/products/SKU-CONC-1/history", ct);
            Assert.Equal(2, concHistory.GetProperty("items").GetArrayLength());

            JsonElement productsDoc = await GetJsonAsync(client, "/api/platform/v1/ecommerce/products?pageSize=20", ct);
            JsonElement[] items = productsDoc.GetProperty("items").EnumerateArray().ToArray();
            Assert.Equal(2, items.Length);
            Assert.Equal(180.00m, items.First(i => i.GetProperty("sku").GetString() == "SKU-CONC-1").GetProperty("price").GetDecimal());
            Assert.Equal(100.00m, items.First(i => i.GetProperty("sku").GetString() == "SKU-BURST-8").GetProperty("price").GetDecimal());
        }
        finally
        {
            if (platformProc is not null)
            {
                await platformProc.DisposeAsync();
            }

            await DropEphemeralPgDatabaseAsync(dbName);
        }
    }

    [Fact]
    public async Task PG16_Legacy_Public_Schema_Tables_Migrate_Cleanly_Into_Platform_And_Ecommerce_Schemas()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string dbName = $"maguire_wp11_mig_{Guid.NewGuid():N}";
        string pgConn = await CreateEphemeralPgDatabaseAsync(dbName, ct);

        try
        {
            // Seed legacy public tables (including coexisting empty ecommerce.product_snapshot!) BEFORE Platform initialization
            await using (NpgsqlConnection pg = new(pgConn))
            {
                await pg.OpenAsync(ct);
                await using NpgsqlCommand cmd = new("""
                    CREATE SCHEMA IF NOT EXISTS ecommerce;
                    CREATE TABLE ecommerce.product_snapshot (
                        snapshotid VARCHAR(256) PRIMARY KEY,
                        tenantid VARCHAR(128) NOT NULL,
                        sku VARCHAR(128) NOT NULL,
                        title VARCHAR(512) NOT NULL,
                        category VARCHAR(128) NOT NULL,
                        price NUMERIC(18, 4) NOT NULL,
                        currency VARCHAR(16) NOT NULL,
                        instock BOOLEAN NOT NULL,
                        specassetsha256 VARCHAR(128) NOT NULL,
                        lastrunid VARCHAR(128) NOT NULL,
                        lasteventid VARCHAR(128) NOT NULL,
                        revision BIGINT NOT NULL,
                        collectedatutc TIMESTAMP NOT NULL,
                        updatedatutc TIMESTAMP NOT NULL
                    );

                    CREATE TABLE public.ecommerce_product_snapshot (
                        snapshotid VARCHAR(256) PRIMARY KEY,
                        tenantid VARCHAR(128) NOT NULL,
                        sku VARCHAR(128) NOT NULL,
                        title VARCHAR(512) NOT NULL,
                        category VARCHAR(128) NOT NULL,
                        price NUMERIC(18, 4) NOT NULL,
                        currency VARCHAR(16) NOT NULL,
                        instock BOOLEAN NOT NULL,
                        specassetsha256 VARCHAR(128) NOT NULL,
                        lastrunid VARCHAR(128) NOT NULL,
                        lasteventid VARCHAR(128) NOT NULL,
                        revision BIGINT NOT NULL,
                        collectedatutc TIMESTAMP NOT NULL,
                        updatedatutc TIMESTAMP NOT NULL
                    );

                    INSERT INTO public.ecommerce_product_snapshot (
                        snapshotid, tenantid, sku, title, category, price, currency,
                        instock, specassetsha256, lastrunid, lasteventid, revision, collectedatutc, updatedatutc
                    ) VALUES (
                        'tenant-a::SKU-LEGACY-1', 'tenant-a', 'SKU-LEGACY-1', 'Legacy Migrated Item', 'outdoor',
                        299.00, 'USD', TRUE, 'legacy-sha', 'legacy-run-1', 'legacy-evt-1', 1, NOW(), NOW()
                    );

                    CREATE TABLE public.ecommerce_price_history (
                        historyid VARCHAR(128) PRIMARY KEY,
                        tenantid VARCHAR(128) NOT NULL,
                        sku VARCHAR(128) NOT NULL,
                        previousprice NUMERIC(18, 4) NULL,
                        newprice NUMERIC(18, 4) NOT NULL,
                        currency VARCHAR(16) NOT NULL,
                        runid VARCHAR(128) NOT NULL,
                        eventid VARCHAR(128) NOT NULL,
                        changedatutc TIMESTAMP NOT NULL
                    );

                    INSERT INTO public.ecommerce_price_history (
                        historyid, tenantid, sku, previousprice, newprice, currency, runid, eventid, changedatutc
                    ) VALUES (
                        'ph-legacy-1', 'tenant-a', 'SKU-LEGACY-1', NULL, 299.00, 'USD', 'legacy-run-1', 'legacy-evt-1', NOW()
                    );

                    CREATE TABLE public.platform_datasource (
                        datasourceid VARCHAR(128) PRIMARY KEY,
                        tenantid VARCHAR(128) NOT NULL,
                        name VARCHAR(256) NOT NULL,
                        alloweddomainsjson TEXT NOT NULL,
                        maxconcurrency INTEGER NOT NULL,
                        maxrequestspersecond DOUBLE PRECISION NOT NULL,
                        protocolauthorizationnote TEXT NOT NULL,
                        policyrevision BIGINT NOT NULL,
                        isactive BOOLEAN NOT NULL,
                        secretref VARCHAR(256) NULL,
                        encryptedsigningsecret TEXT NULL,
                        createdatutc TIMESTAMP NOT NULL,
                        updatedatutc TIMESTAMP NOT NULL
                    );

                    INSERT INTO public.platform_datasource (
                        datasourceid, tenantid, name, alloweddomainsjson, maxconcurrency, maxrequestspersecond,
                        protocolauthorizationnote, policyrevision, isactive, secretref, encryptedsigningsecret, createdatutc, updatedatutc
                    ) VALUES (
                        'ds-legacy-1', 'tenant-a', 'Legacy Storefront', '["legacy.example.com"]', 4, 20,
                        'legacy attested note', 1, TRUE, 'config:legacy', 'v1:encrypted-blob', NOW(), NOW()
                    );

                    CREATE TABLE public.platform_webhook_inbox (
                        inboxid VARCHAR(256) PRIMARY KEY,
                        eventid VARCHAR(128) NOT NULL,
                        eventtype VARCHAR(128) NOT NULL,
                        tenantid VARCHAR(128) NOT NULL,
                        receivedatutc TIMESTAMP NOT NULL
                    );

                    INSERT INTO public.platform_webhook_inbox (
                        inboxid, eventid, eventtype, tenantid, receivedatutc
                    ) VALUES (
                        'tenant-a::legacy-evt-1', 'legacy-evt-1', 'ecommerce.product.collected', 'tenant-a', NOW()
                    );

                    CREATE TABLE public.platform_user (
                        userid VARCHAR(128) PRIMARY KEY,
                        username VARCHAR(128) NOT NULL,
                        displayname VARCHAR(256) NOT NULL,
                        passwordhash VARCHAR(256) NOT NULL,
                        passwordsalt VARCHAR(256) NOT NULL,
                        role VARCHAR(64) NOT NULL,
                        tenantid VARCHAR(128) NOT NULL,
                        isactive BOOLEAN NOT NULL,
                        createdatutc TIMESTAMP NOT NULL
                    );

                    INSERT INTO public.platform_user (
                        userid, username, displayname, passwordhash, passwordsalt,
                        role, tenantid, isactive, createdatutc
                    ) VALUES (
                        'usr-legacy', 'legacy-op', 'Legacy Operator', 'hash', 'salt',
                        'TenantOperator', 'tenant-a', TRUE, NOW()
                    );
                    """, pg);
                await cmd.ExecuteNonQueryAsync(ct);
            }

            using (SqlSugarPlatformDbContext db = new(new PlatformDatabaseOptions
            {
                Provider = PlatformDbProvider.PostgreSql,
                ConnectionString = pgConn,
                EcommerceEnabled = true,
            }))
            {
                SqlSugarPlatformRepository platformRepo = new(db);
                SqlSugarEcommerceResultRepository ecomRepo = new(db);
                await platformRepo.EnsureInitializedAsync(ct);

                await using (NpgsqlConnection pg = new(pgConn))
                {
                    await pg.OpenAsync(ct);
                    long leftoverPublic = await ExecuteScalarInt64Async(pg, """
                        SELECT COUNT(*)
                        FROM information_schema.tables
                        WHERE table_schema = 'public'
                          AND table_type = 'BASE TABLE'
                          AND (table_name LIKE 'platform\_%' ESCAPE '\' OR table_name LIKE 'ecommerce\_%' ESCAPE '\');
                        """, ct);
                    Assert.Equal(0L, leftoverPublic);
                    Assert.Equal(1L, await ExecuteScalarInt64Async(pg, "SELECT COUNT(*) FROM platform.webhook_inbox WHERE eventid = 'legacy-evt-1';", ct));
                }

                PagedPlatformResult<EcommerceProductSnapshot> products = await ecomRepo.QueryProductsAsync(
                    new ProductQueryFilter("tenant-a", Sku: "SKU-LEGACY-1"), ct);
                Assert.Single(products.Items);
                Assert.Equal("SKU-LEGACY-1", products.Items[0].Sku);
                Assert.Equal(299.00m, products.Items[0].Price);

                IReadOnlyList<EcommercePriceHistory> history = await ecomRepo.ListPriceHistoryAsync("tenant-a", "SKU-LEGACY-1", ct);
                Assert.Single(history);
                Assert.Equal(299.00m, history[0].NewPrice);

                (AuthorizedDataSource DataSource, string? EncryptedSigningSecret)? ds = await platformRepo.GetDataSourceWithSecretAsync("ds-legacy-1", ct);
                Assert.NotNull(ds);
                Assert.Equal("config:legacy", ds!.Value.DataSource.SecretRef);
                Assert.Equal("v1:encrypted-blob", ds.Value.EncryptedSigningSecret);

                PlatformUser? migratedUser = await platformRepo.GetUserByIdAsync("usr-legacy", ct);
                Assert.NotNull(migratedUser);
                Assert.Equal("legacy-op", migratedUser!.Username);
            }

            // Subsequent restart re-initialization MUST be idempotent
            using SqlSugarPlatformDbContext restartedDb = new(new PlatformDatabaseOptions
            {
                Provider = PlatformDbProvider.PostgreSql,
                ConnectionString = pgConn,
                EcommerceEnabled = true,
            });
            SqlSugarPlatformRepository restartedRepo = new(restartedDb);
            SqlSugarEcommerceResultRepository restartedEcom = new(restartedDb);
            await restartedRepo.EnsureInitializedAsync(ct);

            PagedPlatformResult<EcommerceProductSnapshot> afterRestart = await restartedEcom.QueryProductsAsync(
                new ProductQueryFilter("tenant-a", Sku: "SKU-LEGACY-1"), ct);
            Assert.Single(afterRestart.Items);
            Assert.Equal(299.00m, afterRestart.Items[0].Price);
        }
        finally
        {
            await DropEphemeralPgDatabaseAsync(dbName);
        }
    }

    [Fact]
    public async Task PG16_Coexisting_NonEmpty_Legacy_And_Target_Tables_With_Divergent_Rows_Throws_And_Preserves_Both()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string dbName = $"maguire_wp11_mig_div_{Guid.NewGuid():N}";
        string pgConn = await CreateEphemeralPgDatabaseAsync(dbName, ct);

        try
        {
            await using (NpgsqlConnection pg = new(pgConn))
            {
                await pg.OpenAsync(ct);
                await using NpgsqlCommand cmd = new("""
                    CREATE SCHEMA IF NOT EXISTS ecommerce;
                    CREATE TABLE ecommerce.product_snapshot (
                        snapshotid VARCHAR(256) PRIMARY KEY,
                        tenantid VARCHAR(128) NOT NULL,
                        sku VARCHAR(128) NOT NULL,
                        title VARCHAR(512) NOT NULL,
                        category VARCHAR(128) NOT NULL,
                        price NUMERIC(18, 4) NOT NULL,
                        currency VARCHAR(16) NOT NULL,
                        instock BOOLEAN NOT NULL,
                        specassetsha256 VARCHAR(128) NOT NULL,
                        lastrunid VARCHAR(128) NOT NULL,
                        lasteventid VARCHAR(128) NOT NULL,
                        revision BIGINT NOT NULL,
                        collectedatutc TIMESTAMP NOT NULL,
                        updatedatutc TIMESTAMP NOT NULL
                    );

                    INSERT INTO ecommerce.product_snapshot (
                        snapshotid, tenantid, sku, title, category, price, currency,
                        instock, specassetsha256, lastrunid, lasteventid, revision, collectedatutc, updatedatutc
                    ) VALUES (
                        'tenant-a::SKU-DIVERGE', 'tenant-a', 'SKU-DIVERGE', 'Target Row', 'outdoor',
                        199.00, 'USD', TRUE, 'target-sha', 'run-target', 'evt-target', 2, '2026-12-18T10:05:00Z', '2026-12-18T10:05:00Z'
                    );

                    CREATE TABLE public.ecommerce_product_snapshot (
                        snapshotid VARCHAR(256) PRIMARY KEY,
                        tenantid VARCHAR(128) NOT NULL,
                        sku VARCHAR(128) NOT NULL,
                        title VARCHAR(512) NOT NULL,
                        category VARCHAR(128) NOT NULL,
                        price NUMERIC(18, 4) NOT NULL,
                        currency VARCHAR(16) NOT NULL,
                        instock BOOLEAN NOT NULL,
                        specassetsha256 VARCHAR(128) NOT NULL,
                        lastrunid VARCHAR(128) NOT NULL,
                        lasteventid VARCHAR(128) NOT NULL,
                        revision BIGINT NOT NULL,
                        collectedatutc TIMESTAMP NOT NULL,
                        updatedatutc TIMESTAMP NOT NULL
                    );

                    INSERT INTO public.ecommerce_product_snapshot (
                        snapshotid, tenantid, sku, title, category, price, currency,
                        instock, specassetsha256, lastrunid, lasteventid, revision, collectedatutc, updatedatutc
                    ) VALUES (
                        'tenant-a::SKU-DIVERGE', 'tenant-a', 'SKU-DIVERGE', 'Legacy Row', 'outdoor',
                        299.00, 'USD', TRUE, 'legacy-sha', 'run-legacy', 'evt-legacy', 1, '2026-12-18T10:00:00Z', '2026-12-18T10:00:00Z'
                    );

                    CREATE TABLE public.platform_user (
                        userid VARCHAR(128) PRIMARY KEY,
                        username VARCHAR(128) NOT NULL,
                        displayname VARCHAR(256) NOT NULL,
                        passwordhash VARCHAR(256) NOT NULL,
                        passwordsalt VARCHAR(256) NOT NULL,
                        role VARCHAR(64) NOT NULL,
                        tenantid VARCHAR(128) NOT NULL,
                        isactive BOOLEAN NOT NULL,
                        createdatutc TIMESTAMP NOT NULL
                    );

                    INSERT INTO public.platform_user (
                        userid, username, displayname, passwordhash, passwordsalt,
                        role, tenantid, isactive, createdatutc
                    ) VALUES (
                        'usr-atomic-check', 'atomic-op', 'Atomic Operator', 'hash', 'salt',
                        'TenantOperator', 'tenant-a', TRUE, NOW()
                    );
                    """, pg);
                await cmd.ExecuteNonQueryAsync(ct);
            }

            using SqlSugarPlatformDbContext db = new(new PlatformDatabaseOptions
            {
                Provider = PlatformDbProvider.PostgreSql,
                ConnectionString = pgConn,
                EcommerceEnabled = true,
            });
            SqlSugarPlatformRepository platformRepo = new(db);

            InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                platformRepo.EnsureInitializedAsync(ct));
            Assert.Contains("ecommerce_product_snapshot", ex.Message, StringComparison.Ordinal);

            // Both divergent tables and non-conflicting legacy tables MUST remain untouched (single transaction rolled back)
            await using NpgsqlConnection verifyPg = new(pgConn);
            await verifyPg.OpenAsync(ct);
            Assert.Equal(1L, await ExecuteScalarInt64Async(verifyPg, "SELECT COUNT(*) FROM public.ecommerce_product_snapshot WHERE price = 299.00;", ct));
            Assert.Equal(1L, await ExecuteScalarInt64Async(verifyPg, "SELECT COUNT(*) FROM ecommerce.product_snapshot WHERE price = 199.00;", ct));
            Assert.Equal(1L, await ExecuteScalarInt64Async(verifyPg, "SELECT COUNT(*) FROM public.platform_user WHERE userid = 'usr-atomic-check';", ct));
        }
        finally
        {
            await DropEphemeralPgDatabaseAsync(dbName);
        }
    }

    [Fact]
    public async Task PG16_Legacy_Migration_Concurrent_Insert_To_Empty_Target_Acquires_AccessExclusive_And_Retains_Both_Rows()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string dbName = $"maguire_wp11_race_tgt_{Guid.NewGuid():N}";
        string pgConn = await CreateEphemeralPgDatabaseAsync(dbName, ct);

        try
        {
            await SeedLegacyAndTargetProductSnapshotPairAsync(pgConn, includeTargetInitialRow: false, ct);

            // Connection W holds an uncommitted INSERT into the initially-empty ecommerce.product_snapshot
            await using NpgsqlConnection writerConn = new(pgConn);
            await writerConn.OpenAsync(ct);
            await using NpgsqlTransaction writerTx = await writerConn.BeginTransactionAsync(ct);
            await using (NpgsqlCommand insertWriter = new("""
                INSERT INTO ecommerce.product_snapshot (
                    snapshotid, tenantid, sku, title, category, price, currency,
                    instock, specassetsha256, lastrunid, lasteventid, revision, collectedatutc, updatedatutc
                ) VALUES (
                    'tenant-a::SKU-WRITER', 'tenant-a', 'SKU-WRITER', 'Concurrent Writer Item', 'outdoor',
                    149.00, 'USD', TRUE, 'writer-sha', 'run-writer', 'evt-writer', 1, '2026-12-18T10:01:00Z', '2026-12-18T10:01:00Z'
                );
                """, writerConn, writerTx))
            {
                Assert.Equal(1, await insertWriter.ExecuteNonQueryAsync(ct));
            }

            using SqlSugarPlatformDbContext db = new(new PlatformDatabaseOptions
            {
                Provider = PlatformDbProvider.PostgreSql,
                ConnectionString = pgConn,
                EcommerceEnabled = true,
            });
            SqlSugarPlatformRepository platformRepo = new(db);

            Task initTask = Task.Run(() => platformRepo.EnsureInitializedAsync(ct), ct);

            // Poll pg_locks until EnsureInitializedAsync blocks on AccessExclusiveLock on ecommerce.product_snapshot
            bool observedDdlWait = await WaitForAccessExclusiveLockWaitAsync(pgConn, "ecommerce", "product_snapshot", ct);
            Assert.True(observedDdlWait, "EnsureInitializedAsync must acquire ACCESS EXCLUSIVE lock BEFORE inspecting counts or dropping target tables.");

            // Writer commits while migrator is blocked on AccessExclusiveLock
            await writerTx.CommitAsync(ct);
            await initTask;

            await using NpgsqlConnection verifyPg = new(pgConn);
            await verifyPg.OpenAsync(ct);
            long retainedLegacy = await ExecuteScalarInt64Async(verifyPg, "SELECT COUNT(*) FROM ecommerce.product_snapshot WHERE sku = 'SKU-LEGACY';", ct);
            long retainedWriter = await ExecuteScalarInt64Async(verifyPg, "SELECT COUNT(*) FROM ecommerce.product_snapshot WHERE sku = 'SKU-WRITER';", ct);
            long totalRows = await ExecuteScalarInt64Async(verifyPg, "SELECT COUNT(*) FROM ecommerce.product_snapshot;", ct);
            long leftoverPublic = await ExecuteScalarInt64Async(verifyPg, """
                SELECT COUNT(*)
                FROM information_schema.tables
                WHERE table_schema = 'public'
                  AND table_type = 'BASE TABLE'
                  AND (table_name LIKE 'platform\_%' ESCAPE '\' OR table_name LIKE 'ecommerce\_%' ESCAPE '\');
                """, ct);

            Assert.Equal(1L, retainedLegacy);
            Assert.Equal(1L, retainedWriter);
            Assert.Equal(2L, totalRows);
            Assert.Equal(0L, leftoverPublic);
        }
        finally
        {
            await DropEphemeralPgDatabaseAsync(dbName);
        }
    }

    [Fact]
    public async Task PG16_Legacy_Migration_Concurrent_Insert_To_Legacy_Table_Acquires_AccessExclusive_And_Retains_All_Rows()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string dbName = $"maguire_wp11_race_leg_{Guid.NewGuid():N}";
        string pgConn = await CreateEphemeralPgDatabaseAsync(dbName, ct);

        try
        {
            await SeedLegacyAndTargetProductSnapshotPairAsync(pgConn, includeTargetInitialRow: false, ct);

            // Reverse race: Connection W holds an uncommitted INSERT on public.ecommerce_product_snapshot
            await using NpgsqlConnection writerConn = new(pgConn);
            await writerConn.OpenAsync(ct);
            await using NpgsqlTransaction writerTx = await writerConn.BeginTransactionAsync(ct);
            await using (NpgsqlCommand insertLegacyWriter = new("""
                INSERT INTO public.ecommerce_product_snapshot (
                    snapshotid, tenantid, sku, title, category, price, currency,
                    instock, specassetsha256, lastrunid, lasteventid, revision, collectedatutc, updatedatutc
                ) VALUES (
                    'tenant-a::SKU-LEGACY-WRITER', 'tenant-a', 'SKU-LEGACY-WRITER', 'Concurrent Legacy Writer Item', 'outdoor',
                    189.00, 'USD', TRUE, 'legacy-writer-sha', 'run-leg-writer', 'evt-leg-writer', 1, '2026-12-18T10:02:00Z', '2026-12-18T10:02:00Z'
                );
                """, writerConn, writerTx))
            {
                Assert.Equal(1, await insertLegacyWriter.ExecuteNonQueryAsync(ct));
            }

            using SqlSugarPlatformDbContext db = new(new PlatformDatabaseOptions
            {
                Provider = PlatformDbProvider.PostgreSql,
                ConnectionString = pgConn,
                EcommerceEnabled = true,
            });
            SqlSugarPlatformRepository platformRepo = new(db);

            Task initTask = Task.Run(() => platformRepo.EnsureInitializedAsync(ct), ct);

            bool observedDdlWait = await WaitForAccessExclusiveLockWaitAsync(pgConn, "public", "ecommerce_product_snapshot", ct);
            Assert.True(observedDdlWait, "EnsureInitializedAsync must wait on ACCESS EXCLUSIVE lock on public.ecommerce_product_snapshot.");

            await writerTx.CommitAsync(ct);
            await initTask;

            await using NpgsqlConnection verifyPg = new(pgConn);
            await verifyPg.OpenAsync(ct);
            Assert.Equal(1L, await ExecuteScalarInt64Async(verifyPg, "SELECT COUNT(*) FROM ecommerce.product_snapshot WHERE sku = 'SKU-LEGACY';", ct));
            Assert.Equal(1L, await ExecuteScalarInt64Async(verifyPg, "SELECT COUNT(*) FROM ecommerce.product_snapshot WHERE sku = 'SKU-LEGACY-WRITER';", ct));
            Assert.Equal(2L, await ExecuteScalarInt64Async(verifyPg, "SELECT COUNT(*) FROM ecommerce.product_snapshot;", ct));
            Assert.Equal(0L, await ExecuteScalarInt64Async(verifyPg, "SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = 'public' AND table_name = 'ecommerce_product_snapshot';", ct));
        }
        finally
        {
            await DropEphemeralPgDatabaseAsync(dbName);
        }
    }

    [Fact]
    public async Task PG16_Legacy_Migration_Concurrent_Conflicting_Update_Aborts_Cleanly_And_Parallel_Init_Serializes()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string conflictDbName = $"maguire_wp11_race_conf_{Guid.NewGuid():N}";
        string parallelDbName = $"maguire_wp11_race_par_{Guid.NewGuid():N}";
        string conflictConn = await CreateEphemeralPgDatabaseAsync(conflictDbName, ct);
        string parallelConn = await CreateEphemeralPgDatabaseAsync(parallelDbName, ct);

        try
        {
            // Part A: Coexisting identical row becomes conflicting via concurrent uncommitted UPDATE during migration start -> must rollback cleanly
            await SeedLegacyAndTargetProductSnapshotPairAsync(conflictConn, includeTargetInitialRow: true, ct);

            await using (NpgsqlConnection writerConn = new(conflictConn))
            {
                await writerConn.OpenAsync(ct);
                await using NpgsqlTransaction writerTx = await writerConn.BeginTransactionAsync(ct);
                await using (NpgsqlCommand updCmd = new(
                    "UPDATE ecommerce.product_snapshot SET price = 399.00 WHERE sku = 'SKU-LEGACY';",
                    writerConn,
                    writerTx))
                {
                    Assert.Equal(1, await updCmd.ExecuteNonQueryAsync(ct));
                }

                using SqlSugarPlatformDbContext conflictDb = new(new PlatformDatabaseOptions
                {
                    Provider = PlatformDbProvider.PostgreSql,
                    ConnectionString = conflictConn,
                    EcommerceEnabled = true,
                });
                SqlSugarPlatformRepository conflictRepo = new(conflictDb);

                Task initTask = Task.Run(() => conflictRepo.EnsureInitializedAsync(ct), ct);
                bool observedDdlWait = await WaitForAccessExclusiveLockWaitAsync(conflictConn, "ecommerce", "product_snapshot", ct);
                Assert.True(observedDdlWait);

                await writerTx.CommitAsync(ct);

                InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(() => initTask);
                Assert.Contains("ecommerce_product_snapshot", ex.Message, StringComparison.Ordinal);
            }

            await using (NpgsqlConnection verifyConflictPg = new(conflictConn))
            {
                await verifyConflictPg.OpenAsync(ct);
                Assert.Equal(1L, await ExecuteScalarInt64Async(verifyConflictPg, "SELECT COUNT(*) FROM public.ecommerce_product_snapshot WHERE sku = 'SKU-LEGACY' AND price = 299.00;", ct));
                Assert.Equal(1L, await ExecuteScalarInt64Async(verifyConflictPg, "SELECT COUNT(*) FROM ecommerce.product_snapshot WHERE sku = 'SKU-LEGACY' AND price = 399.00;", ct));
            }

            // Part B: Two parallel SqlSugarPlatformDbContext instances calling EnsureInitializedAsync() simultaneously on legacy DB
            await SeedLegacyAndTargetProductSnapshotPairAsync(parallelConn, includeTargetInitialRow: false, ct);
            await using (NpgsqlConnection addWriterRow = new(parallelConn))
            {
                await addWriterRow.OpenAsync(ct);
                await using NpgsqlCommand cmd = new("""
                    INSERT INTO ecommerce.product_snapshot (
                        snapshotid, tenantid, sku, title, category, price, currency,
                        instock, specassetsha256, lastrunid, lasteventid, revision, collectedatutc, updatedatutc
                    ) VALUES (
                        'tenant-a::SKU-TARGET-ONLY', 'tenant-a', 'SKU-TARGET-ONLY', 'Target Item', 'outdoor',
                        120.00, 'USD', TRUE, 'target-sha', 'run-tgt', 'evt-tgt', 1, '2026-12-18T10:03:00Z', '2026-12-18T10:03:00Z'
                    );
                    """, addWriterRow);
                await cmd.ExecuteNonQueryAsync(ct);
            }

            using SqlSugarPlatformDbContext db1 = new(new PlatformDatabaseOptions { Provider = PlatformDbProvider.PostgreSql, ConnectionString = parallelConn, EcommerceEnabled = true });
            using SqlSugarPlatformDbContext db2 = new(new PlatformDatabaseOptions { Provider = PlatformDbProvider.PostgreSql, ConnectionString = parallelConn, EcommerceEnabled = true });
            using Barrier startBarrier = new(2);

            Task t1 = Task.Run(async () =>
            {
                startBarrier.SignalAndWait(ct);
                await db1.EnsureInitializedAsync(ct);
            }, ct);
            Task t2 = Task.Run(async () =>
            {
                startBarrier.SignalAndWait(ct);
                await db2.EnsureInitializedAsync(ct);
            }, ct);
            await Task.WhenAll(t1, t2);

            await using NpgsqlConnection verifyParPg = new(parallelConn);
            await verifyParPg.OpenAsync(ct);
            Assert.Equal(1L, await ExecuteScalarInt64Async(verifyParPg, "SELECT COUNT(*) FROM ecommerce.product_snapshot WHERE sku = 'SKU-LEGACY';", ct));
            Assert.Equal(1L, await ExecuteScalarInt64Async(verifyParPg, "SELECT COUNT(*) FROM ecommerce.product_snapshot WHERE sku = 'SKU-TARGET-ONLY';", ct));
            Assert.Equal(2L, await ExecuteScalarInt64Async(verifyParPg, "SELECT COUNT(*) FROM ecommerce.product_snapshot;", ct));
            Assert.Equal(0L, await ExecuteScalarInt64Async(verifyParPg, "SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = 'public' AND table_name = 'ecommerce_product_snapshot';", ct));
        }
        finally
        {
            await DropEphemeralPgDatabaseAsync(conflictDbName);
            await DropEphemeralPgDatabaseAsync(parallelDbName);
        }
    }

    [Theory]
    [InlineData("missing-key")]
    [InlineData("narrow")]
    public async Task PG16_Legacy_Migration_Rejects_Broken_PrimaryKey_Or_Narrowed_Column_Without_Mutating_Tables(
        string mode)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string dbName = $"maguire_wp11_badleg_{Guid.NewGuid():N}";
        string pgConn = await CreateEphemeralPgDatabaseAsync(dbName, ct);

        try
        {
            await SeedLegacyAndTargetProductSnapshotPairAsync(pgConn, includeTargetInitialRow: false, ct);

            await using (NpgsqlConnection pg = new(pgConn))
            {
                await pg.OpenAsync(ct);
                string alterSql = mode switch
                {
                    "missing-key" => "ALTER TABLE public.ecommerce_product_snapshot DROP CONSTRAINT ecommerce_product_snapshot_pkey;",
                    "narrow" => "ALTER TABLE public.ecommerce_product_snapshot ALTER COLUMN sku TYPE VARCHAR(16);",
                    _ => throw new ArgumentOutOfRangeException(nameof(mode)),
                };
                await using NpgsqlCommand alterCmd = new(alterSql, pg);
                await alterCmd.ExecuteNonQueryAsync(ct);
            }

            using SqlSugarPlatformDbContext db = new(new PlatformDatabaseOptions
            {
                Provider = PlatformDbProvider.PostgreSql,
                ConnectionString = pgConn,
                EcommerceEnabled = true,
            });
            SqlSugarPlatformRepository platformRepo = new(db);

            await Assert.ThrowsAsync<InvalidOperationException>(() => platformRepo.EnsureInitializedAsync(ct));

            await using NpgsqlConnection verifyPg = new(pgConn);
            await verifyPg.OpenAsync(ct);
            Assert.Equal(1L, await ExecuteScalarInt64Async(verifyPg, "SELECT COUNT(*) FROM public.ecommerce_product_snapshot;", ct));
            Assert.Equal(0L, await ExecuteScalarInt64Async(verifyPg, "SELECT COUNT(*) FROM ecommerce.product_snapshot;", ct));

            // Verify target ecommerce.product_snapshot retained its authoritative PK and sku VARCHAR(128).
            Assert.Equal(1L, await ExecuteScalarInt64Async(verifyPg, """
                SELECT COUNT(*)
                FROM pg_index
                WHERE indrelid = to_regclass('ecommerce.product_snapshot')
                  AND indisprimary;
                """, ct));
            Assert.Equal(128L, await ExecuteScalarInt64Async(verifyPg, """
                SELECT character_maximum_length::bigint
                FROM information_schema.columns
                WHERE table_schema = 'ecommerce'
                  AND table_name = 'product_snapshot'
                  AND column_name = 'sku';
                """, ct));
        }
        finally
        {
            await DropEphemeralPgDatabaseAsync(dbName);
        }
    }

    [Theory]
    [InlineData("valid-64bit")]
    [InlineData("revision-integer")]
    [InlineData("instock-text")]
    [InlineData("collectedatutc-text")]
    public async Task PG16_Legacy_Migration_Without_TargetTable_Validates_Full_Clr_Column_Types(string mode)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string dbName = $"maguire_wp11_clr_{Guid.NewGuid():N}";
        string pgConn = await CreateEphemeralPgDatabaseAsync(dbName, ct);

        try
        {
            string revisionType = string.Equals(mode, "revision-integer", StringComparison.Ordinal) ? "INTEGER" : "BIGINT";
            string inStockType = string.Equals(mode, "instock-text", StringComparison.Ordinal) ? "TEXT" : "BOOLEAN";
            string inStockValue = string.Equals(mode, "instock-text", StringComparison.Ordinal) ? "'true'" : "TRUE";
            string collectedType = string.Equals(mode, "collectedatutc-text", StringComparison.Ordinal) ? "TEXT" : "TIMESTAMP";
            string collectedValue = string.Equals(mode, "collectedatutc-text", StringComparison.Ordinal)
                ? "'2026-12-18T10:00:00Z'"
                : "TIMESTAMP '2026-12-18 10:00:00'";

            // Seed ONLY legacy public.ecommerce_product_snapshot (NO pre-created ecommerce.product_snapshot target table!)
            await using (NpgsqlConnection pg = new(pgConn))
            {
                await pg.OpenAsync(ct);
                await using NpgsqlCommand cmd = new($"""
                    CREATE TABLE public.ecommerce_product_snapshot (
                        snapshotid VARCHAR(256) PRIMARY KEY,
                        tenantid VARCHAR(128) NOT NULL,
                        sku VARCHAR(128) NOT NULL,
                        title VARCHAR(512) NOT NULL,
                        category VARCHAR(128) NOT NULL,
                        price NUMERIC(18, 4) NOT NULL,
                        currency VARCHAR(16) NOT NULL,
                        instock {inStockType} NOT NULL,
                        specassetsha256 VARCHAR(128) NOT NULL,
                        lastrunid VARCHAR(128) NOT NULL,
                        lasteventid VARCHAR(128) NOT NULL,
                        revision {revisionType} NOT NULL,
                        collectedatutc {collectedType} NOT NULL,
                        updatedatutc TIMESTAMP NOT NULL
                    );

                    INSERT INTO public.ecommerce_product_snapshot (
                        snapshotid, tenantid, sku, title, category, price, currency,
                        instock, specassetsha256, lastrunid, lasteventid, revision, collectedatutc, updatedatutc
                    ) VALUES (
                        'tenant-a::SKU-CLR-1', 'tenant-a', 'SKU-CLR-1', 'CLR Type Check Item', 'outdoor',
                        299.00, 'USD', {inStockValue}, 'clr-sha', 'run-clr', 'evt-clr', 1, {collectedValue}, TIMESTAMP '2026-12-18 10:00:00'
                    );
                    """, pg);
                await cmd.ExecuteNonQueryAsync(ct);
            }

            using SqlSugarPlatformDbContext db = new(new PlatformDatabaseOptions
            {
                Provider = PlatformDbProvider.PostgreSql,
                ConnectionString = pgConn,
                EcommerceEnabled = true,
            });
            SqlSugarPlatformRepository platformRepo = new(db);

            if (string.Equals(mode, "valid-64bit", StringComparison.Ordinal))
            {
                await platformRepo.EnsureInitializedAsync(ct);

                await using NpgsqlConnection verifyPg = new(pgConn);
                await verifyPg.OpenAsync(ct);
                Assert.Null(await new NpgsqlCommand("SELECT to_regclass('public.ecommerce_product_snapshot')::text;", verifyPg).ExecuteScalarAsync(ct) as string);
                Assert.Equal(1L, await ExecuteScalarInt64Async(verifyPg, "SELECT COUNT(*) FROM ecommerce.product_snapshot;", ct));

                // Verify 64-bit Revision (> int.MaxValue) and boolean InStock update + SqlSugar readback succeeds
                await using (NpgsqlCommand updCmd = new(
                    "UPDATE ecommerce.product_snapshot SET revision = @rev, instock = @stock WHERE snapshotid = @id;",
                    verifyPg))
                {
                    updCmd.Parameters.AddWithValue("@rev", 2_147_483_648L);
                    updCmd.Parameters.AddWithValue("@stock", true);
                    updCmd.Parameters.AddWithValue("@id", "tenant-a::SKU-CLR-1");
                    Assert.Equal(1, await updCmd.ExecuteNonQueryAsync(ct));
                }

                SqlSugarEcommerceResultRepository ecomRepo = new(db);
                PagedPlatformResult<EcommerceProductSnapshot> queried = await ecomRepo.QueryProductsAsync(
                    new ProductQueryFilter("tenant-a", null, "SKU-CLR-1", null, null, null, 1, 10),
                    ct);
                EcommerceProductSnapshot snap = Assert.Single(queried.Items);
                Assert.Equal(2_147_483_648L, snap.Revision);
                Assert.True(snap.InStock);
            }
            else
            {
                await Assert.ThrowsAsync<InvalidOperationException>(() => platformRepo.EnsureInitializedAsync(ct));

                await using NpgsqlConnection verifyPg = new(pgConn);
                await verifyPg.OpenAsync(ct);
                Assert.Equal(1L, await ExecuteScalarInt64Async(verifyPg, "SELECT COUNT(*) FROM public.ecommerce_product_snapshot;", ct));
                object? targetReg = await new NpgsqlCommand("SELECT to_regclass('ecommerce.product_snapshot')::text;", verifyPg).ExecuteScalarAsync(ct);
                Assert.True(targetReg is null or DBNull);
            }
        }
        finally
        {
            await DropEphemeralPgDatabaseAsync(dbName);
        }
    }

    [Theory]
    [InlineData("TIMESTAMP", "Asia/Shanghai")]
    [InlineData("TIMESTAMP", "UTC")]
    [InlineData("TIMESTAMPTZ", "Asia/Shanghai")]
    [InlineData("TIMESTAMPTZ", "UTC")]
    public async Task PG16_Live_PlatformApi_Legacy_Timestamp_Migration_Preserves_Utc_And_Microsecond_Order(
        string columnType,
        string timeZone)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (_, string platformApiDll) = LocatePlatformApiBinary();

        string dbName = $"maguire_wp11_ts_{Guid.NewGuid():N}";
        string pgConn = await CreateEphemeralPgDatabaseAsync(dbName, ct);
        const string webhookSecret = "pg16-ts-mig-webhook-secret";
        const string tokenSigningSecret = "pg16-ts-mig-jwt-signing-secret-32chars";

        ProcessHandle? platformProc = null;
        try
        {
            await using (NpgsqlConnection pg = new(pgConn))
            {
                await pg.OpenAsync(ct);
                await using (NpgsqlCommand tzCmd = new($"ALTER DATABASE \"{dbName}\" SET TimeZone TO '{timeZone}';", pg))
                {
                    await tzCmd.ExecuteNonQueryAsync(ct);
                }

                string seededLiteral = string.Equals(columnType, "TIMESTAMPTZ", StringComparison.Ordinal)
                    ? "TIMESTAMPTZ '2026-12-18 10:59:55+00'"
                    : "TIMESTAMP '2026-12-18 10:59:55'";

                await using NpgsqlCommand cmd = new($"""
                    CREATE TABLE public.ecommerce_product_snapshot (
                        snapshotid VARCHAR(256) PRIMARY KEY,
                        tenantid VARCHAR(128) NOT NULL,
                        sku VARCHAR(128) NOT NULL,
                        title VARCHAR(512) NOT NULL,
                        category VARCHAR(128) NOT NULL,
                        price NUMERIC(18, 4) NOT NULL,
                        currency VARCHAR(16) NOT NULL,
                        instock BOOLEAN NOT NULL,
                        specassetsha256 VARCHAR(128) NOT NULL,
                        lastrunid VARCHAR(128) NOT NULL,
                        lasteventid VARCHAR(128) NOT NULL,
                        revision BIGINT NOT NULL,
                        collectedatutc {columnType} NOT NULL,
                        updatedatutc {columnType} NOT NULL
                    );

                    INSERT INTO public.ecommerce_product_snapshot (
                        snapshotid, tenantid, sku, title, category, price, currency,
                        instock, specassetsha256, lastrunid, lasteventid, revision, collectedatutc, updatedatutc
                    ) VALUES (
                        'tenant-a::SKU-TIME', 'tenant-a', 'SKU-TIME', 'Timestamp Matrix Item', 'outdoor',
                        190.00, 'USD', TRUE, 'ts-sha-0', 'run-ts-0', 'evt-time-0', 1, {seededLiteral}, {seededLiteral}
                    );
                    """, pg);
                await cmd.ExecuteNonQueryAsync(ct);
            }

            string seedUsersJson = JsonSerializer.Serialize(new[]
            {
                new { username = "op-a", displayName = "Tenant A Operator", password = "OpA#Password1", role = "TenantOperator", tenantId = "tenant-a" },
            });

            platformProc = await StartPlatformApiProcessAsync(
                platformApiDll,
                pgConn,
                "http://127.0.0.1:19999",
                "unused-runtime-key",
                tokenSigningSecret,
                webhookSecret,
                seedUsersJson,
                ct,
                processTimeZone: timeZone,
                ecommerceEnabled: true);

            await VerifyMigratedProductSnapshotTimestampColumnsAsync(pgConn, ct);

            using HttpClient client = new() { BaseAddress = new Uri(platformProc.HttpUrl) };
            string token = await LoginAsync(client, "op-a", "OpA#Password1", ct);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

            await AssertProductSnapshotAnd3StepWebhookMatrixAsync(client, pgConn, webhookSecret, ct);
        }
        finally
        {
            if (platformProc is not null)
            {
                await platformProc.DisposeAsync();
            }

            await DropEphemeralPgDatabaseAsync(dbName);
        }
    }

    [Fact]
    public async Task PG16_Legacy_Migration_Coexisting_Timestamptz_Into_Timestamp_Target_Preserves_Utc_And_Order()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (_, string platformApiDll) = LocatePlatformApiBinary();

        string dbName = $"maguire_wp11_tscox_{Guid.NewGuid():N}";
        string pgConn = await CreateEphemeralPgDatabaseAsync(dbName, ct);
        const string webhookSecret = "pg16-tscox-webhook-secret";
        const string tokenSigningSecret = "pg16-tscox-jwt-signing-secret-32chars";

        ProcessHandle? platformProc = null;
        try
        {
            await using (NpgsqlConnection pg = new(pgConn))
            {
                await pg.OpenAsync(ct);
                await using (NpgsqlCommand tzCmd = new($"ALTER DATABASE \"{dbName}\" SET TimeZone TO 'Asia/Shanghai';", pg))
                {
                    await tzCmd.ExecuteNonQueryAsync(ct);
                }

                await using NpgsqlCommand cmd = new("""
                    CREATE SCHEMA IF NOT EXISTS ecommerce;
                    CREATE TABLE ecommerce.product_snapshot (
                        snapshotid VARCHAR(256) PRIMARY KEY,
                        tenantid VARCHAR(128) NOT NULL,
                        sku VARCHAR(128) NOT NULL,
                        title VARCHAR(512) NOT NULL,
                        category VARCHAR(128) NOT NULL,
                        price NUMERIC(18, 4) NOT NULL,
                        currency VARCHAR(16) NOT NULL,
                        instock BOOLEAN NOT NULL,
                        specassetsha256 VARCHAR(128) NOT NULL,
                        lastrunid VARCHAR(128) NOT NULL,
                        lasteventid VARCHAR(128) NOT NULL,
                        revision BIGINT NOT NULL,
                        collectedatutc TIMESTAMP NOT NULL,
                        updatedatutc TIMESTAMP NOT NULL
                    );

                    INSERT INTO ecommerce.product_snapshot (
                        snapshotid, tenantid, sku, title, category, price, currency,
                        instock, specassetsha256, lastrunid, lasteventid, revision, collectedatutc, updatedatutc
                    ) VALUES (
                        'tenant-a::SKU-SHARED', 'tenant-a', 'SKU-SHARED', 'Shared Item', 'outdoor',
                        88.00, 'USD', TRUE, 'shared-sha', 'run-shared', 'evt-shared', 1, TIMESTAMP '2026-12-18 10:00:00', TIMESTAMP '2026-12-18 10:00:00'
                    );

                    CREATE TABLE public.ecommerce_product_snapshot (
                        snapshotid VARCHAR(256) PRIMARY KEY,
                        tenantid VARCHAR(128) NOT NULL,
                        sku VARCHAR(128) NOT NULL,
                        title VARCHAR(512) NOT NULL,
                        category VARCHAR(128) NOT NULL,
                        price NUMERIC(18, 4) NOT NULL,
                        currency VARCHAR(16) NOT NULL,
                        instock BOOLEAN NOT NULL,
                        specassetsha256 VARCHAR(128) NOT NULL,
                        lastrunid VARCHAR(128) NOT NULL,
                        lasteventid VARCHAR(128) NOT NULL,
                        revision BIGINT NOT NULL,
                        collectedatutc TIMESTAMPTZ NOT NULL,
                        updatedatutc TIMESTAMPTZ NOT NULL
                    );

                    INSERT INTO public.ecommerce_product_snapshot (
                        snapshotid, tenantid, sku, title, category, price, currency,
                        instock, specassetsha256, lastrunid, lasteventid, revision, collectedatutc, updatedatutc
                    ) VALUES
                    (
                        'tenant-a::SKU-SHARED', 'tenant-a', 'SKU-SHARED', 'Shared Item', 'outdoor',
                        88.00, 'USD', TRUE, 'shared-sha', 'run-shared', 'evt-shared', 1, TIMESTAMPTZ '2026-12-18 10:00:00+00', TIMESTAMPTZ '2026-12-18 10:00:00+00'
                    ),
                    (
                        'tenant-a::SKU-TIME', 'tenant-a', 'SKU-TIME', 'Timestamp Matrix Item', 'outdoor',
                        190.00, 'USD', TRUE, 'ts-sha-0', 'run-ts-0', 'evt-time-0', 1, TIMESTAMPTZ '2026-12-18 10:59:55+00', TIMESTAMPTZ '2026-12-18 10:59:55+00'
                    );
                    """, pg);
                await cmd.ExecuteNonQueryAsync(ct);
            }

            string seedUsersJson = JsonSerializer.Serialize(new[]
            {
                new { username = "op-a", displayName = "Tenant A Operator", password = "OpA#Password1", role = "TenantOperator", tenantId = "tenant-a" },
            });

            platformProc = await StartPlatformApiProcessAsync(
                platformApiDll,
                pgConn,
                "http://127.0.0.1:19999",
                "unused-runtime-key",
                tokenSigningSecret,
                webhookSecret,
                seedUsersJson,
                ct,
                processTimeZone: "Asia/Shanghai",
                ecommerceEnabled: true);

            await VerifyMigratedProductSnapshotTimestampColumnsAsync(pgConn, ct);

            using HttpClient client = new() { BaseAddress = new Uri(platformProc.HttpUrl) };
            string token = await LoginAsync(client, "op-a", "OpA#Password1", ct);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

            await AssertProductSnapshotAnd3StepWebhookMatrixAsync(client, pgConn, webhookSecret, ct);
        }
        finally
        {
            if (platformProc is not null)
            {
                await platformProc.DisposeAsync();
            }

            await DropEphemeralPgDatabaseAsync(dbName);
        }
    }

    [Theory]
    [InlineData("TIMESTAMP(0)")]
    [InlineData("TIMESTAMPTZ(0)")]
    [InlineData("TIMESTAMP(3)")]
    public async Task PG16_Legacy_Migration_Rejects_Reduced_DateTime_Precision_And_Preserves_Public_Table(string columnType)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string dbName = $"maguire_wp11_dtprec_{Guid.NewGuid():N}";
        string pgConn = await CreateEphemeralPgDatabaseAsync(dbName, ct);

        try
        {
            await using (NpgsqlConnection pg = new(pgConn))
            {
                await pg.OpenAsync(ct);
                await using NpgsqlCommand cmd = new($"""
                    CREATE TABLE public.ecommerce_product_snapshot (
                        snapshotid VARCHAR(256) PRIMARY KEY,
                        tenantid VARCHAR(128) NOT NULL,
                        sku VARCHAR(128) NOT NULL,
                        title VARCHAR(512) NOT NULL,
                        category VARCHAR(128) NOT NULL,
                        price NUMERIC(18, 4) NOT NULL,
                        currency VARCHAR(16) NOT NULL,
                        instock BOOLEAN NOT NULL,
                        specassetsha256 VARCHAR(128) NOT NULL,
                        lastrunid VARCHAR(128) NOT NULL,
                        lasteventid VARCHAR(128) NOT NULL,
                        revision BIGINT NOT NULL,
                        collectedatutc {columnType} NOT NULL,
                        updatedatutc {columnType} NOT NULL
                    );

                    INSERT INTO public.ecommerce_product_snapshot (
                        snapshotid, tenantid, sku, title, category, price, currency,
                        instock, specassetsha256, lastrunid, lasteventid, revision, collectedatutc, updatedatutc
                    ) VALUES (
                        'tenant-a::SKU-TIME', 'tenant-a', 'SKU-TIME', 'Low Precision Item', 'outdoor',
                        190.00, 'USD', TRUE, 'ts-sha-0', 'run-ts-0', 'evt-time-0', 1, '2026-12-18T10:59:55Z', '2026-12-18T10:59:55Z'
                    );
                    """, pg);
                await cmd.ExecuteNonQueryAsync(ct);
            }

            using SqlSugarPlatformDbContext db = new(new PlatformDatabaseOptions
            {
                Provider = PlatformDbProvider.PostgreSql,
                ConnectionString = pgConn,
                EcommerceEnabled = true,
            });
            SqlSugarPlatformRepository platformRepo = new(db);

            InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                platformRepo.EnsureInitializedAsync(ct));
            Assert.Contains("datetime precision", ex.Message, StringComparison.OrdinalIgnoreCase);

            await using NpgsqlConnection verifyPg = new(pgConn);
            await verifyPg.OpenAsync(ct);
            Assert.Equal(1L, await ExecuteScalarInt64Async(verifyPg, "SELECT COUNT(*) FROM public.ecommerce_product_snapshot WHERE sku = 'SKU-TIME' AND price = 190.00;", ct));
            object? targetReg = await new NpgsqlCommand("SELECT to_regclass('ecommerce.product_snapshot')::text;", verifyPg).ExecuteScalarAsync(ct);
            Assert.True(targetReg is null or DBNull);
        }
        finally
        {
            await DropEphemeralPgDatabaseAsync(dbName);
        }
    }

    [Fact]
    public async Task PG16_Live_PlatformApi_Request_Size_Limit_16MiB_Boundary_Returns_Deterministic_4xx_Zero_Writes()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (_, string platformApiDll) = LocatePlatformApiBinary();

        string dbName = $"maguire_wp11_16mib_{Guid.NewGuid():N}";
        string pgConn = await CreateEphemeralPgDatabaseAsync(dbName, ct);
        const string webhookSecret = "pg16-16mib-webhook-secret";
        const string tokenSigningSecret = "pg16-16mib-jwt-signing-secret-32chars";
        const int maxJsonBytes = 16 * 1024 * 1024; // 16,777,216 bytes

        ProcessHandle? platformProc = null;
        try
        {
            string seedUsersJson = JsonSerializer.Serialize(new[]
            {
                new { username = "op-a", displayName = "Tenant A Operator", password = "OpA#Password1", role = "TenantOperator", tenantId = "tenant-a" },
            });

            platformProc = await StartPlatformApiProcessAsync(
                platformApiDll,
                pgConn,
                "http://127.0.0.1:19999",
                "unused-runtime-key",
                tokenSigningSecret,
                webhookSecret,
                seedUsersJson,
                ct);

            using HttpClient client = new() { BaseAddress = new Uri(platformProc.HttpUrl) };
            string token = await LoginAsync(client, "op-a", "OpA#Password1", ct);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

            string baseDupJson = """
                {
                  "spiderId": "ecommerce-catalog",
                  "tenantId": "tenant-a",
                  "solutionId": "ecommerce",
                  "dataSourceId": "ecom-storefront",
                  "sealInput": true,
                  "tasks": [{ "kind": "Operation", "targetName": "sku.quote", "sourceId": "ecom-storefront", "SourceId": "ecom-storefront-b", "input": { "baseUri": "http://127.0.0.1:8080", "sku": "SKU-01" } }]
                }
                """;

            byte[] exactLimitBytes = PadUtf8JsonWithTrailingSpaces(baseDupJson, maxJsonBytes);
            Assert.Equal(maxJsonBytes, exactLimitBytes.Length);

            byte[] overLimitBytes = PadUtf8JsonWithTrailingSpaces(baseDupJson, maxJsonBytes + 1);
            Assert.Equal(maxJsonBytes + 1, overLimitBytes.Length);

            // 1. Exact 16,777,216 bytes with duplicate keys -> 400 Bad Request ProblemDetails
            using (ByteArrayContent content = new(exactLimitBytes))
            {
                content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
                using HttpResponseMessage resp = await client.PostAsync("/api/platform/v1/runs", content, ct);
                string body = await resp.Content.ReadAsStringAsync(ct);
                Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
                Assert.Contains("application/problem+json", resp.Content.Headers.ContentType?.ToString() ?? string.Empty, StringComparison.OrdinalIgnoreCase);
                using JsonDocument doc = JsonDocument.Parse(body);
                Assert.Equal(400, doc.RootElement.GetProperty("status").GetInt32());
            }

            // 2. Exact 16,777,217 bytes with Content-Length -> 413 Payload Too Large ProblemDetails (NEVER 500)
            using (ByteArrayContent content = new(overLimitBytes))
            {
                content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
                using HttpResponseMessage resp = await client.PostAsync("/api/platform/v1/runs", content, ct);
                string body = await resp.Content.ReadAsStringAsync(ct);
                Assert.Equal(HttpStatusCode.RequestEntityTooLarge, resp.StatusCode);
                Assert.Contains("application/problem+json", resp.Content.Headers.ContentType?.ToString() ?? string.Empty, StringComparison.OrdinalIgnoreCase);
                using JsonDocument doc = JsonDocument.Parse(body);
                Assert.Equal(413, doc.RootElement.GetProperty("status").GetInt32());
            }

            // 3. Exact 16,777,217 bytes via Transfer-Encoding: chunked (no Content-Length) -> 413 Payload Too Large ProblemDetails
            using (HttpRequestMessage chunkedReq = new(HttpMethod.Post, "/api/platform/v1/runs"))
            {
                chunkedReq.Headers.TransferEncodingChunked = true;
                chunkedReq.Content = new ChunkedByteArrayContent(overLimitBytes);
                chunkedReq.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
                Assert.Null(chunkedReq.Content.Headers.ContentLength);

                using HttpResponseMessage resp = await client.SendAsync(chunkedReq, ct);
                string body = await resp.Content.ReadAsStringAsync(ct);
                Assert.Equal(HttpStatusCode.RequestEntityTooLarge, resp.StatusCode);
                Assert.Contains("application/problem+json", resp.Content.Headers.ContentType?.ToString() ?? string.Empty, StringComparison.OrdinalIgnoreCase);
                using JsonDocument doc = JsonDocument.Parse(body);
                Assert.Equal(413, doc.RootElement.GetProperty("status").GetInt32());
            }

            // 4. Exact 16,777,217 bytes on /api/platform/v1/webhooks/maguire -> 413 Payload Too Large ProblemDetails
            using (HttpRequestMessage webhookReq = new(HttpMethod.Post, "/api/platform/v1/webhooks/maguire"))
            {
                webhookReq.Content = new ChunkedByteArrayContent(overLimitBytes);
                webhookReq.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
                using HttpResponseMessage resp = await client.SendAsync(webhookReq, ct);
                string body = await resp.Content.ReadAsStringAsync(ct);
                Assert.Equal(HttpStatusCode.RequestEntityTooLarge, resp.StatusCode);
                Assert.Contains("application/problem+json", resp.Content.Headers.ContentType?.ToString() ?? string.Empty, StringComparison.OrdinalIgnoreCase);
                using JsonDocument doc = JsonDocument.Parse(body);
                Assert.Equal(413, doc.RootElement.GetProperty("status").GetInt32());
            }

            await using NpgsqlConnection verifyPg = new(pgConn);
            await verifyPg.OpenAsync(ct);
            Assert.Equal(0L, await ExecuteScalarInt64Async(verifyPg, "SELECT COUNT(*) FROM platform.run_registry;", ct));
            Assert.Equal(0L, await ExecuteScalarInt64Async(verifyPg, "SELECT COUNT(*) FROM platform.webhook_inbox;", ct));
        }
        finally
        {
            if (platformProc is not null)
            {
                await platformProc.DisposeAsync();
            }

            await DropEphemeralPgDatabaseAsync(dbName);
        }
    }

    [Theory]
    [InlineData("NATIVE", "Asia/Shanghai")]
    [InlineData("NATIVE", "UTC")]
    [InlineData("TIMESTAMP", "Asia/Shanghai")]
    [InlineData("TIMESTAMP", "UTC")]
    [InlineData("TIMESTAMPTZ", "Asia/Shanghai")]
    [InlineData("TIMESTAMPTZ", "UTC")]
    public async Task PG16_InProcess_Repository_Timestamp_And_TimeZone_Matrix_Preserves_Exact_Utc_WallClock(
        string mode,
        string timeZone)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string dbName = $"maguire_wp11_inproc_ts_{Guid.NewGuid():N}";
        // CreateEphemeralPgDatabaseAsync opens NpgsqlConnection first in-process (EnableLegacyTimestampBehavior == false).
        string pgConn = await CreateEphemeralPgDatabaseAsync(dbName, ct);
        const string webhookSecret = "pg16-inproc-ts-secret";

        try
        {
            await using (NpgsqlConnection pg = new(pgConn))
            {
                await pg.OpenAsync(ct);
                await using (NpgsqlCommand tzCmd = new($"ALTER DATABASE \"{dbName}\" SET TimeZone TO '{timeZone}';", pg))
                {
                    await tzCmd.ExecuteNonQueryAsync(ct);
                }

                if (!string.Equals(mode, "NATIVE", StringComparison.Ordinal))
                {
                    string seededLiteral = string.Equals(mode, "TIMESTAMPTZ", StringComparison.Ordinal)
                        ? "TIMESTAMPTZ '2026-12-18 10:59:55+00'"
                        : "TIMESTAMP '2026-12-18 10:59:55'";

                    await using NpgsqlCommand seedCmd = new($"""
                        CREATE TABLE public.ecommerce_product_snapshot (
                            snapshotid VARCHAR(256) PRIMARY KEY,
                            tenantid VARCHAR(128) NOT NULL,
                            sku VARCHAR(128) NOT NULL,
                            title VARCHAR(512) NOT NULL,
                            category VARCHAR(128) NOT NULL,
                            price NUMERIC(18, 4) NOT NULL,
                            currency VARCHAR(16) NOT NULL,
                            instock BOOLEAN NOT NULL,
                            specassetsha256 VARCHAR(128) NOT NULL,
                            lastrunid VARCHAR(128) NOT NULL,
                            lasteventid VARCHAR(128) NOT NULL,
                            revision BIGINT NOT NULL,
                            collectedatutc {mode} NOT NULL,
                            updatedatutc {mode} NOT NULL
                        );

                        INSERT INTO public.ecommerce_product_snapshot (
                            snapshotid, tenantid, sku, title, category, price, currency,
                            instock, specassetsha256, lastrunid, lasteventid, revision, collectedatutc, updatedatutc
                        ) VALUES (
                            'tenant-a::SKU-TIME', 'tenant-a', 'SKU-TIME', 'InProc Timestamp Item', 'outdoor',
                            190.00, 'USD', TRUE, 'ts-sha-0', 'run-ts-0', 'evt-time-0', 1, {seededLiteral}, {seededLiteral}
                        );
                        """, pg);
                    await seedCmd.ExecuteNonQueryAsync(ct);
                }
            }

            using SqlSugarPlatformDbContext db = new(new PlatformDatabaseOptions
            {
                Provider = PlatformDbProvider.PostgreSql,
                ConnectionString = pgConn,
                EcommerceEnabled = true,
            });
            SqlSugarPlatformRepository platformRepo = new(db);
            SqlSugarEcommerceResultRepository ecomRepo = new(db);
            await platformRepo.EnsureInitializedAsync(ct);

            await VerifyMigratedProductSnapshotTimestampColumnsAsync(pgConn, ct);

            if (!string.Equals(mode, "NATIVE", StringComparison.Ordinal))
            {
                PagedPlatformResult<EcommerceProductSnapshot> initial = await ecomRepo.QueryProductsAsync(
                    new ProductQueryFilter("tenant-a", null, "SKU-TIME", null, null, null, 1, 10),
                    ct);
                EcommerceProductSnapshot initialSnap = Assert.Single(initial.Items);
                Assert.Equal(190.00m, initialSnap.Price);
                Assert.Equal(new DateTimeOffset(2026, 12, 18, 10, 59, 55, TimeSpan.Zero), initialSnap.CollectedAtUtc);
            }

            AlertAndWebhookIngestionService ingestion = new(
                platformRepo,
                ecomRepo,
                new NoopRuntimeControlGateway(),
                webhookSecret,
                ecommerceEnabled: true);

            (string EventId, decimal Price, string CollectedAtIso, decimal ExpectedPrice, long ExpectedInbox)[] sequence =
            [
                ("evt-inproc-1", 150.00m, "2026-12-18T11:00:00.400Z", 150.00m, 1L),
                ("evt-inproc-2", 200.00m, "2026-12-18T11:00:00.200Z", 150.00m, 2L),
                ("evt-inproc-3", 120.00m, "2026-12-18T11:00:01.800Z", 120.00m, 3L),
            ];

            for (int i = 0; i < sequence.Length; i++)
            {
                (string eventId, decimal price, string collectedAtIso, decimal expectedPrice, long expectedInbox) = sequence[i];
                byte[] payload = JsonSerializer.SerializeToUtf8Bytes(new
                {
                    tenantId = "tenant-a",
                    runId = $"run-inproc-{i + 1}",
                    sku = "SKU-TIME",
                    title = "InProc Timestamp Item",
                    category = "outdoor",
                    price,
                    currency = "USD",
                    inStock = true,
                    specSha256 = $"ts-sha-{i + 1}",
                    collectedAtUtc = collectedAtIso,
                });
                string ts = (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + i).ToString(CultureInfo.InvariantCulture);
                string sig = $"sha256={ComputeHmacHex(webhookSecret, ts, eventId, payload)}";
                WebhookIngestionResult res = await ingestion.IngestSignedWebhookAsync(
                    eventId,
                    "ecommerce.product.collected",
                    ts,
                    sig,
                    payload,
                    ct);
                Assert.True(res.Accepted);
                Assert.False(res.Deduplicated);

                PagedPlatformResult<EcommerceProductSnapshot> stepQueried = await ecomRepo.QueryProductsAsync(
                    new ProductQueryFilter("tenant-a", null, "SKU-TIME", null, null, null, 1, 10),
                    ct);
                EcommerceProductSnapshot stepSnap = Assert.Single(stepQueried.Items);
                Assert.Equal(expectedPrice, stepSnap.Price);

                await using NpgsqlConnection verifyPg = new(pgConn);
                await verifyPg.OpenAsync(ct);
                Assert.Equal(expectedInbox, await ExecuteScalarInt64Async(verifyPg, "SELECT COUNT(*) FROM platform.webhook_inbox;", ct));
            }

            await using (NpgsqlConnection finalPg = new(pgConn))
            {
                await finalPg.OpenAsync(ct);
                await using NpgsqlCommand rawTsCmd = new(
                    "SELECT collectedatutc::text FROM ecommerce.product_snapshot WHERE snapshotid = 'tenant-a::SKU-TIME';",
                    finalPg);
                string? storedText = await rawTsCmd.ExecuteScalarAsync(ct) as string;
                Assert.Equal("2026-12-18 11:00:01.8", storedText);
            }

            PagedPlatformResult<EcommerceProductSnapshot> finalQueried = await ecomRepo.QueryProductsAsync(
                new ProductQueryFilter("tenant-a", null, "SKU-TIME", null, null, null, 1, 10),
                ct);
            EcommerceProductSnapshot finalSnap = Assert.Single(finalQueried.Items);
            Assert.Equal(120.00m, finalSnap.Price);
            Assert.Equal(new DateTimeOffset(2026, 12, 18, 11, 0, 1, 800, TimeSpan.Zero), finalSnap.CollectedAtUtc);
            Assert.Equal("2026-12-18T11:00:01.8000000+00:00", finalSnap.CollectedAtUtc.ToString("O", CultureInfo.InvariantCulture));
        }
        finally
        {
            await DropEphemeralPgDatabaseAsync(dbName);
        }
    }

    [Fact]
    public async Task PG16_PreExisting_TargetOnly_Table_Validates_Precision_And_Normalizes_Timestamptz()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string badDbName = $"maguire_wp11_tgtonly_bad_{Guid.NewGuid():N}";
        string badConn = await CreateEphemeralPgDatabaseAsync(badDbName, ct);
        string tzDbName = $"maguire_wp11_tgtonly_tz_{Guid.NewGuid():N}";
        string tzConn = await CreateEphemeralPgDatabaseAsync(tzDbName, ct);

        try
        {
            // 1. Pre-existing ecommerce.product_snapshot with TIMESTAMP(0) and NO public table -> fail closed!
            await using (NpgsqlConnection pg = new(badConn))
            {
                await pg.OpenAsync(ct);
                await using NpgsqlCommand cmd = new("""
                    CREATE SCHEMA IF NOT EXISTS ecommerce;
                    CREATE TABLE ecommerce.product_snapshot (
                        snapshotid VARCHAR(256) PRIMARY KEY,
                        tenantid VARCHAR(128) NOT NULL,
                        sku VARCHAR(128) NOT NULL,
                        title VARCHAR(512) NOT NULL,
                        category VARCHAR(128) NOT NULL,
                        price NUMERIC(18, 4) NOT NULL,
                        currency VARCHAR(16) NOT NULL,
                        instock BOOLEAN NOT NULL,
                        specassetsha256 VARCHAR(128) NOT NULL,
                        lastrunid VARCHAR(128) NOT NULL,
                        lasteventid VARCHAR(128) NOT NULL,
                        revision BIGINT NOT NULL,
                        collectedatutc TIMESTAMP(0) NOT NULL,
                        updatedatutc TIMESTAMP(0) NOT NULL
                    );
                    """, pg);
                await cmd.ExecuteNonQueryAsync(ct);
            }

            using (SqlSugarPlatformDbContext badDb = new(new PlatformDatabaseOptions
            {
                Provider = PlatformDbProvider.PostgreSql,
                ConnectionString = badConn,
                EcommerceEnabled = true,
            }))
            {
                InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    badDb.EnsureInitializedAsync(ct));
                Assert.Contains("datetime precision", ex.Message, StringComparison.OrdinalIgnoreCase);
            }

            // 2. Pre-existing ecommerce.product_snapshot with TIMESTAMPTZ (precision 6) under Asia/Shanghai and NO public table
            //    -> converted in-transaction to timestamp(6) without time zone holding exact UTC wall-clock!
            await using (NpgsqlConnection pg = new(tzConn))
            {
                await pg.OpenAsync(ct);
                await using (NpgsqlCommand tzCmd = new($"ALTER DATABASE \"{tzDbName}\" SET TimeZone TO 'Asia/Shanghai';", pg))
                {
                    await tzCmd.ExecuteNonQueryAsync(ct);
                }

                await using NpgsqlCommand cmd = new("""
                    CREATE SCHEMA IF NOT EXISTS ecommerce;
                    CREATE TABLE ecommerce.product_snapshot (
                        snapshotid VARCHAR(256) PRIMARY KEY,
                        tenantid VARCHAR(128) NOT NULL,
                        sku VARCHAR(128) NOT NULL,
                        title VARCHAR(512) NOT NULL,
                        category VARCHAR(128) NOT NULL,
                        price NUMERIC(18, 4) NOT NULL,
                        currency VARCHAR(16) NOT NULL,
                        instock BOOLEAN NOT NULL,
                        specassetsha256 VARCHAR(128) NOT NULL,
                        lastrunid VARCHAR(128) NOT NULL,
                        lasteventid VARCHAR(128) NOT NULL,
                        revision BIGINT NOT NULL,
                        collectedatutc TIMESTAMPTZ NOT NULL,
                        updatedatutc TIMESTAMPTZ NOT NULL
                    );

                    INSERT INTO ecommerce.product_snapshot (
                        snapshotid, tenantid, sku, title, category, price, currency,
                        instock, specassetsha256, lastrunid, lasteventid, revision, collectedatutc, updatedatutc
                    ) VALUES (
                        'tenant-a::SKU-TIME', 'tenant-a', 'SKU-TIME', 'TargetOnly TZ Item', 'outdoor',
                        190.00, 'USD', TRUE, 'ts-sha-0', 'run-ts-0', 'evt-time-0', 1, TIMESTAMPTZ '2026-12-18 10:59:55+00', TIMESTAMPTZ '2026-12-18 10:59:55+00'
                    );
                    """, pg);
                await cmd.ExecuteNonQueryAsync(ct);
            }

            using (SqlSugarPlatformDbContext tzDb = new(new PlatformDatabaseOptions
            {
                Provider = PlatformDbProvider.PostgreSql,
                ConnectionString = tzConn,
                EcommerceEnabled = true,
            }))
            {
                await tzDb.EnsureInitializedAsync(ct);
                await VerifyMigratedProductSnapshotTimestampColumnsAsync(tzConn, ct);

                SqlSugarEcommerceResultRepository ecomRepo = new(tzDb);
                PagedPlatformResult<EcommerceProductSnapshot> queried = await ecomRepo.QueryProductsAsync(
                    new ProductQueryFilter("tenant-a", null, "SKU-TIME", null, null, null, 1, 10),
                    ct);
                EcommerceProductSnapshot snap = Assert.Single(queried.Items);
                Assert.Equal(new DateTimeOffset(2026, 12, 18, 10, 59, 55, TimeSpan.Zero), snap.CollectedAtUtc);
            }
        }
        finally
        {
            await DropEphemeralPgDatabaseAsync(badDbName);
            await DropEphemeralPgDatabaseAsync(tzDbName);
        }
    }

    private static async Task VerifyMigratedProductSnapshotTimestampColumnsAsync(string pgConn, CancellationToken ct)
    {
        await using NpgsqlConnection verifyPg = new(pgConn);
        await verifyPg.OpenAsync(ct);
        Assert.Null(await new NpgsqlCommand("SELECT to_regclass('public.ecommerce_product_snapshot')::text;", verifyPg).ExecuteScalarAsync(ct) as string);

        await using NpgsqlCommand colCmd = new("""
            SELECT column_name, data_type, datetime_precision
            FROM information_schema.columns
            WHERE table_schema = 'ecommerce'
              AND table_name = 'product_snapshot'
              AND column_name IN ('collectedatutc', 'updatedatutc')
            ORDER BY column_name;
            """, verifyPg);
        await using NpgsqlDataReader reader = await colCmd.ExecuteReaderAsync(ct);
        int seen = 0;
        while (await reader.ReadAsync(ct))
        {
            seen++;
            Assert.Equal("timestamp without time zone", reader.GetString(1));
            Assert.Equal(6, reader.GetInt32(2));
        }

        Assert.Equal(2, seen);
    }

    private static async Task AssertProductSnapshotAnd3StepWebhookMatrixAsync(
        HttpClient client,
        string pgConn,
        string webhookSecret,
        CancellationToken ct)
    {
        JsonElement initialProducts = await GetJsonAsync(client, "/api/platform/v1/ecommerce/products?sku=SKU-TIME&pageSize=20", ct);
        JsonElement initialItems = initialProducts.GetProperty("items");
        Assert.Equal(1, initialItems.GetArrayLength());
        Assert.Equal(190.00m, initialItems[0].GetProperty("price").GetDecimal());
        DateTimeOffset initialCollectedAt = DateTimeOffset.Parse(
            initialItems[0].GetProperty("collectedAtUtc").GetString()!,
            CultureInfo.InvariantCulture);
        Assert.Equal(new DateTimeOffset(2026, 12, 18, 10, 59, 55, TimeSpan.Zero), initialCollectedAt);

        (string EventId, decimal Price, string CollectedAtIso, decimal ExpectedSnapshotPrice, long ExpectedInboxCount)[] sequence =
        [
            ("evt-time-1", 150.00m, "2026-12-18T11:00:00.400Z", 150.00m, 1L),
            ("evt-time-2", 200.00m, "2026-12-18T11:00:00.200Z", 150.00m, 2L),
            ("evt-time-3", 120.00m, "2026-12-18T11:00:01.800Z", 120.00m, 3L),
        ];

        for (int i = 0; i < sequence.Length; i++)
        {
            (string eventId, decimal price, string collectedAtIso, decimal expectedPrice, long expectedInbox) = sequence[i];
            byte[] payload = JsonSerializer.SerializeToUtf8Bytes(new
            {
                tenantId = "tenant-a",
                runId = $"run-ts-{i + 1}",
                sku = "SKU-TIME",
                title = "Timestamp Matrix Item",
                category = "outdoor",
                price,
                currency = "USD",
                inStock = true,
                specSha256 = $"ts-sha-{i + 1}",
                collectedAtUtc = collectedAtIso,
            });
            string ts = (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + i).ToString(CultureInfo.InvariantCulture);
            string sig = $"sha256={ComputeHmacHex(webhookSecret, ts, eventId, payload)}";
            using HttpResponseMessage webhookResp = await SendSignedWebhookAsync(
                client,
                eventId,
                "ecommerce.product.collected",
                ts,
                sig,
                payload,
                ct);
            Assert.Equal(HttpStatusCode.OK, webhookResp.StatusCode);

            await using NpgsqlConnection pg = new(pgConn);
            await pg.OpenAsync(ct);
            Assert.Equal(expectedInbox, await ExecuteScalarInt64Async(pg, "SELECT COUNT(*) FROM platform.webhook_inbox;", ct));

            await using NpgsqlCommand priceCmd = new(
                "SELECT price FROM ecommerce.product_snapshot WHERE snapshotid = 'tenant-a::SKU-TIME';",
                pg);
            decimal dbPrice = Convert.ToDecimal(await priceCmd.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture);
            Assert.Equal(expectedPrice, dbPrice);

            JsonElement stepProducts = await GetJsonAsync(client, "/api/platform/v1/ecommerce/products?sku=SKU-TIME&pageSize=20", ct);
            JsonElement stepItem = Assert.Single(stepProducts.GetProperty("items").EnumerateArray());
            Assert.Equal(expectedPrice, stepItem.GetProperty("price").GetDecimal());
        }
    }

    private static byte[] PadUtf8JsonWithTrailingSpaces(string json, int targetByteLength)
    {
        byte[] prefix = Encoding.UTF8.GetBytes(json);
        if (prefix.Length > targetByteLength)
        {
            throw new ArgumentOutOfRangeException(nameof(targetByteLength), $"Prefix length {prefix.Length} exceeds target {targetByteLength}.");
        }

        byte[] result = new byte[targetByteLength];
        Buffer.BlockCopy(prefix, 0, result, 0, prefix.Length);
        result.AsSpan(prefix.Length).Fill((byte)' ');
        return result;
    }

    private sealed class ChunkedByteArrayContent(byte[] data) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context) =>
            stream.WriteAsync(data, 0, data.Length);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private static async Task SeedLegacyAndTargetProductSnapshotPairAsync(
        string pgConn,
        bool includeTargetInitialRow,
        CancellationToken ct)
    {
        await using NpgsqlConnection pg = new(pgConn);
        await pg.OpenAsync(ct);
        await using NpgsqlCommand cmd = new("""
            CREATE SCHEMA IF NOT EXISTS ecommerce;
            CREATE TABLE ecommerce.product_snapshot (
                snapshotid VARCHAR(256) PRIMARY KEY,
                tenantid VARCHAR(128) NOT NULL,
                sku VARCHAR(128) NOT NULL,
                title VARCHAR(512) NOT NULL,
                category VARCHAR(128) NOT NULL,
                price NUMERIC(18, 4) NOT NULL,
                currency VARCHAR(16) NOT NULL,
                instock BOOLEAN NOT NULL,
                specassetsha256 VARCHAR(128) NOT NULL,
                lastrunid VARCHAR(128) NOT NULL,
                lasteventid VARCHAR(128) NOT NULL,
                revision BIGINT NOT NULL,
                collectedatutc TIMESTAMP NOT NULL,
                updatedatutc TIMESTAMP NOT NULL
            );

            CREATE TABLE public.ecommerce_product_snapshot (
                snapshotid VARCHAR(256) PRIMARY KEY,
                tenantid VARCHAR(128) NOT NULL,
                sku VARCHAR(128) NOT NULL,
                title VARCHAR(512) NOT NULL,
                category VARCHAR(128) NOT NULL,
                price NUMERIC(18, 4) NOT NULL,
                currency VARCHAR(16) NOT NULL,
                instock BOOLEAN NOT NULL,
                specassetsha256 VARCHAR(128) NOT NULL,
                lastrunid VARCHAR(128) NOT NULL,
                lasteventid VARCHAR(128) NOT NULL,
                revision BIGINT NOT NULL,
                collectedatutc TIMESTAMP NOT NULL,
                updatedatutc TIMESTAMP NOT NULL
            );

            INSERT INTO public.ecommerce_product_snapshot (
                snapshotid, tenantid, sku, title, category, price, currency,
                instock, specassetsha256, lastrunid, lasteventid, revision, collectedatutc, updatedatutc
            ) VALUES (
                'tenant-a::SKU-LEGACY', 'tenant-a', 'SKU-LEGACY', 'Legacy Item', 'outdoor',
                299.00, 'USD', TRUE, 'legacy-sha', 'run-legacy', 'evt-legacy', 1, '2026-12-18T10:00:00Z', '2026-12-18T10:00:00Z'
            );
            """, pg);
        await cmd.ExecuteNonQueryAsync(ct);

        if (includeTargetInitialRow)
        {
            await using NpgsqlCommand seedTarget = new("""
                INSERT INTO ecommerce.product_snapshot (
                    snapshotid, tenantid, sku, title, category, price, currency,
                    instock, specassetsha256, lastrunid, lasteventid, revision, collectedatutc, updatedatutc
                ) VALUES (
                    'tenant-a::SKU-LEGACY', 'tenant-a', 'SKU-LEGACY', 'Legacy Item', 'outdoor',
                    299.00, 'USD', TRUE, 'legacy-sha', 'run-legacy', 'evt-legacy', 1, '2026-12-18T10:00:00Z', '2026-12-18T10:00:00Z'
                );
                """, pg);
            await seedTarget.ExecuteNonQueryAsync(ct);
        }
    }

    private static async Task<bool> WaitForAccessExclusiveLockWaitAsync(
        string pgConn,
        string schemaName,
        string tableName,
        CancellationToken ct)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(10);
        await using NpgsqlConnection obsConn = new(pgConn);
        await obsConn.OpenAsync(ct);

        while (DateTimeOffset.UtcNow < deadline)
        {
            long waitingCount = await ExecuteScalarInt64Async(
                obsConn,
                """
                SELECT COUNT(*)
                FROM pg_locks l
                JOIN pg_class c ON c.oid = l.relation
                JOIN pg_namespace n ON n.oid = c.relnamespace
                WHERE n.nspname = @schema
                  AND c.relname = @table
                  AND l.mode = 'AccessExclusiveLock'
                  AND NOT l.granted;
                """,
                ct,
                ("schema", schemaName),
                ("table", tableName));
            if (waitingCount > 0)
            {
                return true;
            }

            await Task.Delay(25, ct);
        }

        return false;
    }
}
