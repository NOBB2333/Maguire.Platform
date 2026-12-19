using System.Globalization;
using System.IO.Compression;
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
using Maguire.Platform.Infrastructure.Runtime;
using Maguire.Platform.Infrastructure.Security;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Maguire.Platform.Tests;

public sealed class PlatformUnitTests
{
    [Fact]
    public void Rbac_Role_Permission_Matrix_Enforces_Least_Privilege()
    {
        IReadOnlySet<string> analystPerms = PlatformRolePermissions.GetPermissions(PlatformRole.BusinessAnalyst);
        Assert.Contains(PlatformPermission.ResultsRead, analystPerms);
        Assert.Contains(PlatformPermission.ResultsExport, analystPerms);
        Assert.DoesNotContain(PlatformPermission.SpidersDeploy, analystPerms);
        Assert.DoesNotContain(PlatformPermission.DataSourcesWrite, analystPerms);
        Assert.DoesNotContain(PlatformPermission.RunsControl, analystPerms);
        Assert.DoesNotContain(PlatformPermission.TasksReplay, analystPerms);
        Assert.DoesNotContain(PlatformPermission.UsersManage, analystPerms);

        IReadOnlySet<string> operatorPerms = PlatformRolePermissions.GetPermissions(PlatformRole.TenantOperator);
        Assert.Contains(PlatformPermission.SpidersDeploy, operatorPerms);
        Assert.Contains(PlatformPermission.RunsControl, operatorPerms);
        Assert.Contains(PlatformPermission.TasksReplay, operatorPerms);
        Assert.DoesNotContain(PlatformPermission.UsersManage, operatorPerms);

        IReadOnlySet<string> adminPerms = PlatformRolePermissions.GetPermissions(PlatformRole.PlatformAdmin);
        Assert.Equal(PlatformPermission.All.Count, adminPerms.Count);
    }

    [Fact]
    public void Pbkdf2_And_Hmac_Token_Service_Reject_Tampering_And_Expiry()
    {
        Pbkdf2PasswordHasher hasher = new();
        (string hash, string salt) = hasher.HashPassword("StrongP@ssword!2026");
        Assert.True(hasher.VerifyPassword("StrongP@ssword!2026", hash, salt));
        Assert.False(hasher.VerifyPassword("WrongPassword", hash, salt));

        HmacBearerTokenService tokens = new(new PlatformAuthOptions
        {
            SigningSecret = "unit-test-signing-secret-at-least-32-chars",
        });

        PlatformPrincipal principal = new(
            "usr-1",
            "op-a",
            PlatformRole.TenantOperator,
            "tenant-a",
            PlatformRolePermissions.GetPermissions(PlatformRole.TenantOperator),
            "Operator A Display");

        IssuedTokenResult issued = tokens.IssueToken(principal, TimeSpan.FromMinutes(15));
        Assert.Equal("Operator A Display", issued.User.DisplayName);
        Assert.True(tokens.TryValidateToken(issued.AccessToken, out PlatformPrincipal? parsed));
        Assert.NotNull(parsed);
        Assert.Equal("tenant-a", parsed!.TenantId);
        Assert.Equal("Operator A Display", parsed.DisplayName);
        Assert.False(parsed.CanAccessTenant("tenant-b"));

        // Tampered token rejected
        string tampered = issued.AccessToken[..^1] + (issued.AccessToken[^1] == 'A' ? 'B' : 'A');
        Assert.False(tokens.TryValidateToken(tampered, out _));

        // Expired token rejected
        IssuedTokenResult expired = tokens.IssueToken(principal, TimeSpan.FromSeconds(-10));
        Assert.False(tokens.TryValidateToken(expired.AccessToken, out _));
    }

    [Fact]
    public async Task SqlSugar_Sqlite_Webhook_Ingestion_Tracks_Price_History_Alerts_And_Exports()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string tempDir = Path.Combine(Path.GetTempPath(), $"maguire_plat_unit_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            string connStr = $"Data Source={Path.Combine(tempDir, "platform.db")};Mode=ReadWriteCreate;Cache=Shared";
            using SqlSugarPlatformDbContext db = new(new PlatformDatabaseOptions
            {
                Provider = PlatformDbProvider.Sqlite,
                ConnectionString = connStr,
                EcommerceEnabled = true,
            });
            SqlSugarPlatformRepository platformRepo = new(db);
            SqlSugarEcommerceResultRepository ecomRepo = new(db);
            await platformRepo.EnsureInitializedAsync(ct);

            const string webhookSecret = "unit-webhook-secret-key";
            AlertAndWebhookIngestionService ingestion = new(
                platformRepo,
                ecomRepo,
                new NoopGateway(),
                webhookSecret,
                ecommerceEnabled: true);

            PlatformPrincipal opPrincipal = new(
                "usr-op",
                "op-a",
                PlatformRole.TenantOperator,
                "tenant-a",
                PlatformRolePermissions.GetPermissions(PlatformRole.TenantOperator));

            await ingestion.CreateAlertRuleAsync(
                opPrincipal,
                new CreateAlertRuleRequest("rule-drop-10", "tenant-a", "Price Drop >= 10%", AlertMetricKind.PriceDropPercent, 10m),
                ct);

            // 1. Invalid signature rejected with 401
            byte[] payload1 = JsonSerializer.SerializeToUtf8Bytes(new
            {
                tenantId = "tenant-a",
                runId = "1001",
                sku = "SKU-UNIT-1",
                title = "Titanium Rod",
                category = "gear",
                price = 200.00m,
                currency = "USD",
                inStock = true,
                specSha256 = "abc123",
                collectedAtUtc = DateTimeOffset.UtcNow,
            });

            long baseTsMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            await Assert.ThrowsAsync<PlatformUnauthorizedException>(() =>
                ingestion.IngestSignedWebhookAsync("1", "ecommerce.product.collected", baseTsMs.ToString(CultureInfo.InvariantCulture), "sha256=deadbeef", payload1, ct));

            // 2. Valid signature ingests product & records initial price history
            string ts1 = (baseTsMs + 1).ToString(CultureInfo.InvariantCulture);
            string sig1 = $"sha256={ComputeWebhookSig(webhookSecret, ts1, "5001", payload1)}";
            WebhookIngestionResult r1 = await ingestion.IngestSignedWebhookAsync("5001", "ecommerce.product.collected", ts1, sig1, payload1, ct);
            Assert.True(r1.Accepted);
            Assert.False(r1.Deduplicated);
            Assert.Equal("SKU-UNIT-1", r1.Sku);

            // 3. Duplicate delivery (same EventId) is idempotently deduplicated
            WebhookIngestionResult rDup = await ingestion.IngestSignedWebhookAsync("5001", "ecommerce.product.collected", ts1, sig1, payload1, ct);
            Assert.True(rDup.Accepted);
            Assert.True(rDup.Deduplicated);

            // 4. Price drop by 25% triggers EcommercePriceHistory + AlertIncident
            byte[] payload2 = JsonSerializer.SerializeToUtf8Bytes(new
            {
                tenantId = "tenant-a",
                runId = "1002",
                sku = "SKU-UNIT-1",
                title = "Titanium Rod",
                category = "gear",
                price = 150.00m,
                currency = "USD",
                inStock = true,
                specSha256 = "abc123",
                collectedAtUtc = DateTimeOffset.UtcNow,
            });
            string ts2 = (baseTsMs + 2).ToString(CultureInfo.InvariantCulture);
            string sig2 = $"sha256={ComputeWebhookSig(webhookSecret, ts2, "5002", payload2)}";
            WebhookIngestionResult r2 = await ingestion.IngestSignedWebhookAsync("5002", "ecommerce.product.collected", ts2, sig2, payload2, ct);
            Assert.Equal(1, r2.IncidentsCreated);

            BusinessResultQueryAndExportService querySvc = new(platformRepo, ecomRepo);
            IReadOnlyList<EcommercePriceHistory> history = await querySvc.ListPriceHistoryAsync(opPrincipal, "tenant-a", "SKU-UNIT-1", ct);
            Assert.Equal(2, history.Count);
            Assert.Equal(150.00m, history[0].NewPrice);
            Assert.Equal(200.00m, history[0].PreviousPrice);

            // 5. Export CSV & NDJSON + verify audit log
            using MemoryStream csvMs = new();
            long csvCount = await querySvc.ExportProductsToStreamAsync(opPrincipal, "tenant-a", null, "csv", csvMs, ct);
            Assert.Equal(1, csvCount);
            string csvText = Encoding.UTF8.GetString(csvMs.ToArray());
            Assert.Contains("SKU-UNIT-1", csvText, StringComparison.Ordinal);
            Assert.Contains("150.00", csvText, StringComparison.Ordinal);

            IReadOnlyList<OperationAuditEntry> audits = await querySvc.ListAuditLogsAsync(opPrincipal, "tenant-a", 20, ct);
            Assert.Contains(audits, static a => a.Action == "ecommerce.export");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Sqlite_FaultInjected_Webhook_Rolls_Back_Inbox_And_Recovers_On_Redelivery_And_Preserves_Monotonic_Snapshot()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string tempDir = Path.Combine(Path.GetTempPath(), $"maguire_plat_fault_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            string dbPath = Path.Combine(tempDir, "platform.db");
            string connStr = $"Data Source={dbPath};Mode=ReadWriteCreate;Cache=Shared";
            using SqlSugarPlatformDbContext db = new(new PlatformDatabaseOptions
            {
                Provider = PlatformDbProvider.Sqlite,
                ConnectionString = connStr,
                EcommerceEnabled = true,
            });
            SqlSugarPlatformRepository platformRepo = new(db);
            SqlSugarEcommerceResultRepository ecomRepo = new(db);
            await platformRepo.EnsureInitializedAsync(ct);

            const string webhookSecret = "unit-fault-webhook-secret";
            AlertAndWebhookIngestionService ingestion = new(platformRepo, ecomRepo, new NoopGateway(), webhookSecret, ecommerceEnabled: true);
            BusinessResultQueryAndExportService querySvc = new(platformRepo, ecomRepo);

            PlatformPrincipal opA = new(
                "usr-op-a",
                "op-a",
                PlatformRole.TenantOperator,
                "tenant-a",
                PlatformRolePermissions.GetPermissions(PlatformRole.TenantOperator));

            await ingestion.CreateAlertRuleAsync(
                opA,
                new CreateAlertRuleRequest("rule-drop", "tenant-a", "Drop >= 10%", AlertMetricKind.PriceDropPercent, 10m),
                ct);

            // Inject temporary BEFORE INSERT failure trigger on ecommerce_product_snapshot
            await using (SqliteConnection sqlConn = new(connStr))
            {
                await sqlConn.OpenAsync(ct);
                await using SqliteCommand trigCmd = sqlConn.CreateCommand();
                trigCmd.CommandText = """
                    CREATE TRIGGER trg_fail_snapshot_insert
                    BEFORE INSERT ON ecommerce_product_snapshot
                    BEGIN
                        SELECT RAISE(ABORT, 'injected snapshot failure');
                    END;
                    """;
                await trigCmd.ExecuteNonQueryAsync(ct);
            }

            DateTimeOffset t2 = new(2026, 12, 18, 10, 0, 0, TimeSpan.Zero);
            byte[] payload1 = JsonSerializer.SerializeToUtf8Bytes(new
            {
                tenantId = "tenant-a",
                runId = "2001",
                sku = "SKU-FAULT-1",
                title = "Fault Item",
                category = "gear",
                price = 200.00m,
                currency = "USD",
                inStock = true,
                specSha256 = "sha-1",
                collectedAtUtc = t2,
            });
            long faultBaseTsMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            string ts1 = (faultBaseTsMs + 100).ToString(CultureInfo.InvariantCulture);
            string sig1 = $"sha256={ComputeWebhookSig(webhookSecret, ts1, "evt-fault-1", payload1)}";

            await Assert.ThrowsAnyAsync<Exception>(() =>
                ingestion.IngestSignedWebhookAsync("evt-fault-1", "ecommerce.product.collected", ts1, sig1, payload1, ct));

            // Both inbox AND product snapshot MUST be 0 (rolled back atomically!)
            await using (SqliteConnection sqlConn = new(connStr))
            {
                await sqlConn.OpenAsync(ct);
                long inboxCount = await ExecuteScalarCountAsync(sqlConn, "SELECT COUNT(*) FROM platform_webhook_inbox;", ct);
                long productCount = await ExecuteScalarCountAsync(sqlConn, "SELECT COUNT(*) FROM ecommerce_product_snapshot;", ct);
                Assert.Equal(0, inboxCount);
                Assert.Equal(0, productCount);

                await using SqliteCommand dropCmd = sqlConn.CreateCommand();
                dropCmd.CommandText = "DROP TRIGGER trg_fail_snapshot_insert;";
                await dropCmd.ExecuteNonQueryAsync(ct);
            }

            // Redeliver exact same EventId + HMAC signature -> succeeds and is NOT deduplicated
            WebhookIngestionResult retryRes = await ingestion.IngestSignedWebhookAsync("evt-fault-1", "ecommerce.product.collected", ts1, sig1, payload1, ct);
            Assert.True(retryRes.Accepted);
            Assert.False(retryRes.Deduplicated);

            await using (SqliteConnection sqlConn = new(connStr))
            {
                await sqlConn.OpenAsync(ct);
                Assert.Equal(1, await ExecuteScalarCountAsync(sqlConn, "SELECT COUNT(*) FROM platform_webhook_inbox;", ct));
                Assert.Equal(1, await ExecuteScalarCountAsync(sqlConn, "SELECT COUNT(*) FROM ecommerce_product_snapshot;", ct));
            }

            // 3rd delivery -> idempotently deduplicated
            WebhookIngestionResult thirdRes = await ingestion.IngestSignedWebhookAsync("evt-fault-1", "ecommerce.product.collected", ts1, sig1, payload1, ct);
            Assert.True(thirdRes.Accepted);
            Assert.True(thirdRes.Deduplicated);

            // Out-of-order test: 200@10:00 -> 150@10:05 -> late 200@09:55 (different EventId)
            DateTimeOffset t3 = new(2026, 12, 18, 10, 5, 0, TimeSpan.Zero);
            byte[] payloadNewer = JsonSerializer.SerializeToUtf8Bytes(new
            {
                tenantId = "tenant-a",
                runId = "2002",
                sku = "SKU-FAULT-1",
                title = "Fault Item",
                category = "gear",
                price = 150.00m,
                currency = "USD",
                inStock = true,
                specSha256 = "sha-2",
                collectedAtUtc = t3,
            });
            string ts2 = (faultBaseTsMs + 200).ToString(CultureInfo.InvariantCulture);
            string sig2 = $"sha256={ComputeWebhookSig(webhookSecret, ts2, "evt-newer", payloadNewer)}";
            WebhookIngestionResult newerRes = await ingestion.IngestSignedWebhookAsync("evt-newer", "ecommerce.product.collected", ts2, sig2, payloadNewer, ct);
            Assert.Equal(1, newerRes.IncidentsCreated);

            DateTimeOffset t1 = new(2026, 12, 18, 9, 55, 0, TimeSpan.Zero);
            byte[] payloadOlder = JsonSerializer.SerializeToUtf8Bytes(new
            {
                tenantId = "tenant-a",
                runId = "2000",
                sku = "SKU-FAULT-1",
                title = "Fault Item (Old)",
                category = "gear",
                price = 200.00m,
                currency = "USD",
                inStock = true,
                specSha256 = "sha-0",
                collectedAtUtc = t1,
            });
            string ts3 = (faultBaseTsMs + 300).ToString(CultureInfo.InvariantCulture);
            string sig3 = $"sha256={ComputeWebhookSig(webhookSecret, ts3, "evt-late-older", payloadOlder)}";
            WebhookIngestionResult olderRes = await ingestion.IngestSignedWebhookAsync("evt-late-older", "ecommerce.product.collected", ts3, sig3, payloadOlder, ct);
            Assert.True(olderRes.Accepted);
            Assert.False(olderRes.Deduplicated);
            Assert.Equal(0, olderRes.IncidentsCreated);

            // Snapshot & CSV export MUST still reflect 150.00, while price history has all 3 records
            PagedPlatformResult<EcommerceProductSnapshot> products = await querySvc.QueryProductsAsync(
                opA, "tenant-a", category: null, sku: null, minPrice: null, maxPrice: null, inStock: null, page: 1, pageSize: 20, ct: ct);
            Assert.Single(products.Items);
            Assert.Equal(150.00m, products.Items[0].Price);

            using MemoryStream csvMs = new();
            await querySvc.ExportProductsToStreamAsync(opA, "tenant-a", null, "csv", csvMs, ct);
            string csv = Encoding.UTF8.GetString(csvMs.ToArray());
            Assert.Contains("150.00", csv, StringComparison.Ordinal);
            Assert.DoesNotContain("200.00", csv, StringComparison.Ordinal);

            IReadOnlyList<EcommercePriceHistory> history = await querySvc.ListPriceHistoryAsync(opA, "tenant-a", "SKU-FAULT-1", ct);
            Assert.Equal(3, history.Count);

            // P0-4 regression on SQLite: validly signed ecommerce.product.collected with newer collectedAtUtc
            // and MISSING 'price' (plus negative/string price, missing collectedAtUtc, missing inStock, empty currency)
            // MUST be rejected BEFORE inbox/snapshot/alert mutation!
            DateTimeOffset t4 = new(2026, 12, 18, 10, 10, 0, TimeSpan.Zero);
            byte[] missingPricePayload = JsonSerializer.SerializeToUtf8Bytes(new
            {
                tenantId = "tenant-a",
                runId = "2003",
                sku = "SKU-FAULT-1",
                title = "Fault Item (Missing Price)",
                category = "gear",
                currency = "USD",
                inStock = true,
                specSha256 = "sha-missing-price",
                collectedAtUtc = t4,
            });
            string tsMissingPrice = (faultBaseTsMs + 350).ToString(CultureInfo.InvariantCulture);
            string sigMissingPrice = $"sha256={ComputeWebhookSig(webhookSecret, tsMissingPrice, "evt-missing-price", missingPricePayload)}";
            await Assert.ThrowsAsync<PlatformValidationException>(() =>
                ingestion.IngestSignedWebhookAsync("evt-missing-price", "ecommerce.product.collected", tsMissingPrice, sigMissingPrice, missingPricePayload, ct));

            byte[] negativePricePayload = JsonSerializer.SerializeToUtf8Bytes(new
            {
                tenantId = "tenant-a",
                sku = "SKU-FAULT-1",
                price = -5.00m,
                currency = "USD",
                inStock = true,
                collectedAtUtc = t4,
            });
            string sigNegPrice = $"sha256={ComputeWebhookSig(webhookSecret, tsMissingPrice, "evt-neg-price", negativePricePayload)}";
            await Assert.ThrowsAsync<PlatformValidationException>(() =>
                ingestion.IngestSignedWebhookAsync("evt-neg-price", "ecommerce.product.collected", tsMissingPrice, sigNegPrice, negativePricePayload, ct));

            byte[] stringPricePayload = JsonSerializer.SerializeToUtf8Bytes(new
            {
                tenantId = "tenant-a",
                sku = "SKU-FAULT-1",
                price = "100.00",
                currency = "USD",
                inStock = true,
                collectedAtUtc = t4,
            });
            string sigStrPrice = $"sha256={ComputeWebhookSig(webhookSecret, tsMissingPrice, "evt-str-price", stringPricePayload)}";
            await Assert.ThrowsAsync<PlatformValidationException>(() =>
                ingestion.IngestSignedWebhookAsync("evt-str-price", "ecommerce.product.collected", tsMissingPrice, sigStrPrice, stringPricePayload, ct));

            byte[] missingTimestampPayload = JsonSerializer.SerializeToUtf8Bytes(new
            {
                tenantId = "tenant-a",
                sku = "SKU-FAULT-1",
                price = 120.00m,
                currency = "USD",
                inStock = true,
            });
            string sigNoTs = $"sha256={ComputeWebhookSig(webhookSecret, tsMissingPrice, "evt-no-ts", missingTimestampPayload)}";
            await Assert.ThrowsAsync<PlatformValidationException>(() =>
                ingestion.IngestSignedWebhookAsync("evt-no-ts", "ecommerce.product.collected", tsMissingPrice, sigNoTs, missingTimestampPayload, ct));

            byte[] missingInStockPayload = JsonSerializer.SerializeToUtf8Bytes(new
            {
                tenantId = "tenant-a",
                sku = "SKU-FAULT-1",
                price = 120.00m,
                currency = "USD",
                collectedAtUtc = t4,
            });
            string sigNoStock = $"sha256={ComputeWebhookSig(webhookSecret, tsMissingPrice, "evt-no-stock", missingInStockPayload)}";
            await Assert.ThrowsAsync<PlatformValidationException>(() =>
                ingestion.IngestSignedWebhookAsync("evt-no-stock", "ecommerce.product.collected", tsMissingPrice, sigNoStock, missingInStockPayload, ct));

            // P0-4 / P1 strict RFC 3339 timestamp regression on SQLite:
            // non-ISO or timezone-less collectedAtUtc with a lower price (50.00 < 150.00) MUST throw
            // PlatformValidationException BEFORE inbox/snapshot/price_history/alert_incident mutation!
            string[] badTimestamps =
            [
                "12/18/2026 10:05:00",
                "2026/12/18 10:05:00",
                "2026-12-18 10:05:00",
                "2026-12-18T10:05:00",
            ];
            for (int i = 0; i < badTimestamps.Length; i++)
            {
                string badTs = badTimestamps[i];
                byte[] badTsPayload = JsonSerializer.SerializeToUtf8Bytes(new
                {
                    tenantId = "tenant-a",
                    runId = $"2003-{i}",
                    sku = "SKU-FAULT-1",
                    title = "Fault Item (Bad Timestamp)",
                    category = "gear",
                    price = 50.00m,
                    currency = "USD",
                    inStock = true,
                    specSha256 = "sha-bad-ts",
                    collectedAtUtc = badTs,
                });
                string sigBadTs = $"sha256={ComputeWebhookSig(webhookSecret, tsMissingPrice, $"evt-bad-ts-{i}", badTsPayload)}";
                await Assert.ThrowsAsync<PlatformValidationException>(() =>
                    ingestion.IngestSignedWebhookAsync($"evt-bad-ts-{i}", "ecommerce.product.collected", tsMissingPrice, sigBadTs, badTsPayload, ct));
            }

            await using (SqliteConnection sqlConn = new(connStr))
            {
                await sqlConn.OpenAsync(ct);
                Assert.Equal(3L, await ExecuteScalarCountAsync(sqlConn, "SELECT COUNT(*) FROM platform_webhook_inbox;", ct));
                Assert.Equal(1L, await ExecuteScalarCountAsync(sqlConn, "SELECT COUNT(*) FROM platform_alert_incident;", ct));
                Assert.Equal(3L, await ExecuteScalarCountAsync(sqlConn, "SELECT COUNT(*) FROM ecommerce_price_history WHERE sku = 'SKU-FAULT-1';", ct));
                Assert.Equal(0L, await ExecuteScalarCountAsync(sqlConn, "SELECT COUNT(*) FROM ecommerce_product_snapshot WHERE price = 0 OR price = 50;", ct));
            }

            PagedPlatformResult<EcommerceProductSnapshot> productsAfterInvalid = await querySvc.QueryProductsAsync(
                opA, "tenant-a", category: null, sku: "SKU-FAULT-1", minPrice: null, maxPrice: null, inStock: null, page: 1, pageSize: 20, ct: ct);
            Assert.Single(productsAfterInvalid.Items);
            Assert.Equal(150.00m, productsAfterInvalid.Items[0].Price);

            // Explicit numeric 0.00 and explicit non-Z RFC 3339 offset (+08:00) ARE valid and normalize to UTC
            byte[] explicitZeroPayload = JsonSerializer.SerializeToUtf8Bytes(new
            {
                tenantId = "tenant-a",
                runId = "2004",
                sku = "SKU-FREE-0",
                title = "Promo Free Item",
                category = "gear",
                price = 0.00m,
                currency = "USD",
                inStock = true,
                specSha256 = "sha-free",
                collectedAtUtc = "2026-12-18T18:10:00+08:00",
            });
            string sigFree = $"sha256={ComputeWebhookSig(webhookSecret, tsMissingPrice, "evt-free-zero", explicitZeroPayload)}";
            WebhookIngestionResult freeRes = await ingestion.IngestSignedWebhookAsync("evt-free-zero", "ecommerce.product.collected", tsMissingPrice, sigFree, explicitZeroPayload, ct);
            Assert.True(freeRes.Accepted);
            Assert.False(freeRes.Deduplicated);

            // Missing tenantId (without Run binding) must fail validation, NEVER fall back to tenant-a
            byte[] missingTenantPayload = JsonSerializer.SerializeToUtf8Bytes(new { sku = "SKU-NO-TENANT", price = 10m });
            string ts4 = (faultBaseTsMs + 400).ToString(CultureInfo.InvariantCulture);
            string sig4 = $"sha256={ComputeWebhookSig(webhookSecret, ts4, "evt-no-tenant", missingTenantPayload)}";
            await Assert.ThrowsAsync<PlatformValidationException>(() =>
                ingestion.IngestSignedWebhookAsync("evt-no-tenant", "ecommerce.product.collected", ts4, sig4, missingTenantPayload, ct));

            // Conflicting tenantId vs ManagedRunBinding must throw PlatformForbiddenException
            await platformRepo.UpsertRunBindingAsync(new ManagedRunBinding(
                "3001", "tenant-a", "ecommerce", "ecommerce-catalog", "1.0.0", null, "Running", true, "op-a", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow), ct);
            byte[] conflictPayload = JsonSerializer.SerializeToUtf8Bytes(new { tenantId = "tenant-b", runId = "3001", sku = "SKU-CONFLICT", price = 10m });
            string ts5 = (faultBaseTsMs + 500).ToString(CultureInfo.InvariantCulture);
            string sig5 = $"sha256={ComputeWebhookSig(webhookSecret, ts5, "evt-conflict", conflictPayload)}";
            await Assert.ThrowsAsync<PlatformForbiddenException>(() =>
                ingestion.IngestSignedWebhookAsync("evt-conflict", "ecommerce.product.collected", ts5, sig5, conflictPayload, ct));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task RunAndPlanService_Enforces_Plan_Ownership_EmptyAttempts_Replay_Rejection_Domain_Scope_And_Secret_Resolution()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string tempDir = Path.Combine(Path.GetTempPath(), $"maguire_plat_auth_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            string connStr = $"Data Source={Path.Combine(tempDir, "platform.db")};Mode=ReadWriteCreate;Cache=Shared";
            using SqlSugarPlatformDbContext db = new(new PlatformDatabaseOptions
            {
                Provider = PlatformDbProvider.Sqlite,
                ConnectionString = connStr,
                EcommerceEnabled = true,
            });
            SqlSugarPlatformRepository platformRepo = new(db);
            await platformRepo.EnsureInitializedAsync(ct);

            AesGcmDataSourceSecretService secretSvc = new("unit-token-signing-secret-at-least-32-chars");
            StubRuntimeGateway gateway = new();
            DataSourceGovernanceService dsSvc = new(platformRepo, gateway, secretSvc);
            RunAndPlanManagementService runPlanSvc = new(platformRepo, gateway, secretSvc);

            PlatformPrincipal opA = new("u-a", "op-a", PlatformRole.TenantOperator, "tenant-a", PlatformRolePermissions.GetPermissions(PlatformRole.TenantOperator));
            PlatformPrincipal opB = new("u-b", "op-b", PlatformRole.TenantOperator, "tenant-b", PlatformRolePermissions.GetPermissions(PlatformRole.TenantOperator));

            AuthorizedDataSource savedDs = await dsSvc.RegisterOrUpdateDataSourceAsync(opA, new RegisterDataSourceRequest(
                "ds-a",
                "tenant-a",
                "Source A",
                ["allowed.example.com"],
                4,
                50,
                "unit auth note",
                SecretRef: "config:ds-a",
                SigningSecret: "super-secret-value-123"), ct);

            // Secret is protected, NEVER returned in AuthorizedDataSource
            Assert.True(savedDs.HasSigningSecret);
            string serializedDs = JsonSerializer.Serialize(savedDs);
            Assert.DoesNotContain("super-secret-value-123", serializedDs, StringComparison.Ordinal);

            // 0. Reject env: secretRef in DataSource registration
            await Assert.ThrowsAsync<PlatformValidationException>(() => dsSvc.RegisterOrUpdateDataSourceAsync(opA, new RegisterDataSourceRequest(
                "ds-bad-ref",
                "tenant-a",
                "Bad Ref",
                ["allowed.example.com"],
                2,
                10,
                "unit auth note",
                SecretRef: "env:PATH",
                SigningSecret: "unused"), ct));

            // 1. Unauthorized domain rejected with Forbidden
            await Assert.ThrowsAsync<PlatformForbiddenException>(() => runPlanSvc.LaunchRunAsync(opA, new LaunchRunRequest(
                "ecommerce-catalog",
                TenantId: "tenant-a",
                DataSourceId: "ds-a",
                Tasks: [new RuntimeTaskSubmissionDto("Operation", "catalog.crawl", Input: JsonSerializer.SerializeToElement(new { baseUri = "https://evil.example.org", category = "books" }))]), ct));

            // 1b. Missing DataSourceId and raw signingSecret in input rejected with PlatformValidationException
            await Assert.ThrowsAsync<PlatformValidationException>(() => runPlanSvc.LaunchRunAsync(opA, new LaunchRunRequest(
                "ecommerce-catalog",
                TenantId: "tenant-a",
                DataSourceId: null,
                Tasks: [new RuntimeTaskSubmissionDto("Operation", "catalog.crawl", Input: JsonSerializer.SerializeToElement(new { baseUri = "https://allowed.example.com/shop", category = "books" }))]), ct));

            await Assert.ThrowsAsync<PlatformValidationException>(() => runPlanSvc.LaunchRunAsync(opA, new LaunchRunRequest(
                "ecommerce-catalog",
                TenantId: "tenant-a",
                DataSourceId: "ds-a",
                Tasks: [new RuntimeTaskSubmissionDto("Operation", "catalog.crawl", Input: JsonSerializer.SerializeToElement(new { baseUri = "https://allowed.example.com/shop", category = "books", signingSecret = "raw-leak" }))]), ct));

            await Assert.ThrowsAsync<PlatformValidationException>(() => runPlanSvc.CreatePlanAsync(opA, new CreateRuntimePlanRequest(
                "plan-bad-no-ds",
                "ecommerce-catalog",
                DataSourceId: null,
                CronExpression: "0 * * * *",
                TargetOperation: "catalog.crawl",
                Input: JsonSerializer.SerializeToElement(new { baseUri = "https://allowed.example.com", category = "gear" })), ct));

            await Assert.ThrowsAsync<PlatformValidationException>(() => runPlanSvc.CreatePlanAsync(opA, new CreateRuntimePlanRequest(
                "plan-bad-secret",
                "ecommerce-catalog",
                DataSourceId: "ds-a",
                CronExpression: "0 * * * *",
                TargetOperation: "catalog.crawl",
                Input: JsonSerializer.SerializeToElement(new { baseUri = "https://allowed.example.com", category = "gear", signingSecret = "raw-leak" })), ct));

            // 2. Authorized domain pushes secret to runtime vault and injects ONLY secretRef (ZERO signingSecret!)
            ManagedRunSummaryDto launchedRun = await runPlanSvc.LaunchRunAsync(opA, new LaunchRunRequest(
                "ecommerce-catalog",
                TenantId: "tenant-a",
                DataSourceId: "ds-a",
                Tasks: [new RuntimeTaskSubmissionDto("Operation", "catalog.crawl", Input: JsonSerializer.SerializeToElement(new { baseUri = "https://allowed.example.com/shop", category = "books" }))]), ct);

            Assert.NotNull(gateway.LastCreatedRunTasks);
            JsonElement launchedInput = gateway.LastCreatedRunTasks![0].Input!.Value;
            Assert.False(launchedInput.TryGetProperty("signingSecret", out _));
            Assert.Equal("config:ds-a", launchedInput.GetProperty("secretRef").GetString());
            Assert.Equal("super-secret-value-123", gateway.StoredSecrets[("tenant-a", "config:ds-a")]);

            // 2b. P1 DataSource <-> secretRef consistency across all 3 entry points (LaunchRun, SubmitTasks, CreatePlan)
            int runsBeforeMismatch = gateway.CreateRunCallCount;
            int submitsBeforeMismatch = gateway.SubmitTasksCallCount;
            int plansBeforeMismatch = gateway.CreatePlanCallCount;
            int vaultPutsBeforeMismatch = gateway.PutSecretCallCount;

            await Assert.ThrowsAsync<PlatformValidationException>(() => runPlanSvc.LaunchRunAsync(opA, new LaunchRunRequest(
                "ecommerce-catalog",
                TenantId: "tenant-a",
                DataSourceId: "ds-a",
                Tasks: [new RuntimeTaskSubmissionDto("Operation", "catalog.crawl", Input: JsonSerializer.SerializeToElement(new { baseUri = "https://allowed.example.com/shop", category = "books", secretRef = "config:audit-missing" }))]), ct));

            await Assert.ThrowsAsync<PlatformValidationException>(() => runPlanSvc.SubmitTasksAsync(opA, launchedRun.Binding.RunId, new SubmitTasksRequest(
                [new RuntimeTaskSubmissionDto("Operation", "catalog.crawl", Input: JsonSerializer.SerializeToElement(new { baseUri = "https://allowed.example.com/shop", category = "books", secretRef = "config:audit-missing" }))],
                Seal: false), ct));

            await Assert.ThrowsAsync<PlatformValidationException>(() => runPlanSvc.CreatePlanAsync(opA, new CreateRuntimePlanRequest(
                "plan-mismatch-ref",
                "ecommerce-catalog",
                DataSourceId: "ds-a",
                CronExpression: "0 * * * *",
                TargetOperation: "catalog.crawl",
                Input: JsonSerializer.SerializeToElement(new { baseUri = "https://allowed.example.com", category = "gear", secretRef = "config:audit-missing" })), ct));

            Assert.Equal(runsBeforeMismatch, gateway.CreateRunCallCount);
            Assert.Equal(submitsBeforeMismatch, gateway.SubmitTasksCallCount);
            Assert.Equal(plansBeforeMismatch, gateway.CreatePlanCallCount);
            Assert.Equal(vaultPutsBeforeMismatch, gateway.PutSecretCallCount);
            Assert.Null(await platformRepo.GetPlanBindingAsync("plan-mismatch-ref", ct));

            // 2c. SubmitTasksAsync with valid matching/omitted secretRef succeeds and enforces bound DataSourceId
            await runPlanSvc.SubmitTasksAsync(opA, launchedRun.Binding.RunId, new SubmitTasksRequest(
                [new RuntimeTaskSubmissionDto("Operation", "catalog.crawl", Input: JsonSerializer.SerializeToElement(new { baseUri = "https://allowed.example.com/shop", category = "tents" }))],
                Seal: false), ct);
            Assert.NotNull(gateway.LastSubmittedRunTasks);
            Assert.Equal("config:ds-a", gateway.LastSubmittedRunTasks![0].Input!.Value.GetProperty("secretRef").GetString());

            await platformRepo.UpsertRunBindingAsync(new ManagedRunBinding(
                "run-unbound-ds", "tenant-a", "ecommerce", "ecommerce-catalog", "1.0.0", null, "Running", false, "op-a", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow), ct);
            await Assert.ThrowsAsync<PlatformValidationException>(() => runPlanSvc.SubmitTasksAsync(opA, "run-unbound-ds", new SubmitTasksRequest(
                [new RuntimeTaskSubmissionDto("Operation", "catalog.crawl", Input: JsonSerializer.SerializeToElement(new { baseUri = "https://allowed.example.com/shop", category = "tents" }))],
                Seal: false), ct));

            // 2d. Unresolvable configured DataSource secretRef fails BEFORE Vault write, Plan, or Run creation
            await dsSvc.RegisterOrUpdateDataSourceAsync(opA, new RegisterDataSourceRequest(
                "ds-unresolvable",
                "tenant-a",
                "Unresolvable Secret Source",
                ["allowed.example.com"],
                2,
                10,
                "unit auth note",
                SecretRef: "config:not-configured-anywhere",
                SigningSecret: null), ct);
            await Assert.ThrowsAsync<PlatformValidationException>(() => runPlanSvc.LaunchRunAsync(opA, new LaunchRunRequest(
                "ecommerce-catalog",
                TenantId: "tenant-a",
                DataSourceId: "ds-unresolvable",
                Tasks: [new RuntimeTaskSubmissionDto("Operation", "catalog.crawl", Input: JsonSerializer.SerializeToElement(new { baseUri = "https://allowed.example.com/shop", category = "books" }))]), ct));
            await Assert.ThrowsAsync<PlatformValidationException>(() => runPlanSvc.CreatePlanAsync(opA, new CreateRuntimePlanRequest(
                "plan-unresolvable",
                "ecommerce-catalog",
                DataSourceId: "ds-unresolvable",
                CronExpression: "0 * * * *",
                TargetOperation: "catalog.crawl",
                Input: JsonSerializer.SerializeToElement(new { baseUri = "https://allowed.example.com", category = "gear" })), ct));

            // 2e. P1 Single authoritative bound DataSourceId enforcement across LaunchRun, SubmitTasks, and CreatePlan
            await dsSvc.RegisterOrUpdateDataSourceAsync(opA, new RegisterDataSourceRequest(
                "ds-b",
                "tenant-a",
                "Source B",
                ["allowed.example.com"],
                4,
                50,
                "unit auth note b",
                SecretRef: "config:ds-b",
                SigningSecret: "super-secret-b-value-456"), ct);
            gateway.StoredSecrets.Remove(("tenant-a", "config:ds-b"));

            int runsBeforeSourceOverride = gateway.CreateRunCallCount;
            int submitsBeforeSourceOverride = gateway.SubmitTasksCallCount;
            int plansBeforeSourceOverride = gateway.CreatePlanCallCount;
            int vaultPutsBeforeSourceOverride = gateway.PutSecretCallCount;

            await Assert.ThrowsAsync<PlatformValidationException>(() => runPlanSvc.LaunchRunAsync(opA, new LaunchRunRequest(
                "ecommerce-catalog",
                TenantId: "tenant-a",
                DataSourceId: "ds-a",
                Tasks: [new RuntimeTaskSubmissionDto("Operation", "catalog.crawl", Input: JsonSerializer.SerializeToElement(new { baseUri = "https://allowed.example.com/shop", category = "books", secretRef = "config:ds-b" }), SourceId: "ds-b")]), ct));

            await Assert.ThrowsAsync<PlatformValidationException>(() => runPlanSvc.LaunchRunAsync(opA, new LaunchRunRequest(
                "ecommerce-catalog",
                TenantId: "tenant-a",
                DataSourceId: "ds-a",
                Tasks: [new RuntimeTaskSubmissionDto("Operation", "catalog.crawl", Input: JsonSerializer.SerializeToElement(new { baseUri = "https://allowed.example.com/shop", category = "books", dataSourceId = "ds-b" }))]), ct));

            await Assert.ThrowsAsync<PlatformValidationException>(() => runPlanSvc.SubmitTasksAsync(opA, launchedRun.Binding.RunId, new SubmitTasksRequest(
                [new RuntimeTaskSubmissionDto("Operation", "catalog.crawl", Input: JsonSerializer.SerializeToElement(new { baseUri = "https://allowed.example.com/shop", category = "tents", secretRef = "config:ds-b" }), SourceId: "ds-b")],
                Seal: false), ct));

            await Assert.ThrowsAsync<PlatformValidationException>(() => runPlanSvc.SubmitTasksAsync(opA, launchedRun.Binding.RunId, new SubmitTasksRequest(
                [new RuntimeTaskSubmissionDto("Operation", "catalog.crawl", Input: JsonSerializer.SerializeToElement(new { baseUri = "https://allowed.example.com/shop", category = "tents", sourceId = "ds-b" }))],
                Seal: false), ct));

            await Assert.ThrowsAsync<PlatformValidationException>(() => runPlanSvc.CreatePlanAsync(opA, new CreateRuntimePlanRequest(
                "plan-override-ds",
                "ecommerce-catalog",
                DataSourceId: "ds-a",
                SourceId: "ds-b",
                CronExpression: "0 * * * *",
                TargetOperation: "catalog.crawl",
                Input: JsonSerializer.SerializeToElement(new { baseUri = "https://allowed.example.com", category = "gear" })), ct));

            await Assert.ThrowsAsync<PlatformValidationException>(() => runPlanSvc.CreatePlanAsync(opA, new CreateRuntimePlanRequest(
                "plan-override-ds-input",
                "ecommerce-catalog",
                DataSourceId: "ds-a",
                CronExpression: "0 * * * *",
                TargetOperation: "catalog.crawl",
                Input: JsonSerializer.SerializeToElement(new { baseUri = "https://allowed.example.com", category = "gear", dataSourceId = "ds-b" })), ct));

            // 2f. Duplicate case-variant keys (e.g. "sourceId" + "SourceId") in task/plan input JSON MUST fail closed
            using (JsonDocument dupCaseDoc = JsonDocument.Parse(
                       "{\"baseUri\":\"https://allowed.example.com/shop\",\"sku\":\"SKU-02\",\"sourceId\":\"ds-a\",\"SourceId\":\"ds-b\"}"))
            {
                JsonElement dupCaseInput = dupCaseDoc.RootElement.Clone();
                await Assert.ThrowsAsync<PlatformValidationException>(() => runPlanSvc.LaunchRunAsync(opA, new LaunchRunRequest(
                    "ecommerce-catalog",
                    TenantId: "tenant-a",
                    DataSourceId: "ds-a",
                    Tasks: [new RuntimeTaskSubmissionDto("Operation", "catalog.crawl", Input: dupCaseInput)]), ct));

                await Assert.ThrowsAsync<PlatformValidationException>(() => runPlanSvc.SubmitTasksAsync(opA, launchedRun.Binding.RunId, new SubmitTasksRequest(
                    [new RuntimeTaskSubmissionDto("Operation", "catalog.crawl", Input: dupCaseInput)],
                    Seal: false), ct));

                await Assert.ThrowsAsync<PlatformValidationException>(() => runPlanSvc.CreatePlanAsync(opA, new CreateRuntimePlanRequest(
                    "plan-dup-case-key",
                    "ecommerce-catalog",
                    DataSourceId: "ds-a",
                    CronExpression: "0 * * * *",
                    TargetOperation: "catalog.crawl",
                    Input: dupCaseInput), ct));
            }

            Assert.Equal(runsBeforeSourceOverride, gateway.CreateRunCallCount);
            Assert.Equal(submitsBeforeSourceOverride, gateway.SubmitTasksCallCount);
            Assert.Equal(plansBeforeSourceOverride, gateway.CreatePlanCallCount);
            Assert.Equal(vaultPutsBeforeSourceOverride, gateway.PutSecretCallCount);
            Assert.False(gateway.StoredSecrets.ContainsKey(("tenant-a", "config:ds-b")));
            Assert.Null(await platformRepo.GetPlanBindingAsync("plan-override-ds", ct));
            Assert.Null(await platformRepo.GetPlanBindingAsync("plan-override-ds-input", ct));

            // 3. Plan ownership isolation (Tenant A creates -> Tenant B cannot read/patch; missing -> 404)
            await runPlanSvc.CreatePlanAsync(opA, new CreateRuntimePlanRequest(
                "plan-a-1",
                "ecommerce-catalog",
                DataSourceId: "ds-a",
                CronExpression: "0 * * * *",
                TargetOperation: "catalog.crawl",
                Input: JsonSerializer.SerializeToElement(new { baseUri = "https://allowed.example.com", category = "gear" })), ct);

            Assert.NotNull(gateway.LastCreatedPlanRequest);
            JsonElement planInput = gateway.LastCreatedPlanRequest!.Input!.Value;
            Assert.False(planInput.TryGetProperty("signingSecret", out _));
            Assert.Equal("config:ds-a", planInput.GetProperty("secretRef").GetString());

            await Assert.ThrowsAsync<PlatformForbiddenException>(() => runPlanSvc.GetPlanAsync(opB, "plan-a-1", ct));
            await Assert.ThrowsAsync<PlatformForbiddenException>(() => runPlanSvc.PatchPlanAsync(opB, "plan-a-1", new PatchRuntimePlanRequest(Enabled: false), ct));
            await Assert.ThrowsAsync<PlatformNotFoundException>(() => runPlanSvc.GetPlanAsync(opA, "plan-nonexistent", ct));

            // 4. Empty attempts replay MUST be rejected (never call gateway.ReplayTaskAsync unauthenticated!)
            await Assert.ThrowsAsync<PlatformNotFoundException>(() => runPlanSvc.ReplayTaskAsync(opB, "99999", new ReplayTaskRequest("sneaky"), ct));
            Assert.Equal(0, gateway.ReplayCallCount);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task SpiderArtifactService_Enforces_Tenant_Ownership_Before_Gateway_And_Blocks_Hijack()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string tempDir = Path.Combine(Path.GetTempPath(), $"maguire_plat_spider_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            string connStr = $"Data Source={Path.Combine(tempDir, "platform.db")};Mode=ReadWriteCreate;Cache=Shared";
            using SqlSugarPlatformDbContext db = new(new PlatformDatabaseOptions
            {
                Provider = PlatformDbProvider.Sqlite,
                ConnectionString = connStr,
                EcommerceEnabled = true,
            });
            SqlSugarPlatformRepository platformRepo = new(db);
            await platformRepo.EnsureInitializedAsync(ct);

            StubRuntimeGateway gateway = new();
            gateway.InstalledSpiders.Add(new RuntimeSpiderVersionDto(
                "pkg-a", "1.0.0", "hash-a1", "1.0.0", ["spider-a"], "Active", true, 1, DateTimeOffset.UtcNow));
            gateway.InstalledSpiders.Add(new RuntimeSpiderVersionDto(
                "pkg-other", "1.0.0", "hash-o1", "1.0.0", ["spider-other"], "Active", true, 1, DateTimeOffset.UtcNow));

            SpiderArtifactService svc = new(platformRepo, gateway);
            PlatformPrincipal opA = new("u-a", "op-a", PlatformRole.TenantOperator, "tenant-a", PlatformRolePermissions.GetPermissions(PlatformRole.TenantOperator));
            PlatformPrincipal opB = new("u-b", "op-b", PlatformRole.TenantOperator, "tenant-b", PlatformRolePermissions.GetPermissions(PlatformRole.TenantOperator));
            PlatformPrincipal analystA = new("u-an", "an-a", PlatformRole.BusinessAnalyst, "tenant-a", PlatformRolePermissions.GetPermissions(PlatformRole.BusinessAnalyst));

            // Tenant A deploys pkg-a@1.0.0
            string pkgA100 = CreateTestSpiderArchive(tempDir, "pkg-a-1.0.0.spider", "pkg-a", "1.0.0", "spider-a");
            string pkgA101 = CreateTestSpiderArchive(tempDir, "pkg-a-1.0.1.spider", "pkg-a", "1.0.1", "spider-a");

            SpiderArtifactRegistration deployed = await svc.DeploySpiderAsync(opA, new DeploySpiderRequest(pkgA100, "tenant-a"), ct);
            Assert.Equal("tenant-a", deployed.TenantId);
            Assert.Equal("pkg-a@1.0.0", deployed.ArtifactId);
            Assert.Equal(1, gateway.InstallCallCount);

            // Tenant B cannot hijack pkg-a (same archive or new version of pkg-a) -> ZERO InstallSpiderAsync calls
            await Assert.ThrowsAsync<PlatformForbiddenException>(() =>
                svc.DeploySpiderAsync(opB, new DeploySpiderRequest(pkgA100, "tenant-b"), ct));
            gateway.NextInstalledPackageId = "pkg-a";
            gateway.NextInstalledVersion = "1.0.1";
            await Assert.ThrowsAsync<PlatformForbiddenException>(() =>
                svc.DeploySpiderAsync(opB, new DeploySpiderRequest(pkgA101, "tenant-b"), ct));
            Assert.Equal(1, gateway.InstallCallCount);

            // Tenant B cannot control Tenant A's spider or non-existent spider -> ZERO calls to runtimeGateway.ControlSpiderVersionAsync
            int ctrlBefore = gateway.ControlSpiderCallCount;
            await Assert.ThrowsAsync<PlatformForbiddenException>(() =>
                svc.ControlSpiderVersionAsync(opB, "pkg-a", "1.0.0", "drain", null, ct));
            await Assert.ThrowsAsync<PlatformForbiddenException>(() =>
                svc.ControlSpiderVersionAsync(opB, "spider-a", "1.0.0", "unload", null, ct));
            await Assert.ThrowsAsync<PlatformNotFoundException>(() =>
                svc.ControlSpiderVersionAsync(opB, "missing-pkg", "1.0.0", "activate", null, ct));
            Assert.Equal(ctrlBefore, gateway.ControlSpiderCallCount);

            // ListSpiders filters to tenant-owned artifacts; BusinessAnalyst gets 403 on read/list
            IReadOnlyList<RuntimeSpiderVersionDto> aSpiders = await svc.ListSpidersAsync(opA, null, ct);
            Assert.Single(aSpiders);
            Assert.Equal("pkg-a", aSpiders[0].PackageId);
            IReadOnlyList<RuntimeSpiderVersionDto> bSpiders = await svc.ListSpidersAsync(opB, null, ct);
            Assert.Empty(bSpiders);

            await Assert.ThrowsAsync<PlatformForbiddenException>(() => svc.ListSpidersAsync(analystA, null, ct));
            await Assert.ThrowsAsync<PlatformForbiddenException>(() => svc.GetSpiderOperationsAsync(analystA, "spider-a", null, ct));
            await Assert.ThrowsAsync<PlatformForbiddenException>(() => svc.GetSpiderOperationsAsync(opB, "spider-a", null, ct));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task AlertAndWebhookIngestionService_Blocks_CrossTenant_Rule_Overwrite_External_Omitted_SecretRef_And_Filters_By_SpiderId_And_ReplayWindow()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string tempDir = Path.Combine(Path.GetTempPath(), $"maguire_plat_alert_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            string connStr = $"Data Source={Path.Combine(tempDir, "platform.db")};Mode=ReadWriteCreate;Cache=Shared";
            using SqlSugarPlatformDbContext db = new(new PlatformDatabaseOptions
            {
                Provider = PlatformDbProvider.Sqlite,
                ConnectionString = connStr,
                EcommerceEnabled = true,
            });
            SqlSugarPlatformRepository platformRepo = new(db);
            SqlSugarEcommerceResultRepository ecomRepo = new(db);
            await platformRepo.EnsureInitializedAsync(ct);

            const string webhookSecret = "unit-webhook-secret-value-123";
            StubRuntimeGateway gateway = new();
            AlertAndWebhookIngestionService ingestion = new(
                platformRepo,
                ecomRepo,
                gateway,
                webhookSecret,
                trustedCallbackUrisProvider: () => [new Uri("http://127.0.0.1:5080/api/platform/v1/webhooks/maguire")],
                ecommerceEnabled: true);

            PlatformPrincipal opA = new("u-a", "op-a", PlatformRole.TenantOperator, "tenant-a", PlatformRolePermissions.GetPermissions(PlatformRole.TenantOperator));
            PlatformPrincipal opB = new("u-b", "op-b", PlatformRole.TenantOperator, "tenant-b", PlatformRolePermissions.GetPermissions(PlatformRole.TenantOperator));
            PlatformPrincipal analystA = new("u-an", "an-a", PlatformRole.BusinessAnalyst, "tenant-a", PlatformRolePermissions.GetPermissions(PlatformRole.BusinessAnalyst));

            // 1. Cross-tenant AlertRule overwrite blocked
            await ingestion.CreateAlertRuleAsync(
                opA,
                new CreateAlertRuleRequest("rule-shared-id", "tenant-a", "Target Spider Drop", AlertMetricKind.PriceDropPercent, 10m, SpiderId: "spider-target"),
                ct);
            await Assert.ThrowsAsync<PlatformForbiddenException>(() => ingestion.CreateAlertRuleAsync(
                opB,
                new CreateAlertRuleRequest("rule-shared-id", "tenant-b", "Hijacked Rule", AlertMetricKind.PriceDropPercent, 1m),
                ct));
            AlertRule? preserved = await platformRepo.GetAlertRuleAsync("rule-shared-id", ct);
            Assert.NotNull(preserved);
            Assert.Equal("tenant-a", preserved!.TenantId);

            // 2. BusinessAnalyst rejected 403 on alert rules & incidents; Tenant B rejected on cross-tenant query
            await Assert.ThrowsAsync<PlatformForbiddenException>(() => ingestion.ListAlertRulesAsync(analystA, null, ct));
            await Assert.ThrowsAsync<PlatformForbiddenException>(() => ingestion.ListAlertIncidentsAsync(analystA, null, 50, ct));
            await Assert.ThrowsAsync<PlatformForbiddenException>(() => ingestion.ListAlertRulesAsync(opB, "tenant-a", ct));

            // 3. External webhook subscription without SecretRef rejected; platform endpoint auto-provisions SecretRef into Vault
            await Assert.ThrowsAsync<PlatformValidationException>(() => ingestion.RegisterSubscriptionAsync(
                opA,
                new CreatePlatformSubscriptionRequest("sub-ext", "tenant-a", "https://external.example.com/hook", null, null),
                ct));

            await ingestion.RegisterSubscriptionAsync(
                opA,
                new CreatePlatformSubscriptionRequest("sub-self", "tenant-a", "http://127.0.0.1:5080/api/platform/v1/webhooks/maguire", null, "ecommerce.product.collected"),
                ct);
            Assert.Equal("platform-webhook-signing", gateway.LastSubscriptionSecretRef);
            Assert.NotEqual(webhookSecret, gateway.LastSubscriptionSecretRef);
            Assert.Equal(webhookSecret, gateway.StoredSecrets[("tenant-a", "platform-webhook-signing")]);

            // 4. Replay window check: valid HMAC with 10-minute-old or far-future or non-integer timestamp -> 401
            byte[] validPayload = JsonSerializer.SerializeToUtf8Bytes(new
            {
                tenantId = "tenant-a",
                runId = "7001",
                spiderId = "spider-target",
                sku = "SKU-SPIDER-1",
                title = "Target Product",
                category = "gear",
                price = 200.00m,
                currency = "USD",
                inStock = true,
                collectedAtUtc = DateTimeOffset.UtcNow,
            });
            string staleTs = DateTimeOffset.UtcNow.AddMinutes(-10).ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
            string staleSig = $"sha256={ComputeWebhookSig(webhookSecret, staleTs, "evt-stale", validPayload)}";
            await Assert.ThrowsAsync<PlatformUnauthorizedException>(() =>
                ingestion.IngestSignedWebhookAsync("evt-stale", "ecommerce.product.collected", staleTs, staleSig, validPayload, ct));

            string futureTs = DateTimeOffset.UtcNow.AddMinutes(10).ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
            string futureSig = $"sha256={ComputeWebhookSig(webhookSecret, futureTs, "evt-future", validPayload)}";
            await Assert.ThrowsAsync<PlatformUnauthorizedException>(() =>
                ingestion.IngestSignedWebhookAsync("evt-future", "ecommerce.product.collected", futureTs, futureSig, validPayload, ct));

            string badTs = "not-a-timestamp";
            string badSig = $"sha256={ComputeWebhookSig(webhookSecret, badTs, "evt-bad-ts", validPayload)}";
            await Assert.ThrowsAsync<PlatformUnauthorizedException>(() =>
                ingestion.IngestSignedWebhookAsync("evt-bad-ts", "ecommerce.product.collected", badTs, badSig, validPayload, ct));

            // 5. AlertRule.SpiderId filtering: drop on spider-other -> 0 incidents; drop on spider-target -> 1 incident
            long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            byte[] otherInit = JsonSerializer.SerializeToUtf8Bytes(new
            {
                tenantId = "tenant-a",
                runId = "7002",
                spiderId = "spider-other",
                sku = "SKU-OTHER-1",
                price = 200.00m,
                currency = "USD",
                inStock = true,
                collectedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-2),
            });
            await ingestion.IngestSignedWebhookAsync("evt-o1", "ecommerce.product.collected", nowMs.ToString(CultureInfo.InvariantCulture), $"sha256={ComputeWebhookSig(webhookSecret, nowMs.ToString(CultureInfo.InvariantCulture), "evt-o1", otherInit)}", otherInit, ct);

            byte[] otherDrop = JsonSerializer.SerializeToUtf8Bytes(new
            {
                tenantId = "tenant-a",
                runId = "7002",
                spiderId = "spider-other",
                sku = "SKU-OTHER-1",
                price = 100.00m,
                currency = "USD",
                inStock = true,
                collectedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-1),
            });
            WebhookIngestionResult otherDropRes = await ingestion.IngestSignedWebhookAsync("evt-o2", "ecommerce.product.collected", nowMs.ToString(CultureInfo.InvariantCulture), $"sha256={ComputeWebhookSig(webhookSecret, nowMs.ToString(CultureInfo.InvariantCulture), "evt-o2", otherDrop)}", otherDrop, ct);
            Assert.Equal(0, otherDropRes.IncidentsCreated);

            await ingestion.IngestSignedWebhookAsync("evt-t1", "ecommerce.product.collected", nowMs.ToString(CultureInfo.InvariantCulture), $"sha256={ComputeWebhookSig(webhookSecret, nowMs.ToString(CultureInfo.InvariantCulture), "evt-t1", validPayload)}", validPayload, ct);
            byte[] targetDrop = JsonSerializer.SerializeToUtf8Bytes(new
            {
                tenantId = "tenant-a",
                runId = "7001",
                spiderId = "spider-target",
                sku = "SKU-SPIDER-1",
                price = 100.00m,
                currency = "USD",
                inStock = true,
                collectedAtUtc = DateTimeOffset.UtcNow.AddSeconds(10),
            });
            WebhookIngestionResult targetDropRes = await ingestion.IngestSignedWebhookAsync("evt-t2", "ecommerce.product.collected", nowMs.ToString(CultureInfo.InvariantCulture), $"sha256={ComputeWebhookSig(webhookSecret, nowMs.ToString(CultureInfo.InvariantCulture), "evt-t2", targetDrop)}", targetDrop, ct);
            Assert.Equal(1, targetDropRes.IncidentsCreated);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task ClusterObservability_And_RunAndPlan_Enforce_Rbac_And_AuthorizationScope_AntiForgery()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string tempDir = Path.Combine(Path.GetTempPath(), $"maguire_plat_rbac_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            string connStr = $"Data Source={Path.Combine(tempDir, "platform.db")};Mode=ReadWriteCreate;Cache=Shared";
            using SqlSugarPlatformDbContext db = new(new PlatformDatabaseOptions
            {
                Provider = PlatformDbProvider.Sqlite,
                ConnectionString = connStr,
                EcommerceEnabled = true,
            });
            SqlSugarPlatformRepository platformRepo = new(db);
            await platformRepo.EnsureInitializedAsync(ct);

            AesGcmDataSourceSecretService secretSvc = new("unit-token-signing-secret-at-least-32-chars");
            StubRuntimeGateway gateway = new();
            DataSourceGovernanceService dsSvc = new(platformRepo, gateway, secretSvc);
            RunAndPlanManagementService runPlanSvc = new(platformRepo, gateway, secretSvc);
            ClusterObservabilityService clusterSvc = new(platformRepo, gateway);

            PlatformPrincipal admin = new("u-adm", "admin", PlatformRole.PlatformAdmin, "tenant-a", PlatformRolePermissions.GetPermissions(PlatformRole.PlatformAdmin));
            PlatformPrincipal opA = new("u-a", "op-a", PlatformRole.TenantOperator, "tenant-a", PlatformRolePermissions.GetPermissions(PlatformRole.TenantOperator));
            PlatformPrincipal analystA = new("u-an", "an-a", PlatformRole.BusinessAnalyst, "tenant-a", PlatformRolePermissions.GetPermissions(PlatformRole.BusinessAnalyst));

            // 1. Cluster observability RBAC
            await Assert.ThrowsAsync<PlatformForbiddenException>(() => clusterSvc.GetOverviewAsync(analystA, ct));
            await Assert.ThrowsAsync<PlatformForbiddenException>(() => clusterSvc.DrainWorkerAsync(analystA, "w-1", ct));
            await Assert.ThrowsAsync<PlatformForbiddenException>(() => clusterSvc.DrainWorkerAsync(opA, "w-1", ct));
            _ = await clusterSvc.GetOverviewAsync(opA, ct);
            _ = await clusterSvc.DrainWorkerAsync(admin, "w-1", ct);

            // 2. DataSource / Run / Plan Read RBAC
            await Assert.ThrowsAsync<PlatformForbiddenException>(() => dsSvc.ListDataSourcesAsync(analystA, null, ct));
            await Assert.ThrowsAsync<PlatformForbiddenException>(() => dsSvc.ListDataSourcesAsync(opA, "tenant-b", ct));
            await Assert.ThrowsAsync<PlatformForbiddenException>(() => runPlanSvc.ListManagedRunsAsync(analystA, null, 20, ct));
            await Assert.ThrowsAsync<PlatformForbiddenException>(() => runPlanSvc.GetRunProgressAsync(analystA, "101", ct));
            await Assert.ThrowsAsync<PlatformForbiddenException>(() => runPlanSvc.GetRunTasksAsync(analystA, "101", null, 20, null, null, ct));
            // P10: BusinessAnalyst (ResultsRead without RunsRead) checks tenant ownership on runId rather than requiring RunsRead.
            await Assert.ThrowsAsync<PlatformNotFoundException>(() => runPlanSvc.GetRunResultsAsync(analystA, "101", null, 20, null, ct));
            await platformRepo.UpsertRunBindingAsync(new ManagedRunBinding(
                "run-tenant-b", "tenant-b", "general", "spider-b", "1.0.0", null, "Succeeded", true, "op-b", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow), ct);
            await Assert.ThrowsAsync<PlatformForbiddenException>(() => runPlanSvc.GetRunResultsAsync(analystA, "run-tenant-b", null, 20, null, ct));
            await Assert.ThrowsAsync<PlatformForbiddenException>(() => runPlanSvc.GetTaskAttemptsAsync(analystA, "101", ct));
            await Assert.ThrowsAsync<PlatformForbiddenException>(() => runPlanSvc.GetPlanAsync(analystA, "plan-1", ct));
            await Assert.ThrowsAsync<PlatformForbiddenException>(async () =>
            {
                await foreach (RuntimeSseEventDto _ in runPlanSvc.StreamRunEventsAsync(analystA, "101", null, true, ct)) { }
            });

            // 3. AuthorizationScope anti-forgery on LaunchRun, SubmitTasks, CreatePlan
            await dsSvc.RegisterOrUpdateDataSourceAsync(opA, new RegisterDataSourceRequest(
                "ds-scope", "tenant-a", "Scope Source", ["allowed.example.com"], 4, 50, "note", SecretRef: "config:ds-scope", SigningSecret: "secret-123"), ct);

            int runsBefore = gateway.CreateRunCallCount;
            int plansBefore = gateway.CreatePlanCallCount;

            await Assert.ThrowsAsync<PlatformForbiddenException>(() => runPlanSvc.LaunchRunAsync(opA, new LaunchRunRequest(
                "ecommerce-catalog",
                TenantId: "tenant-a",
                DataSourceId: "ds-scope",
                Tasks: [new RuntimeTaskSubmissionDto("Operation", "catalog.crawl", AuthorizationScope: "tenant:tenant-b", Input: JsonSerializer.SerializeToElement(new { baseUri = "https://allowed.example.com" }))]), ct));

            await Assert.ThrowsAsync<PlatformForbiddenException>(() => runPlanSvc.CreatePlanAsync(opA, new CreateRuntimePlanRequest(
                "plan-forged-scope",
                "ecommerce-catalog",
                TenantId: "tenant-a",
                DataSourceId: "ds-scope",
                AuthorizationScope: "tenant:tenant-b",
                CronExpression: "0 * * * *",
                TargetOperation: "catalog.crawl",
                Input: JsonSerializer.SerializeToElement(new { baseUri = "https://allowed.example.com" })), ct));

            Assert.Equal(runsBefore, gateway.CreateRunCallCount);
            Assert.Equal(plansBefore, gateway.CreatePlanCallCount);

            // Normalized to tenant:tenant-a when omitted
            ManagedRunSummaryDto okRun = await runPlanSvc.LaunchRunAsync(opA, new LaunchRunRequest(
                "ecommerce-catalog",
                TenantId: "tenant-a",
                DataSourceId: "ds-scope",
                Tasks: [new RuntimeTaskSubmissionDto("Operation", "catalog.crawl", Input: JsonSerializer.SerializeToElement(new { baseUri = "https://allowed.example.com" }))]), ct);
            Assert.Equal("tenant:tenant-a", gateway.LastCreatedRunTasks![0].AuthorizationScope);

            await Assert.ThrowsAsync<PlatformForbiddenException>(() => runPlanSvc.SubmitTasksAsync(opA, okRun.Binding.RunId, new SubmitTasksRequest(
                [new RuntimeTaskSubmissionDto("Operation", "catalog.crawl", AuthorizationScope: "tenant:tenant-b", Input: JsonSerializer.SerializeToElement(new { baseUri = "https://allowed.example.com" }))]), ct));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Sqlite_Concurrency_Unique_Username_Csv_Formula_Escaping_And_Keyset_Export()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string tempDir = Path.Combine(Path.GetTempPath(), $"maguire_plat_csv_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            string connStr = $"Data Source={Path.Combine(tempDir, "platform.db")};Mode=ReadWriteCreate;Cache=Shared";
            using SqlSugarPlatformDbContext db = new(new PlatformDatabaseOptions
            {
                Provider = PlatformDbProvider.Sqlite,
                ConnectionString = connStr,
                EcommerceEnabled = true,
            });
            SqlSugarPlatformRepository platformRepo = new(db);
            SqlSugarEcommerceResultRepository ecomRepo = new(db);
            await platformRepo.EnsureInitializedAsync(ct);

            // 1. Concurrent SQLite writes across repositories succeed cleanly without SQLITE_BUSY
            Task[] writeTasks = Enumerable.Range(0, 16).Select(i => Task.Run(async () =>
            {
                await platformRepo.InsertAuditEntryAsync(new OperationAuditEntry(
                    $"aud-conc-{i}", "tenant-a", "u-1", "op-a", "conc.test", "test", $"res-{i}", "{}", true, DateTimeOffset.UtcNow), ct);
                await ecomRepo.UpsertProductSnapshotAsync(
                    "tenant-a", $"SKU-CONC-{i:D3}", $"Title {i}", "gear", 10m + i, "USD", true, "sha", "run-1", $"evt-{i}", DateTimeOffset.UtcNow, ct);
            }, ct)).ToArray();
            await Task.WhenAll(writeTasks);

            // 2. Concurrent duplicate username creation enforces unique LOWER(username) with PlatformConflictException
            PlatformAuthService authSvc = new(platformRepo, new Pbkdf2PasswordHasher(), new HmacBearerTokenService(new PlatformAuthOptions
            {
                SigningSecret = "unit-test-signing-secret-at-least-32-chars",
            }));
            PlatformPrincipal admin = new("u-adm", "admin", PlatformRole.PlatformAdmin, "tenant-a", PlatformRolePermissions.GetPermissions(PlatformRole.PlatformAdmin));
            await authSvc.CreateUserAsync(admin, new CreateUserRequest("ConcurrentUser", "User One", "Pass#1234", PlatformRole.BusinessAnalyst, "tenant-a"), ct);
            await Assert.ThrowsAsync<PlatformConflictException>(() =>
                authSvc.CreateUserAsync(admin, new CreateUserRequest("concurrentuser", "User Two", "Pass#1234", PlatformRole.BusinessAnalyst, "tenant-a"), ct));

            // 3. Login against unknown user still executes cleanly (timing-safe dummy hash check)
            await Assert.ThrowsAsync<PlatformUnauthorizedException>(() =>
                authSvc.LoginAsync(new LoginRequest("nonexistent-user", "AnyPassword"), ct));

            // 4. CSV Formula Escaping + >200 Keyset Pagination Export (450 distinct SKUs across 3 batches)
            for (int i = 0; i < 434; i++)
            {
                string title = i switch
                {
                    0 => "=CMD|'/C calc'!A0",
                    1 => "+1+1",
                    2 => "-1+1",
                    3 => "@SUM(1,1)",
                    4 => "  =2+2",
                    5 => "\t=3+3",
                    _ => $"Batch Item {i}",
                };
                await ecomRepo.UpsertProductSnapshotAsync(
                    "tenant-a", $"SKU-BATCH-{i:D4}", title, "batch", 25.00m, "USD", true, "sha", "run-2", $"evt-b-{i}", DateTimeOffset.UtcNow.AddSeconds(i), ct);
            }

            BusinessResultQueryAndExportService exportSvc = new(platformRepo, ecomRepo);
            using MemoryStream csvMs = new();
            long exported = await exportSvc.ExportProductsToStreamAsync(admin, "tenant-a", null, "csv", csvMs, ct);
            Assert.Equal(450, exported);

            string csvText = Encoding.UTF8.GetString(csvMs.ToArray());
            string[] lines = csvText.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            Assert.Equal(451, lines.Length); // header + 450 rows
            Assert.Contains("'=CMD|'/C calc'!A0", csvText, StringComparison.Ordinal);
            Assert.Contains("'+1+1", csvText, StringComparison.Ordinal);
            Assert.Contains("'-1+1", csvText, StringComparison.Ordinal);
            Assert.Contains("'@SUM(1,1)", csvText, StringComparison.Ordinal);
            Assert.Contains("'  =2+2", csvText, StringComparison.Ordinal);
            Assert.Contains("'\t=3+3", csvText, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task MaguireSdkRuntimeGateway_Maps_Malformed_Ids_To_ValidationException()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using MaguireSdkRuntimeGateway gateway = new(new MaguireRuntimeConnectionOptions
        {
            BaseAddress = new Uri("http://127.0.0.1:65530", UriKind.Absolute),
            ApiKey = "unused",
        });

        await Assert.ThrowsAsync<PlatformValidationException>(() => gateway.GetRunAsync("abc", ct));
        await Assert.ThrowsAsync<PlatformValidationException>(() => gateway.GetRunProgressAsync("0", ct));
        await Assert.ThrowsAsync<PlatformValidationException>(() => gateway.GetRunTasksAsync("-1", null, 10, null, null, ct));
        await Assert.ThrowsAsync<PlatformValidationException>(() => gateway.GetRunResultsAsync("bad", null, 10, null, ct));
        await Assert.ThrowsAsync<PlatformValidationException>(() => gateway.SubmitRunTasksAsync("abc", [], false, ct));
        await Assert.ThrowsAsync<PlatformValidationException>(() => gateway.ControlRunAsync("abc", "pause", null, null, null, ct));
        await Assert.ThrowsAsync<PlatformValidationException>(() => gateway.GetTaskAttemptsAsync("xyz", ct));
        await Assert.ThrowsAsync<PlatformValidationException>(() => gateway.ReplayTaskAsync("0", "test", ct));
        await Assert.ThrowsAsync<PlatformValidationException>(async () =>
        {
            await foreach (RuntimeSseEventDto _ in gateway.StreamRunEventsAsync("not-a-run-id", null, true, ct)) { }
        });
    }

    [Fact]
    public async Task L8_RuleRace_Sqlite_Concurrent_First_Write_Across_Tenants_Enforces_Single_Winner_And_Audit()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string tempDir = Path.Combine(Path.GetTempPath(), $"maguire_plat_rulerace_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            string dbPath = Path.Combine(tempDir, "platform.db");
            string connStr = $"Data Source={dbPath};Mode=ReadWriteCreate;Cache=Shared";
            using SqlSugarPlatformDbContext db = new(new PlatformDatabaseOptions
            {
                Provider = PlatformDbProvider.Sqlite,
                ConnectionString = connStr,
                EcommerceEnabled = true,
            });
            SqlSugarPlatformRepository platformRepo = new(db);
            SqlSugarEcommerceResultRepository ecomRepo = new(db);
            await platformRepo.EnsureInitializedAsync(ct);

            StubRuntimeGateway gateway = new();
            AlertAndWebhookIngestionService ingestion = new(platformRepo, ecomRepo, gateway, "race-secret");

            PlatformPrincipal opA = new("u-a", "op-a", PlatformRole.TenantOperator, "tenant-a", PlatformRolePermissions.GetPermissions(PlatformRole.TenantOperator));
            PlatformPrincipal opB = new("u-b", "op-b", PlatformRole.TenantOperator, "tenant-b", PlatformRolePermissions.GetPermissions(PlatformRole.TenantOperator));

            Assert.NotNull(db.SqliteWriteGate);
            await db.SqliteWriteGate!.WaitAsync(ct);

            Task<AlertRule> taskA = Task.Run(() => ingestion.CreateAlertRuleAsync(
                opA,
                new CreateAlertRuleRequest("rule-race-1", "tenant-a", "Tenant A Rule", AlertMetricKind.PriceDropPercent, 10m),
                ct), ct);
            Task<AlertRule> taskB = Task.Run(() => ingestion.CreateAlertRuleAsync(
                opB,
                new CreateAlertRuleRequest("rule-race-1", "tenant-b", "Tenant B Rule", AlertMetricKind.PriceDropPercent, 20m),
                ct), ct);

            // Allow both tasks to complete the read pre-check and block at SqliteWriteGate
            await Task.Delay(150, ct);
            db.SqliteWriteGate.Release();

            await Task.WhenAll(
                taskA.ContinueWith(_ => { }, CancellationToken.None),
                taskB.ContinueWith(_ => { }, CancellationToken.None));

            bool aWon = taskA.IsCompletedSuccessfully;
            bool bWon = taskB.IsCompletedSuccessfully;
            Assert.True(aWon ^ bWon, $"Expected strictly 1 winner; aWon={aWon}, bWon={bWon}");

            Task<AlertRule> loserTask = aWon ? taskB : taskA;
            await Assert.ThrowsAsync<PlatformForbiddenException>(() => loserTask);

            string expectedWinnerTenant = aWon ? "tenant-a" : "tenant-b";
            decimal expectedWinnerThreshold = aWon ? 10m : 20m;

            AlertRule? persisted = await platformRepo.GetAlertRuleAsync("rule-race-1", ct);
            Assert.NotNull(persisted);
            Assert.Equal(expectedWinnerTenant, persisted!.TenantId);
            Assert.Equal(expectedWinnerThreshold, persisted.ThresholdValue);

            IReadOnlyList<OperationAuditEntry> allAudits = await platformRepo.ListAuditEntriesAsync(null, 50, ct);
            OperationAuditEntry[] ruleAudits = allAudits
                .Where(a => a.Action == "alert_rule.create" && a.ResourceId == "rule-race-1")
                .ToArray();
            OperationAuditEntry singleAudit = Assert.Single(ruleAudits);
            Assert.Equal(expectedWinnerTenant, singleAudit.TenantId);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task L8_DataSourceRace_Sqlite_Concurrent_First_Write_Across_Tenants_Enforces_Single_Winner_Before_Gateway()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string tempDir = Path.Combine(Path.GetTempPath(), $"maguire_plat_dsrace_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            string connStr = $"Data Source={Path.Combine(tempDir, "platform.db")};Mode=ReadWriteCreate;Cache=Shared";
            using SqlSugarPlatformDbContext db = new(new PlatformDatabaseOptions
            {
                Provider = PlatformDbProvider.Sqlite,
                ConnectionString = connStr,
                EcommerceEnabled = true,
            });
            SqlSugarPlatformRepository platformRepo = new(db);
            await platformRepo.EnsureInitializedAsync(ct);

            AesGcmDataSourceSecretService secretSvc = new("unit-token-signing-secret-at-least-32-chars");
            StubRuntimeGateway gateway = new();
            DataSourceGovernanceService dsSvc = new(platformRepo, gateway, secretSvc);

            PlatformPrincipal opA = new("u-a", "op-a", PlatformRole.TenantOperator, "tenant-a", PlatformRolePermissions.GetPermissions(PlatformRole.TenantOperator));
            PlatformPrincipal opB = new("u-b", "op-b", PlatformRole.TenantOperator, "tenant-b", PlatformRolePermissions.GetPermissions(PlatformRole.TenantOperator));

            await db.SqliteWriteGate!.WaitAsync(ct);
            Task<AuthorizedDataSource> taskA = Task.Run(() => dsSvc.RegisterOrUpdateDataSourceAsync(
                opA,
                new RegisterDataSourceRequest("ds-race-1", "tenant-a", "DS A", ["a.example.com"], 2, 10, "auth-a", SecretRef: "config:ds-race", SigningSecret: "secret-a"),
                ct), ct);
            Task<AuthorizedDataSource> taskB = Task.Run(() => dsSvc.RegisterOrUpdateDataSourceAsync(
                opB,
                new RegisterDataSourceRequest("ds-race-1", "tenant-b", "DS B", ["b.example.com"], 4, 20, "auth-b", SecretRef: "config:ds-race", SigningSecret: "secret-b"),
                ct), ct);

            await Task.Delay(150, ct);
            db.SqliteWriteGate.Release();

            await Task.WhenAll(
                taskA.ContinueWith(_ => { }, CancellationToken.None),
                taskB.ContinueWith(_ => { }, CancellationToken.None));

            bool aWon = taskA.IsCompletedSuccessfully;
            bool bWon = taskB.IsCompletedSuccessfully;
            Assert.True(aWon ^ bWon, $"Expected strictly 1 winner; aWon={aWon}, bWon={bWon}");
            await Assert.ThrowsAsync<PlatformForbiddenException>(() => aWon ? taskB : taskA);

            string expectedWinnerTenant = aWon ? "tenant-a" : "tenant-b";
            Assert.Equal(1, gateway.PutSecretCallCount);
            Assert.True(gateway.StoredSecrets.ContainsKey((expectedWinnerTenant, "config:ds-race")));

            AuthorizedDataSource? persisted = await platformRepo.GetDataSourceAsync("ds-race-1", ct);
            Assert.NotNull(persisted);
            Assert.Equal(expectedWinnerTenant, persisted!.TenantId);

            IReadOnlyList<OperationAuditEntry> allAudits = await platformRepo.ListAuditEntriesAsync(null, 50, ct);
            OperationAuditEntry singleAudit = Assert.Single(allAudits, a => a.Action == "datasource.upsert" && a.ResourceId == "ds-race-1");
            Assert.Equal(expectedWinnerTenant, singleAudit.TenantId);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task L8_PreInstall_SpiderArtifactService_Rejects_Invalid_Packages_CrossTenant_NewVersion_ConcurrentRace_And_Toctou_Mutation()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string tempDir = Path.Combine(Path.GetTempPath(), $"maguire_plat_preinstall_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            string connStr = $"Data Source={Path.Combine(tempDir, "platform.db")};Mode=ReadWriteCreate;Cache=Shared";
            using SqlSugarPlatformDbContext db = new(new PlatformDatabaseOptions
            {
                Provider = PlatformDbProvider.Sqlite,
                ConnectionString = connStr,
                EcommerceEnabled = true,
            });
            SqlSugarPlatformRepository platformRepo = new(db);
            await platformRepo.EnsureInitializedAsync(ct);

            StubRuntimeGateway gateway = new();
            SpiderArtifactService svc = new(platformRepo, gateway);
            PlatformPrincipal opA = new("u-a", "op-a", PlatformRole.TenantOperator, "tenant-a", PlatformRolePermissions.GetPermissions(PlatformRole.TenantOperator));
            PlatformPrincipal opB = new("u-b", "op-b", PlatformRole.TenantOperator, "tenant-b", PlatformRolePermissions.GetPermissions(PlatformRole.TenantOperator));

            // 1. Missing / non-ZIP / missing spider.json / empty packageId -> fail closed with 0 InstallSpiderAsync calls & 0 DB artifacts
            string missingPath = Path.Combine(tempDir, "does-not-exist.spider");
            string corruptZip = Path.Combine(tempDir, "corrupt.spider");
            await File.WriteAllTextAsync(corruptZip, "not-a-zip-archive", ct);
            string noManifestZip = Path.Combine(tempDir, "no-manifest.spider");
            using (ZipArchive za = ZipFile.Open(noManifestZip, ZipArchiveMode.Create))
            {
                ZipArchiveEntry e = za.CreateEntry("readme.txt");
                await using Stream s = e.Open();
                await s.WriteAsync("hello"u8.ToArray(), ct);
            }
            string emptyPkgIdZip = Path.Combine(tempDir, "empty-pkg.spider");
            using (ZipArchive za = ZipFile.Open(emptyPkgIdZip, ZipArchiveMode.Create))
            {
                ZipArchiveEntry e = za.CreateEntry("spider.json");
                await using Stream s = e.Open();
                await s.WriteAsync("{\"packageId\":\"\",\"version\":\"1.0.0\",\"spiders\":[{\"id\":\"s1\"}]}"u8.ToArray(), ct);
            }

            foreach (string badPath in new[] { missingPath, corruptZip, noManifestZip, emptyPkgIdZip })
            {
                await Assert.ThrowsAsync<PlatformValidationException>(() =>
                    svc.DeploySpiderAsync(opA, new DeploySpiderRequest(badPath, "tenant-a"), ct));
            }
            Assert.Equal(0, gateway.InstallCallCount);
            Assert.Empty(await platformRepo.ListSpiderArtifactsAsync(null, ct));

            // 2. Tenant A deploys pkg-a@1.0.0; Tenant B attempts pkg-a@1.0.1 -> PlatformForbiddenException BEFORE InstallSpiderAsync
            string pkgA100 = CreateTestSpiderArchive(tempDir, "pkg-a-1.0.0.spider", "pkg-a", "1.0.0", "spider-a");
            string pkgA101 = CreateTestSpiderArchive(tempDir, "pkg-a-1.0.1.spider", "pkg-a", "1.0.1", "spider-a");
            gateway.NextInstalledPackageId = "pkg-a";
            gateway.NextInstalledVersion = "1.0.0";
            await svc.DeploySpiderAsync(opA, new DeploySpiderRequest(pkgA100, "tenant-a"), ct);
            Assert.Equal(1, gateway.InstallCallCount);

            gateway.NextInstalledPackageId = "pkg-a";
            gateway.NextInstalledVersion = "1.0.1";
            await Assert.ThrowsAsync<PlatformForbiddenException>(() =>
                svc.DeploySpiderAsync(opB, new DeploySpiderRequest(pkgA101, "tenant-b"), ct));
            Assert.Equal(1, gateway.InstallCallCount);
            Assert.Single(await platformRepo.ListSpiderArtifactsAsync(null, ct));

            // 3. Concurrent first deployment of pkg-race@1.0.0 by tenant-a and tenant-b -> strictly 1 reserves & calls InstallSpiderAsync
            string pkgRace = CreateTestSpiderArchive(tempDir, "pkg-race-1.0.0.spider", "pkg-race", "1.0.0", "spider-race");
            gateway.NextInstalledPackageId = "pkg-race";
            gateway.NextInstalledVersion = "1.0.0";
            int installsBeforeRace = gateway.InstallCallCount;

            await db.SqliteWriteGate!.WaitAsync(ct);
            Task<SpiderArtifactRegistration> raceA = Task.Run(() =>
                svc.DeploySpiderAsync(opA, new DeploySpiderRequest(pkgRace, "tenant-a"), ct), ct);
            Task<SpiderArtifactRegistration> raceB = Task.Run(() =>
                svc.DeploySpiderAsync(opB, new DeploySpiderRequest(pkgRace, "tenant-b"), ct), ct);

            await Task.Delay(150, ct);
            db.SqliteWriteGate.Release();

            await Task.WhenAll(
                raceA.ContinueWith(_ => { }, CancellationToken.None),
                raceB.ContinueWith(_ => { }, CancellationToken.None));

            bool raceAWon = raceA.IsCompletedSuccessfully;
            bool raceBWon = raceB.IsCompletedSuccessfully;
            Assert.True(raceAWon ^ raceBWon, $"Expected strictly 1 deploy winner; a={raceAWon}, b={raceBWon}");
            await Assert.ThrowsAsync<PlatformForbiddenException>(() => raceAWon ? raceB : raceA);
            Assert.Equal(installsBeforeRace + 1, gateway.InstallCallCount);

            // 4. TOCTOU protection: mutating original sourcePath during InstallSpiderAsync does NOT affect the frozen staging archive!
            string pkgToctou = CreateTestSpiderArchive(tempDir, "pkg-toctou-1.0.0.spider", "pkg-toctou", "1.0.0", "spider-toctou");
            gateway.NextInstalledPackageId = "pkg-toctou";
            gateway.NextInstalledVersion = "1.0.0";
            string? capturedManifestInInstalledArchive = null;
            gateway.OnInstallSpider = installedPath =>
            {
                Assert.NotEqual(Path.GetFullPath(pkgToctou), Path.GetFullPath(installedPath));
                File.WriteAllText(pkgToctou, "TAMPERED_AFTER_PRECHECK");
                using ZipArchive z = ZipFile.OpenRead(installedPath);
                using StreamReader sr = new(z.GetEntry("spider.json")!.Open());
                capturedManifestInInstalledArchive = sr.ReadToEnd();
            };

            SpiderArtifactRegistration toctouReg = await svc.DeploySpiderAsync(opA, new DeploySpiderRequest(pkgToctou, "tenant-a"), ct);
            Assert.Equal("pkg-toctou@1.0.0", toctouReg.ArtifactId);
            Assert.NotNull(capturedManifestInInstalledArchive);
            Assert.Contains("\"pkg-toctou\"", capturedManifestInInstalledArchive, StringComparison.Ordinal);

            // 5. Rollback pending reservation when InstallSpiderAsync fails on a brand-new package
            string pkgFail = CreateTestSpiderArchive(tempDir, "pkg-fail-1.0.0.spider", "pkg-fail", "1.0.0", "spider-fail");
            gateway.OnInstallSpider = _ => throw new PlatformValidationException("Simulated host install failure");
            await Assert.ThrowsAsync<PlatformValidationException>(() =>
                svc.DeploySpiderAsync(opA, new DeploySpiderRequest(pkgFail, "tenant-a"), ct));
            Assert.DoesNotContain(
                await platformRepo.ListSpiderArtifactsAsync(null, ct),
                r => r.PackageId == "pkg-fail");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task L8_Destination_Webhook_Subscription_Enforces_Exact_Trusted_Callback_Uri_And_Reserved_SecretRef()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string tempDir = Path.Combine(Path.GetTempPath(), $"maguire_plat_dest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            string connStr = $"Data Source={Path.Combine(tempDir, "platform.db")};Mode=ReadWriteCreate;Cache=Shared";
            using SqlSugarPlatformDbContext db = new(new PlatformDatabaseOptions
            {
                Provider = PlatformDbProvider.Sqlite,
                ConnectionString = connStr,
                EcommerceEnabled = true,
            });
            SqlSugarPlatformRepository platformRepo = new(db);
            SqlSugarEcommerceResultRepository ecomRepo = new(db);
            await platformRepo.EnsureInitializedAsync(ct);

            PlatformPrincipal opA = new("u-a", "op-a", PlatformRole.TenantOperator, "tenant-a", PlatformRolePermissions.GetPermissions(PlatformRole.TenantOperator));

            // 1. Default constructor (no trusted callback URI configured) -> fail closed with 0 Vault & 0 Subscription calls
            StubRuntimeGateway defaultGw = new();
            AlertAndWebhookIngestionService unconfiguredSvc = new(platformRepo, ecomRepo, defaultGw, "webhook-secret");
            await Assert.ThrowsAsync<PlatformValidationException>(() => unconfiguredSvc.RegisterSubscriptionAsync(
                opA,
                new CreatePlatformSubscriptionRequest("sub-unconf", "tenant-a", "https://other.invalid/api/platform/v1/webhooks/maguire", null, null),
                ct));
            Assert.Equal(0, defaultGw.PutSecretCallCount);
            Assert.Equal(0, defaultGw.CreateSubscriptionCallCount);

            // 2. Configured trusted URI: reject foreign host, path prefix spoof, port mismatch, query string, and reserved SecretRefs
            StubRuntimeGateway gw = new();
            AlertAndWebhookIngestionService configuredSvc = new(
                platformRepo,
                ecomRepo,
                gw,
                "webhook-secret",
                trustedCallbackUrisProvider: () => [new Uri("http://127.0.0.1:5080/api/platform/v1/webhooks/maguire")]);

            string[] badSelfDestinations =
            [
                "https://other.invalid/api/platform/v1/webhooks/maguire",
                "http://127.0.0.1:5080/evil/api/platform/v1/webhooks/maguire",
                "http://127.0.0.1:5081/api/platform/v1/webhooks/maguire",
                "https://127.0.0.1:5080/api/platform/v1/webhooks/maguire",
                "http://127.0.0.1:5080/api/platform/v1/webhooks/maguire?bypass=1",
            ];
            foreach (string dest in badSelfDestinations)
            {
                await Assert.ThrowsAsync<PlatformValidationException>(() => configuredSvc.RegisterSubscriptionAsync(
                    opA,
                    new CreatePlatformSubscriptionRequest("sub-bad", "tenant-a", dest, null, null),
                    ct));
            }

            foreach (string reservedRef in new[] { "platform-webhook-signing", "PLATFORM-WEBHOOK-SIGNING", "platform-webhook-other", "platform:internal" })
            {
                await Assert.ThrowsAsync<PlatformValidationException>(() => configuredSvc.RegisterSubscriptionAsync(
                    opA,
                    new CreatePlatformSubscriptionRequest("sub-reserved", "tenant-a", "https://other.invalid/hook", reservedRef, null),
                    ct));
            }

            await Assert.ThrowsAsync<PlatformValidationException>(() => configuredSvc.RegisterSubscriptionAsync(
                opA,
                new CreatePlatformSubscriptionRequest("sub-reserved-prefix", "tenant-a", "http://127.0.0.1:5080/api/platform/v1/webhooks/maguire", "platform:other", null),
                ct));

            Assert.Equal(0, gw.PutSecretCallCount);
            Assert.Equal(0, gw.CreateSubscriptionCallCount);

            // 3. Exact trusted callback URI succeeds (1 Vault write + 1 subscription)
            await configuredSvc.RegisterSubscriptionAsync(
                opA,
                new CreatePlatformSubscriptionRequest("sub-ok", "tenant-a", "http://127.0.0.1:5080/api/platform/v1/webhooks/maguire", null, "ecommerce.product.collected"),
                ct);
            Assert.Equal(1, gw.PutSecretCallCount);
            Assert.Equal(1, gw.CreateSubscriptionCallCount);
            Assert.Equal("platform-webhook-signing", gw.LastSubscriptionSecretRef);

            // 4. External URI with explicit non-reserved SecretRef succeeds without touching Vault
            await configuredSvc.RegisterSubscriptionAsync(
                opA,
                new CreatePlatformSubscriptionRequest("sub-ext-ok", "tenant-a", "https://external.example.com/hook", "custom-ext-secret", null),
                ct);
            Assert.Equal(1, gw.PutSecretCallCount);
            Assert.Equal(2, gw.CreateSubscriptionCallCount);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private static string CreateTestSpiderArchive(string dir, string fileName, string packageId, string version, string spiderId)
    {
        string archivePath = Path.Combine(dir, fileName);
        if (File.Exists(archivePath))
        {
            File.Delete(archivePath);
        }

        string manifestJson = JsonSerializer.Serialize(new
        {
            manifestVersion = 1,
            packageId,
            version,
            sdkVersion = "1.0.0",
            runtime = "managed",
            entryAssembly = "Test.Spider.dll",
            entryType = "Test.GeneratedEntry",
            spiders = new[]
            {
                new { id = spiderId, operations = new[] { "op.run" } },
            },
        });

        using ZipArchive archive = ZipFile.Open(archivePath, ZipArchiveMode.Create);
        ZipArchiveEntry entry = archive.CreateEntry("spider.json");
        using Stream s = entry.Open();
        byte[] bytes = Encoding.UTF8.GetBytes(manifestJson);
        s.Write(bytes, 0, bytes.Length);
        return archivePath;
    }

    private static async Task<long> ExecuteScalarCountAsync(SqliteConnection conn, string sql, CancellationToken ct)
    {
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        object? val = await cmd.ExecuteScalarAsync(ct);
        return Convert.ToInt64(val, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static string ComputeWebhookSig(string secret, string ts, string eventId, byte[] body)
    {
        byte[] key = Encoding.UTF8.GetBytes(secret);
        byte[] prefix = Encoding.UTF8.GetBytes($"{ts}.{eventId}.");
        using IncrementalHash hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, key);
        hmac.AppendData(prefix);
        hmac.AppendData(body);
        Span<byte> mac = stackalloc byte[32];
        hmac.GetHashAndReset(mac);
        return Convert.ToHexStringLower(mac);
    }

    private sealed class StubRuntimeGateway : IRuntimeControlGateway
    {
        public IReadOnlyList<RuntimeTaskSubmissionDto>? LastCreatedRunTasks { get; private set; }
        public IReadOnlyList<RuntimeTaskSubmissionDto>? LastSubmittedRunTasks { get; private set; }
        public CreateRuntimePlanRequest? LastCreatedPlanRequest { get; private set; }
        public string? LastSubscriptionSecretRef { get; private set; }
        public List<RuntimeSpiderVersionDto> InstalledSpiders { get; } = [];
        public string NextInstalledPackageId { get; set; } = "pkg-a";
        public string NextInstalledVersion { get; set; } = "1.0.0";
        public Dictionary<(string TenantId, string SecretRef), string> StoredSecrets { get; } = new();
        public int CreateRunCallCount { get; private set; }
        public int SubmitTasksCallCount { get; private set; }
        public int CreatePlanCallCount { get; private set; }
        public int PutSecretCallCount { get; private set; }
        public int ReplayCallCount { get; private set; }
        public int ControlSpiderCallCount { get; private set; }
        public int InstallCallCount { get; private set; }
        public int CreateSubscriptionCallCount { get; private set; }
        public string? LastInstalledSourcePath { get; private set; }
        public Action<string>? OnInstallSpider { get; set; }

        public Task<RuntimeResourcePolicyDto> UpsertResourcePolicyAsync(string scope, string scopeId, int maxConcurrency, double? maxRequestsPerSecond, long? maxBufferedBytes, long? expectedRevision, CancellationToken ct = default) =>
            Task.FromResult(new RuntimeResourcePolicyDto(scope, scopeId, 1, maxConcurrency, maxRequestsPerSecond, maxBufferedBytes, "Active", 0, 0));
        public Task<RuntimeSpiderVersionDto> InstallSpiderAsync(string sourcePath, bool activate, string? activationMode, CancellationToken ct = default)
        {
            InstallCallCount++;
            LastInstalledSourcePath = sourcePath;
            OnInstallSpider?.Invoke(sourcePath);
            RuntimeSpiderVersionDto dto = new(
                NextInstalledPackageId,
                NextInstalledVersion,
                "hash-1",
                "1.0.0",
                ["spider-a"],
                activate ? "Active" : "Loaded",
                activate,
                1,
                DateTimeOffset.UtcNow);
            InstalledSpiders.RemoveAll(s =>
                string.Equals(s.PackageId, dto.PackageId, StringComparison.Ordinal) &&
                string.Equals(s.Version, dto.Version, StringComparison.Ordinal));
            InstalledSpiders.Add(dto);
            return Task.FromResult(dto);
        }
        public Task<IReadOnlyList<RuntimeSpiderVersionDto>> ListSpidersAsync(string? packageId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<RuntimeSpiderVersionDto>>(
                string.IsNullOrWhiteSpace(packageId)
                    ? InstalledSpiders.ToArray()
                    : InstalledSpiders.Where(s => s.PackageId == packageId).ToArray());
        public Task<RuntimeSpiderOperationsDto> GetSpiderOperationsAsync(string spiderId, string? version, CancellationToken ct = default) =>
            Task.FromResult(new RuntimeSpiderOperationsDto(spiderId, NextInstalledPackageId, version ?? NextInstalledVersion, "hash-1", [], []));
        public Task<RuntimeSpiderVersionControlResultDto> ControlSpiderVersionAsync(string spiderId, string version, string action, string? activationMode, string? reason, CancellationToken ct = default)
        {
            ControlSpiderCallCount++;
            return Task.FromResult(new RuntimeSpiderVersionControlResultDto("op-1", "Completed", spiderId, version, "hash-1", "Active", true, 2));
        }
        public Task<RuntimeRunDto> CreateRunAsync(string tenantId, string solutionId, string spiderId, string? spiderVersion, bool sealInput, string? idempotencyKey, IReadOnlyList<RuntimeTaskSubmissionDto>? tasks, CancellationToken ct = default)
        {
            CreateRunCallCount++;
            LastCreatedRunTasks = tasks;
            return Task.FromResult(new RuntimeRunDto("101", tenantId, solutionId, spiderId, "pkg", spiderVersion ?? "1.0.0", "hash", "Running", null, 1, 1, sealInput, 1, 0, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
        }
        public Task<JsonElement> SubmitRunTasksAsync(string runId, IReadOnlyList<RuntimeTaskSubmissionDto> tasks, bool seal, CancellationToken ct = default)
        {
            SubmitTasksCallCount++;
            LastSubmittedRunTasks = tasks;
            return Task.FromResult(JsonSerializer.SerializeToElement(new { runId, accepted = tasks.Count, seal }));
        }
        public Task<RuntimeRunDto?> GetRunAsync(string runId, CancellationToken ct = default) => Task.FromResult<RuntimeRunDto?>(null);
        public Task<RuntimeRunProgressDto?> GetRunProgressAsync(string runId, CancellationToken ct = default) => Task.FromResult<RuntimeRunProgressDto?>(null);
        public Task<JsonElement> GetRunTasksAsync(string runId, string? cursor, int limit, string? state, string? businessKey, CancellationToken ct = default) =>
            Task.FromResult(JsonSerializer.SerializeToElement(new { items = Array.Empty<object>(), nextCursor = (string?)null }));
        public Task<JsonElement> GetRunResultsAsync(string runId, string? cursor, int limit, string? businessKey, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<JsonElement> ControlRunAsync(string runId, string action, string? mode, long? expectedRevision, string? idempotencyKey, CancellationToken ct = default) => throw new NotSupportedException();
        public IAsyncEnumerable<RuntimeSseEventDto> StreamRunEventsAsync(string runId, long? lastEventId, bool once, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<RuntimeTaskAttemptDto>> GetTaskAttemptsAsync(string taskId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<RuntimeTaskAttemptDto>>([]);
        public Task<RuntimeTaskReplayDto> ReplayTaskAsync(string taskId, string? reason, CancellationToken ct = default)
        {
            ReplayCallCount++;
            throw new InvalidOperationException("Must never be called unauthenticated.");
        }
        public Task<JsonElement> CreatePlanAsync(CreateRuntimePlanRequest request, CancellationToken ct = default)
        {
            CreatePlanCallCount++;
            LastCreatedPlanRequest = request;
            return Task.FromResult(JsonSerializer.SerializeToElement(new { planId = request.PlanId, tenantId = request.TenantId }));
        }
        public Task<JsonElement> PatchPlanAsync(string planId, PatchRuntimePlanRequest request, CancellationToken ct = default) =>
            Task.FromResult(JsonSerializer.SerializeToElement(new { planId }));
        public Task<JsonElement?> GetPlanAsync(string planId, CancellationToken ct = default) =>
            Task.FromResult<JsonElement?>(JsonSerializer.SerializeToElement(new { planId }));
        public Task<RuntimeMonitoringOverviewDto> GetMonitoringOverviewAsync(CancellationToken ct = default) =>
            Task.FromResult(new RuntimeMonitoringOverviewDto(JsonSerializer.SerializeToElement(new { product = "Maguire" }), [], [], string.Empty));
        public Task<JsonElement> DrainWorkerAsync(string workerId, CancellationToken ct = default) =>
            Task.FromResult(JsonSerializer.SerializeToElement(new { workerId, status = "Draining" }));
        public Task<JsonElement> CreateSubscriptionAsync(string subscriptionId, string tenantId, string kind, string destination, string? secretRef, string? eventTypeFilter, bool isActive, CancellationToken ct = default)
        {
            CreateSubscriptionCallCount++;
            LastSubscriptionSecretRef = secretRef;
            return Task.FromResult(JsonSerializer.SerializeToElement(new { subscriptionId, tenantId, secretRef }));
        }
        public Task PutTenantSecretAsync(string tenantId, string secretRef, string secretValue, CancellationToken ct = default)
        {
            PutSecretCallCount++;
            StoredSecrets[(tenantId, secretRef)] = secretValue;
            return Task.CompletedTask;
        }
        public Task<HostCapabilitiesDto> GetCapabilitiesAsync(CancellationToken ct = default) =>
            Task.FromResult(new HostCapabilitiesDto("Maguire", "net11.0", "sqlite", 11, "all", ["http/1.1"], [], false, false, false, false, false, false, false, false, false, false, JsonSerializer.SerializeToElement(new { product = "Maguire" })));
        public Task<RuntimeRunsCatalogPageDto> QueryRunsAsync(string? tenantId = null, string? spiderId = null, string? spiderVersion = null, IReadOnlyList<string>? states = null, string? sourceKind = null, string? planId = null, DateTimeOffset? createdFromUtc = null, DateTimeOffset? createdToUtc = null, string? cursor = null, int limit = 50, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeRunsSummaryDto> GetRunsSummaryAsync(string? tenantId = null, string? spiderId = null, string? spiderVersion = null, IReadOnlyList<string>? states = null, string? sourceKind = null, string? planId = null, DateTimeOffset? createdFromUtc = null, DateTimeOffset? createdToUtc = null, IReadOnlyList<string>? spiderIds = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeFailuresCatalogPageDto> QueryFailuresAsync(string mode = "current", string? tenantId = null, string? runId = null, string? spiderId = null, string? businessKey = null, string? eventKind = null, DateTimeOffset? fromUtc = null, DateTimeOffset? toUtc = null, string? cursor = null, int limit = 50, bool includeSummary = true, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimePlansCatalogPageDto> QueryPlansAsync(string? tenantId = null, string? spiderId = null, bool? enabled = null, string? cursor = null, int limit = 50, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimePlanExecutionsPageDto> GetPlanExecutionsAsync(string planId, DateTimeOffset? fromUtc = null, DateTimeOffset? toUtc = null, string? cursor = null, int limit = 50, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeResourcesSnapshotDto> GetResourcesSnapshotAsync(string? scope = null, string? scopeId = null, string? tenantId = null, string? workerId = null, string? runId = null, string? stage = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeWorkerActivityResponseDto?> GetWorkerActivityAsync(string workerId, string? stage = null, string? spiderId = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeRunWorkersResponseDto> GetRunWorkersAsync(string runId, string? stage = null, string? spiderId = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeRunAssetsPageDto> GetRunAssetsAsync(string runId, string? cursor = null, int limit = 50, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeAssetContentHandle?> OpenRunAssetContentAsync(string runId, long referenceId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeSpiderVersionDto> UploadSpiderPackageAsync(Stream packageStream, string fileName, bool activate = false, string? activationMode = null, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class NoopGateway : IRuntimeControlGateway
    {
        public Task<RuntimeResourcePolicyDto> UpsertResourcePolicyAsync(string scope, string scopeId, int maxConcurrency, double? maxRequestsPerSecond, long? maxBufferedBytes, long? expectedRevision, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeSpiderVersionDto> InstallSpiderAsync(string sourcePath, bool activate, string? activationMode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<RuntimeSpiderVersionDto>> ListSpidersAsync(string? packageId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeSpiderOperationsDto> GetSpiderOperationsAsync(string spiderId, string? version, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeSpiderVersionControlResultDto> ControlSpiderVersionAsync(string spiderId, string version, string action, string? activationMode, string? reason, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeRunDto> CreateRunAsync(string tenantId, string solutionId, string spiderId, string? spiderVersion, bool sealInput, string? idempotencyKey, IReadOnlyList<RuntimeTaskSubmissionDto>? tasks, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<JsonElement> SubmitRunTasksAsync(string runId, IReadOnlyList<RuntimeTaskSubmissionDto> tasks, bool seal, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeRunDto?> GetRunAsync(string runId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeRunProgressDto?> GetRunProgressAsync(string runId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<JsonElement> GetRunTasksAsync(string runId, string? cursor, int limit, string? state, string? businessKey, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<JsonElement> GetRunResultsAsync(string runId, string? cursor, int limit, string? businessKey, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<JsonElement> ControlRunAsync(string runId, string action, string? mode, long? expectedRevision, string? idempotencyKey, CancellationToken ct = default) => throw new NotSupportedException();
        public IAsyncEnumerable<RuntimeSseEventDto> StreamRunEventsAsync(string runId, long? lastEventId, bool once, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<RuntimeTaskAttemptDto>> GetTaskAttemptsAsync(string taskId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeTaskReplayDto> ReplayTaskAsync(string taskId, string? reason, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<JsonElement> CreatePlanAsync(CreateRuntimePlanRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<JsonElement> PatchPlanAsync(string planId, PatchRuntimePlanRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<JsonElement?> GetPlanAsync(string planId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeMonitoringOverviewDto> GetMonitoringOverviewAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<JsonElement> DrainWorkerAsync(string workerId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<JsonElement> CreateSubscriptionAsync(string subscriptionId, string tenantId, string kind, string destination, string? secretRef, string? eventTypeFilter, bool isActive, CancellationToken ct = default) => throw new NotSupportedException();
        public Task PutTenantSecretAsync(string tenantId, string secretRef, string secretValue, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<HostCapabilitiesDto> GetCapabilitiesAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeRunsCatalogPageDto> QueryRunsAsync(string? tenantId = null, string? spiderId = null, string? spiderVersion = null, IReadOnlyList<string>? states = null, string? sourceKind = null, string? planId = null, DateTimeOffset? createdFromUtc = null, DateTimeOffset? createdToUtc = null, string? cursor = null, int limit = 50, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeRunsSummaryDto> GetRunsSummaryAsync(string? tenantId = null, string? spiderId = null, string? spiderVersion = null, IReadOnlyList<string>? states = null, string? sourceKind = null, string? planId = null, DateTimeOffset? createdFromUtc = null, DateTimeOffset? createdToUtc = null, IReadOnlyList<string>? spiderIds = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeFailuresCatalogPageDto> QueryFailuresAsync(string mode = "current", string? tenantId = null, string? runId = null, string? spiderId = null, string? businessKey = null, string? eventKind = null, DateTimeOffset? fromUtc = null, DateTimeOffset? toUtc = null, string? cursor = null, int limit = 50, bool includeSummary = true, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimePlansCatalogPageDto> QueryPlansAsync(string? tenantId = null, string? spiderId = null, bool? enabled = null, string? cursor = null, int limit = 50, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimePlanExecutionsPageDto> GetPlanExecutionsAsync(string planId, DateTimeOffset? fromUtc = null, DateTimeOffset? toUtc = null, string? cursor = null, int limit = 50, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeResourcesSnapshotDto> GetResourcesSnapshotAsync(string? scope = null, string? scopeId = null, string? tenantId = null, string? workerId = null, string? runId = null, string? stage = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeWorkerActivityResponseDto?> GetWorkerActivityAsync(string workerId, string? stage = null, string? spiderId = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeRunWorkersResponseDto> GetRunWorkersAsync(string runId, string? stage = null, string? spiderId = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeRunAssetsPageDto> GetRunAssetsAsync(string runId, string? cursor = null, int limit = 50, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeAssetContentHandle?> OpenRunAssetContentAsync(string runId, long referenceId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeSpiderVersionDto> UploadSpiderPackageAsync(Stream packageStream, string fileName, bool activate = false, string? activationMode = null, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
