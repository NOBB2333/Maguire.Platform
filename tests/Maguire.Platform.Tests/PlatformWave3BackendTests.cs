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
using Maguire.Platform.Infrastructure.Security;
using Npgsql;
using Xunit;
using static Maguire.Platform.Tests.PlatformTestHarness;

namespace Maguire.Platform.Tests;

public sealed class PlatformWave3BackendTests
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
    private static readonly PlatformPrincipal OpB = new(
        "u-op-b", "op-b", PlatformRole.TenantOperator, "tenant-b",
        PlatformRolePermissions.GetPermissions(PlatformRole.TenantOperator), "Op B");

    [Fact]
    public async Task P01_Dashboard_Overview_Computes_Exact_Logical_Spider_Counts_And_Legacy_Nulls()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using TempSqliteHarness h = await TempSqliteHarness.CreateAsync(ct);

        await h.Repo.UpsertSpiderArtifactAsync(new SpiderArtifactRegistration(
            "pkg-news@1.0.0", "tenant-a", "pkg-news", "1.0.0", "sha256:aaa", "spider-alpha", "upload:a", "Active", true, 1, "op-a",
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "default", ["spider-alpha", "spider-beta"]), ct);

        FakeWave3Gateway gw = new()
        {
            SupportsFullCatalog = true,
            SummaryToReturn = new RuntimeRunsSummaryDto(
                StateCounts: new Dictionary<string, long> { ["Running"] = 3, ["Paused"] = 1 },
                TotalRunCount: 4,
                ActiveRunCount: 3,
                ActiveSpiderCount: 1,
                PausedOnlySpiderCount: 1,
                Spiders:
                [
                    new RuntimeSpiderRunSummaryDto("spider-alpha", 3, 3, 0, DateTimeOffset.UtcNow, null, "Running", "103"),
                    new RuntimeSpiderRunSummaryDto("spider-beta", 1, 0, 1, DateTimeOffset.UtcNow, null, "Paused", "104"),
                ],
                AsOfUtc: DateTimeOffset.UtcNow,
                Coverage: "complete"),
        };

        ClusterObservabilityService svc = new(h.Repo, gw, shortCache: new InMemoryPlatformShortCache(), ecommerceEnabled: false);
        DashboardOverviewDto overview = await svc.GetDashboardOverviewAsync(OpA, "tenant-a", ct);

        // Acceptance math: 1 Spider with 3 Running Runs + 1 Spider with only Paused Run -> total=2, running=1, notRunning=1, pausedOnly=1, activeRuns=3
        Assert.Equal(2, overview.Spiders.Total);
        Assert.Equal(1, overview.Spiders.Running);
        Assert.Equal(1, overview.Spiders.NotRunning);
        Assert.Equal(1, overview.Spiders.PausedOnly);
        Assert.Equal(3, overview.Runs.ActiveRuns);
        Assert.False(overview.Platform.EcommerceEnabled);
        Assert.True(overview.Capabilities["supportsRunCatalog"]);
        Assert.False(overview.Capabilities["ecommerceEnabled"]);

        // Legacy Host lacking runs-summary must NEVER fabricate notRunning = 0!
        gw.SupportsFullCatalog = false;
        ClusterObservabilityService legacySvc = new(h.Repo, gw, ecommerceEnabled: false);
        DashboardOverviewDto legacyOverview = await legacySvc.GetDashboardOverviewAsync(OpA, "tenant-a", ct);
        Assert.Equal("legacy-id-only", legacyOverview.Spiders.Coverage);
        Assert.Null(legacyOverview.Spiders.NotRunning);
        Assert.Equal(0, legacyOverview.Runs.ActiveRuns);
    }

    [Fact]
    public async Task P02_And_P03_Catalog_Deduplicates_Versions_Previews_Uploads_And_Builds_Worker_Matrix()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using TempSqliteHarness h = await TempSqliteHarness.CreateAsync(ct);

        byte[] spiderZip = CreateSyntheticSpiderZip("multi-pkg", "2.0.0", ["sp-one", "sp-two"], sdkVersion: "1.0.0");

        FakeWave3Gateway gw = new()
        {
            SupportsFullCatalog = true,
            SupportsPackageUpload = true,
            Spiders =
            [
                new("multi-pkg", "1.0.0", "sha256:v1", "1.0.0", ["sp-one", "sp-two"], "Loaded", false, 1, DateTimeOffset.UtcNow.AddHours(-2)),
                new("multi-pkg", "1.1.0", "sha256:v11", "1.0.0", ["sp-one", "sp-two"], "Loaded", false, 2, DateTimeOffset.UtcNow.AddHours(-1)),
                new("multi-pkg", "2.0.0", "sha256:v2", "1.0.0", ["sp-one", "sp-two"], "Active", true, 3, DateTimeOffset.UtcNow),
            ],
            Workers = Enumerable.Range(1, 6)
                .Select(i => new RuntimeWorkerSummaryDto($"w-{i}", 1, "z1", "Active", DateTimeOffset.UtcNow, 10))
                .ToArray(),
            WorkerPluginStateFactory = (workerId, pkg, ver) =>
                workerId == "w-6"
                    ? new RuntimeWorkerPluginStatusDto(pkg, ver, "sha256:v2", ["sp-one", "sp-two"], "LoadFailed", "disk error", DateTimeOffset.UtcNow)
                    : new RuntimeWorkerPluginStatusDto(pkg, ver, "sha256:v2", ["sp-one", "sp-two"], "Loaded", null, DateTimeOffset.UtcNow),
        };

        SpiderArtifactService svc = new(h.Repo, gw);

        // P03: Preview computes exact manifest + hash without keeping temp files
        PackagePreviewDto preview;
        using (MemoryStream ms = new(spiderZip))
        {
            preview = await svc.PreviewPackageAsync(Admin, ms, "multi-pkg-2.0.0.spider", ct);
        }

        Assert.Equal("multi-pkg", preview.PackageId);
        Assert.Equal("2.0.0", preview.Version);
        Assert.Equal("1.0.0", preview.SdkVersion);
        Assert.Equal(["sp-one", "sp-two"], preview.SpiderIds);
        Assert.StartsWith("sha256:", preview.ContentHash, StringComparison.Ordinal);

        // P03: Upload with activate=false defaults safely and verifies returned digest
        gw.UploadResponseFactory = () => new RuntimeSpiderVersionDto(
            preview.PackageId, preview.Version, preview.ContentHash, preview.SdkVersion, preview.SpiderIds, "Loaded", false, 4, DateTimeOffset.UtcNow);
        using (MemoryStream ms = new(spiderZip))
        {
            SpiderArtifactRegistration reg = await svc.UploadPackageAsync(Admin, ms, "multi-pkg.spider", "tenant-a", activate: false, ct: ct);
            Assert.Equal(preview.ContentHash, reg.ContentHash);
            Assert.False(reg.IsDefaultActive);
            Assert.False(gw.LastUploadActivate);
            Assert.Equal(["sp-one", "sp-two"], reg.SpiderIds);
        }

        // P03: Upload fails explicitly when Host lacks package-uploads and no shared directory exists
        gw.SupportsPackageUpload = false;
        using (MemoryStream ms = new(spiderZip))
        {
            await Assert.ThrowsAsync<PlatformValidationException>(() =>
                svc.UploadPackageAsync(Admin, ms, "multi-pkg.spider", "tenant-a", activate: false, ct: ct));
        }

        // P02: 1 package * 3 versions * 2 spiders -> 2 logical catalog rows, 3 package matrix items
        LogicalSpiderCatalogResponseDto catalog = await svc.GetLogicalSpiderCatalogAsync(Admin, ct: ct);
        Assert.Equal(2, catalog.Items.Count);
        Assert.All(catalog.Items, item => Assert.Equal(3, item.Versions.Count));

        // P02: Exact requested version forwarded to Host
        RuntimeSpiderOperationsDto ops = await svc.GetSpiderOperationsAsync(Admin, "sp-one", "1.1.0", ct);
        Assert.Equal("1.1.0", ops.ActiveVersion);
        Assert.Equal("1.1.0", gw.LastRequestedOperationsVersion);

        // P03: Worker load matrix (5 loaded, 1 failed out of 6 observed)
        PackagesMatrixResponseDto matrix = await svc.GetPackagesMatrixAsync(Admin, "multi-pkg", ct);
        Assert.Equal(3, matrix.Items.Count);
        Assert.Equal(6, matrix.TotalObservedWorkers);
        PackageMatrixItemDto v2 = matrix.Items.First(i => i.Version == "2.0.0");
        Assert.Equal(6, v2.ObservedWorkerCount);
        Assert.Equal(5, v2.LoadedWorkerCount);
        Assert.Equal(1, v2.FailedWorkerCount);
    }

    [Fact]
    public async Task P04_P05_P06_P10_GenericRuns_Plans_BatchReplay_And_AnalystResultsAssets()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using TempSqliteHarness h = await TempSqliteHarness.CreateAsync(ct);

        AesGcmDataSourceSecretService secretSvc = new("wave3-unit-secret-key-at-least-32-chars");
        FakeWave3Gateway gw = new() { SupportsFullCatalog = true };
        DataSourceGovernanceService dsSvc = new(h.Repo, gw, secretSvc);
        RunAndPlanManagementService svc = new(h.Repo, gw, secretSvc, shortCache: new InMemoryPlatformShortCache());

        await dsSvc.RegisterOrUpdateDataSourceAsync(OpA, new RegisterDataSourceRequest(
            "ds-news", "tenant-a", "News Feed", ["news.example.com"], 4, 20, "authorized news"), ct);

        // P04: Default SolutionId must be "general", NEVER "ecommerce"
        ManagedRunSummaryDto created = await svc.LaunchRunAsync(OpA, new LaunchRunRequest(
            SpiderId: "news-spider",
            TenantId: "tenant-a",
            DataSourceId: "ds-news",
            Tasks: [new RuntimeTaskSubmissionDto("Operation", "article.fetch", Input: JsonSerializer.SerializeToElement(new { baseUri = "https://news.example.com/feed" }))]), ct);
        Assert.Equal("general", gw.LastCreatedSolutionId);
        Assert.Equal("PlatformManual", gw.LastCreatedSourceKind);

        // P04: Catalog read does 1 QueryRunsAsync call, 0 N+1 GetRunProgressAsync calls, discovers external run as read-only
        gw.CatalogRuns =
        [
            new RuntimeRunCatalogEntryDto(
                new RuntimeRunDto(created.Binding.RunId, "tenant-a", "general", "news-spider", "pkg-news", "1.0.0", "h", "Running", null, 1, 1, true, 10, 0, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow),
                new RuntimeRunCatalogTaskCountsDto(5, 0, 5, 10, DateTimeOffset.UtcNow)),
            new RuntimeRunCatalogEntryDto(
                new RuntimeRunDto("999", "tenant-a", "cli", "news-spider", "pkg-news", "1.0.0", "h", "Succeeded", null, 1, 1, true, 2, 0, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, SourceKind: "Cli"),
                new RuntimeRunCatalogTaskCountsDto(2, 0, 0, 2, DateTimeOffset.UtcNow)),
        ];
        gw.GetRunProgressCallCount = 0;
        gw.RunsById["999"] = gw.CatalogRuns[1].Run;
        gw.RunsById[created.Binding.RunId] = gw.CatalogRuns[0].Run;

        RunsCatalogResponseDto runsPage = await svc.QueryManagedRunsAsync(OpA, "tenant-a", ct: ct);
        Assert.Equal(1, gw.QueryRunsCallCount);
        Assert.Equal(0, gw.GetRunProgressCallCount);
        Assert.Null(await h.Repo.GetRunBindingAsync("999", ct)); // Zero write-back on read!
        RunListItemDto externalItem = runsPage.Items.First(i => i.LiveRun!.RunId == "999");
        Assert.True(externalItem.IsExternal);
        Assert.Null(externalItem.CreatedBy);
        Assert.True(externalItem.IsReadOnly);

        // P04: Rerun clones root tasks and scrubs secrets recursively before relaunching
        gw.TasksByRun["999"] = JsonSerializer.SerializeToElement(new
        {
            items = new[]
            {
                new
                {
                    taskId = "1",
                    kind = "Operation",
                    targetName = "article.fetch",
                    input = new
                    {
                        baseUri = "https://news.example.com",
                        apiToken = "secret-xyz",
                        nested = new { password = "pw", keepMe = "ok", Authorization = "Bearer abc" },
                    },
                },
            },
        });
        ManagedRunSummaryDto rerunCreated = await svc.RerunRunAsync(OpA, "999", new RerunRunRequest(DataSourceId: "ds-news"), ct);
        Assert.Equal("Rerun", gw.LastCreatedSourceKind);
        Assert.NotNull(gw.LastCreatedTasks);
        string scrubbedJson = gw.LastCreatedTasks![0].Input!.Value.GetRawText();
        Assert.DoesNotContain("secret-xyz", scrubbedJson, StringComparison.Ordinal);
        Assert.DoesNotContain("pw", scrubbedJson, StringComparison.Ordinal);
        Assert.DoesNotContain("Bearer abc", scrubbedJson, StringComparison.Ordinal);
        Assert.Contains("keepMe", scrubbedJson, StringComparison.Ordinal);
        Assert.NotEqual("999", rerunCreated.Binding.RunId);

        // P05: Trigger plan now creates Run with ManualPlan sourceKind and planId without patching cron schedule
        await svc.CreatePlanAsync(OpA, new CreateRuntimePlanRequest(
            "plan-daily", "news-spider", "tenant-a", "general", CronExpression: "0 6 * * *",
            TargetOperation: "article.fetch", DataSourceId: "ds-news", Input: JsonSerializer.SerializeToElement(new { baseUri = "https://news.example.com/feed" })), ct);
        gw.Plans["plan-daily"] = JsonSerializer.SerializeToElement(new
        {
            planId = "plan-daily", tenantId = "tenant-a", solutionId = "general", spiderId = "news-spider",
            spiderVersion = "1.0.0", targetOperation = "article.fetch", sealInput = true,
            input = new { baseUri = "https://news.example.com/feed" },
        });
        ManagedRunSummaryDto manualRun = await svc.TriggerPlanNowAsync(OpA, "plan-daily", null, ct);
        Assert.Equal("ManualPlan", gw.LastCreatedSourceKind);
        Assert.Equal("plan-daily", gw.LastCreatedPlanId);
        Assert.Equal(0, gw.PatchPlanCallCount);
        Assert.Equal("plan-daily", manualRun.Binding.PlanId);

        // P06: Batch replay blocks silent reopen of Cancelled parent Run, allows Eligible/Paused warning
        gw.RunsById["501"] = new RuntimeRunDto("501", "tenant-a", "general", "news-spider", "pkg-news", "1.0.0", "h", "Cancelled", null, 1, 1, true, 1, 0, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        gw.RunsById["502"] = new RuntimeRunDto("502", "tenant-a", "general", "news-spider", "pkg-news", "1.0.0", "h", "Paused", null, 1, 1, true, 1, 0, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        gw.TaskAttempts["9001"] = [new RuntimeTaskAttemptDto("9001", 1, "501", "w-1", 1, "Dead", "Http", "500", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow)];
        gw.TaskAttempts["9002"] = [new RuntimeTaskAttemptDto("9002", 1, "502", "w-1", 1, "Dead", "Http", "503", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow)];
        gw.TasksByRun["501"] = JsonSerializer.SerializeToElement(new { items = new[] { new { taskId = "9001", state = "Dead" } } });
        gw.TasksByRun["502"] = JsonSerializer.SerializeToElement(new { items = new[] { new { taskId = "9002", state = "Dead" } } });

        BatchReplayResponseDto preview = await svc.BatchReplayFailuresAsync(OpA, new BatchReplayRequest(["9001", "9002"], PreviewOnly: true), ct);
        Assert.Equal(1, preview.Conflicts);
        Assert.Equal(1, preview.Succeeded);
        BatchReplayItemResultDto cancelledItem = preview.Items.First(i => i.TaskId == "9001");
        Assert.True(cancelledItem.RequiresNewRun);
        Assert.Equal("Conflict", cancelledItem.Status);
        Assert.True(preview.Items.First(i => i.TaskId == "9002").RequiresResume);

        BatchReplayResponseDto exec = await svc.BatchReplayFailuresAsync(OpA, new BatchReplayRequest(["9001", "9002"], PreviewOnly: false, Reason: "retry transient"), ct);
        Assert.Equal(1, exec.Conflicts);
        Assert.Equal(1, exec.Succeeded);
        Assert.Equal(["9002"], gw.ReplayedTaskIds);

        // P10: BusinessAnalyst (ResultsRead ONLY) can inspect own-tenant results & assets, blocked on Tenant B!
        JsonElement ownResults = await svc.GetRunResultsAsync(AnalystA, created.Binding.RunId, null, 20, null, ct);
        Assert.Equal(JsonValueKind.Object, ownResults.ValueKind);
        RuntimeRunAssetsPageDto ownAssets = await svc.GetRunAssetsAsync(AnalystA, created.Binding.RunId, null, 20, ct);
        Assert.Equal(created.Binding.RunId, ownAssets.RunId);
        await using RuntimeAssetContentHandle? streamHandle = await svc.OpenRunAssetContentAsync(AnalystA, created.Binding.RunId, 77, ct);
        Assert.NotNull(streamHandle);

        gw.RunsById["777"] = new RuntimeRunDto("777", "tenant-b", "general", "news-spider", "pkg-news", "1.0.0", "h", "Succeeded", null, 1, 1, true, 1, 0, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        await Assert.ThrowsAsync<PlatformForbiddenException>(() => svc.GetRunResultsAsync(AnalystA, "777", null, 20, null, ct));
        await Assert.ThrowsAsync<PlatformForbiddenException>(() => svc.OpenRunAssetContentAsync(AnalystA, "777", 77, ct));
    }

    [Fact]
    public async Task P08_P09_Resources_Snapshot_Preserves_Unclamped_Drain_And_Enforces_Policy_Rbac()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using TempSqliteHarness h = await TempSqliteHarness.CreateAsync(ct);

        FakeWave3Gateway gw = new()
        {
            SupportsFullCatalog = true,
            SnapshotToReturn = new RuntimeResourcesSnapshotDto(
                DateTimeOffset.UtcNow, "complete", "w-1", 1, 1000, 100, 0, 4, 2,
                Scopes:
                [
                    new RuntimeResourceScopeSnapshotDto("Global", "global", 5, 1000, 16, 16, 0, 0, 500, 400, null, null, "Active", "None", null),
                    new RuntimeResourceScopeSnapshotDto("Source", "ds-a", 3, 6, 16, 16, 0, 0, 100, 80, null, null, "Draining", "Quota", null),
                    new RuntimeResourceScopeSnapshotDto("Source", "ds-b", 2, 1194, 0, 0, 0, 0, 100, 100, null, null, "Active", "None", null),
                ],
                Stages:
                [
                    new RuntimeStageResourceSnapshotDto("Browser", 30, 4, 26, new RuntimeWaiterMetricsDto(0, 0, 0, "None")),
                ],
                BrowserSessions: new RuntimeBrowserSessionSnapshotDto(3, [], 10, 0, 0, null, null),
                HttpWaiters: new RuntimeWaiterMetricsDto(2, 10, 50, "Quota"),
                ByteWaiters: null),
        };

        InMemoryPlatformShortCache cache = new();
        ClusterObservabilityService svc = new(h.Repo, gw, shortCache: cache);

        ResourcesSnapshotResponseDto snap = await svc.GetResourcesSnapshotAsync(Admin, ct: ct);
        Assert.True(snap.HierarchyNoteNonAdditive);
        Assert.Equal(3, snap.Snapshot!.BrowserSessions!.ActiveSessionCount);
        Assert.Equal(4, snap.Snapshot.Stages[0].InUse);
        Assert.Equal(30, snap.Snapshot.Stages[0].Limit);
        RuntimeResourceScopeSnapshotDto drainingSource = snap.Snapshot.Scopes.First(s => s.ScopeId == "ds-a");
        Assert.Equal(6, drainingSource.MaxConcurrency);
        Assert.Equal(16, drainingSource.InUseConcurrency); // Unclamped current value preserved during drain!

        // TenantOperator forbidden from modifying Global policy
        await Assert.ThrowsAsync<PlatformForbiddenException>(() =>
            svc.PatchResourcePolicyAsync(OpA, "Global", "global", new PatchResourcePolicyRequest(100), ct));

        RuntimeResourcePolicyDto patched = await svc.PatchResourcePolicyAsync(Admin, "Global", "global", new PatchResourcePolicyRequest(800, ExpectedRevision: 5), ct);
        Assert.Equal(800, patched.MaxConcurrency);
        Assert.Equal(5, gw.LastPolicyExpectedRevision);
    }

    [Fact]
    public async Task P12_Typed_Windowed_Distinct_Alert_Engine_Handles_Duplicates_Ack_And_Resolve()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using TempSqliteHarness h = await TempSqliteHarness.CreateAsync(ct);

        const string secret = "p12-webhook-secret-value";
        AlertAndWebhookIngestionService svc = new(h.Repo, h.EcomRepo, new FakeWave3Gateway(), secret, ecommerceEnabled: false);

        await svc.CreateAlertRuleAsync(OpA, new CreateAlertRuleRequest(
            "rule-5-dead", "tenant-a", "5 Distinct Dead Tasks in 5m",
            AlertMetricKind.DeadTaskCount, 5m, SpiderId: "news-spider", IsEnabled: true, WindowSeconds: 300, DistinctTargetsOnly: true), ct);

        long baseTs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        async Task<WebhookIngestionResult> SendAsync(string eventId, string eventType, string? taskId, long offsetMs)
        {
            byte[] body = JsonSerializer.SerializeToUtf8Bytes(new
            {
                tenantId = "tenant-a",
                runId = "401",
                spiderId = "news-spider",
                taskId,
                occurredAtUtc = DateTimeOffset.FromUnixTimeMilliseconds(baseTs + offsetMs),
            });
            string ts = (baseTs + offsetMs).ToString(CultureInfo.InvariantCulture);
            string sig = $"sha256={ComputeHmacHex(secret, ts, eventId, body)}";
            return await svc.IngestSignedWebhookAsync(eventId, eventType, ts, sig, body, ct);
        }

        // Non-matching event containing "dead" and "failed" substring MUST NOT trigger!
        Assert.Equal(0, (await SendAsync("ev-sub-1", "custom.dead_letter_audit", "t-noise-1", 1)).IncidentsCreated);
        Assert.Equal(0, (await SendAsync("ev-sub-2", "ui.failed_banner_viewed", "t-noise-2", 2)).IncidentsCreated);

        // 4 distinct dead tasks + 1 duplicate notification for t4 (different eventId!) -> MUST NOT trigger!
        Assert.Equal(0, (await SendAsync("ev-d1", "task.dead", "task-1", 10)).IncidentsCreated);
        Assert.Equal(0, (await SendAsync("ev-d2", "task.dead", "task-2", 20)).IncidentsCreated);
        Assert.Equal(0, (await SendAsync("ev-d3", "task.dead", "task-3", 30)).IncidentsCreated);
        Assert.Equal(0, (await SendAsync("ev-d4a", "task.dead", "task-4", 40)).IncidentsCreated);
        Assert.Equal(0, (await SendAsync("ev-d4b", "task.dead", "task-4", 50)).IncidentsCreated);
        Assert.Empty(await svc.ListAlertIncidentsAsync(OpA, "tenant-a", 50, ct));

        // 5th distinct dead task opens strictly ONE Open incident!
        Assert.Equal(1, (await SendAsync("ev-d5", "task.dead", "task-5", 60)).IncidentsCreated);
        // 6th distinct dead task increments OccurrenceCount on the SAME open incident!
        Assert.Equal(0, (await SendAsync("ev-d6", "task.dead", "task-6", 70)).IncidentsCreated);

        IReadOnlyList<AlertIncident> incidents = await svc.ListAlertIncidentsAsync(OpA, "tenant-a", 50, ct);
        AlertIncident open = Assert.Single(incidents);
        Assert.Equal("Open", open.Status);
        Assert.Equal(2, open.OccurrenceCount);

        // Acknowledge & Resolve preserve history
        AlertIncident acked = await svc.AcknowledgeIncidentAsync(OpA, open.IncidentId, new AckAlertIncidentRequest("investigating"), ct);
        Assert.Equal("Acknowledged", acked.Status);
        Assert.Equal("op-a", acked.AcknowledgedBy);
        Assert.NotNull(acked.AcknowledgedAtUtc);

        AlertIncident resolved = await svc.ResolveIncidentAsync(OpA, open.IncidentId, new ResolveAlertIncidentRequest("fixed"), ct);
        Assert.Equal("Resolved", resolved.Status);
        Assert.NotNull(resolved.ResolvedAtUtc);
        Assert.Single(await svc.ListAlertIncidentsAsync(OpA, "tenant-a", 50, ct));
    }

    [Fact]
    public async Task P13_ShortCache_MetricSampler_IncarnationReset_MissingNulls_And_RuntimeRegistry()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using TempSqliteHarness h = await TempSqliteHarness.CreateAsync(ct);

        // 1. Short cache scopes by (runtime, principal, tenant, endpoint) and invalidates immediately on write
        ManualTimeProvider clock = new(new DateTimeOffset(2026, 12, 19, 10, 0, 0, TimeSpan.Zero));
        InMemoryPlatformShortCache cache = new(clock, defaultTtlSeconds: 5);
        int calls = 0;
        Assert.Equal(1, await cache.GetOrCreateAsync("default", "Admin:t", "tenant-a", "runs", _ => Task.FromResult(++calls), ct: ct));
        Assert.Equal(1, await cache.GetOrCreateAsync("default", "Admin:t", "tenant-a", "runs", _ => Task.FromResult(++calls), ct: ct));
        Assert.Equal(2, await cache.GetOrCreateAsync("other", "Admin:t", "tenant-a", "runs", _ => Task.FromResult(++calls), ct: ct));
        cache.Invalidate("default", "tenant-a");
        Assert.Equal(3, await cache.GetOrCreateAsync("default", "Admin:t", "tenant-a", "runs", _ => Task.FromResult(++calls), ct: ct));

        // 2. MetricBucket sampler resets counter baseline on incarnation change & leaves missed minute null!
        FakeWave3Gateway gw = new()
        {
            SupportsFullCatalog = true,
            Workers = [new RuntimeWorkerSummaryDto("w-1", 1, "z1", "Active", clock.GetUtcNow(), 1)],
            PrometheusMetrics = "maguire_http_requests_total{worker_id=\"w-1\",incarnation=\"1\"} 100\n",
        };
        SingleGatewayProvider gwProvider = new(gw);
        InMemoryMonitoringSettingsProvider monSettings = new(cache, initialSamplingEnabled: true, timeProvider: clock);
        MetricBucketSamplerService sampler = new(h.Repo, gwProvider, monSettings, clock);

        await sampler.SampleOnceAsync(ct); // t=10:00 baseline=100 -> delta=null
        clock.Advance(TimeSpan.FromMinutes(1)); // t=10:01 -> delta=+40
        gw.PrometheusMetrics = "maguire_http_requests_total{worker_id=\"w-1\",incarnation=\"1\"} 140\n";
        await sampler.SampleOnceAsync(ct);

        clock.Advance(TimeSpan.FromMinutes(2)); // SKIP 10:02! t=10:03 incarnation=2 -> baseline reset -> delta=null!
        gw.Workers = [new RuntimeWorkerSummaryDto("w-1", 2, "z1", "Active", clock.GetUtcNow(), 1)];
        gw.PrometheusMetrics = "maguire_http_requests_total{worker_id=\"w-1\",incarnation=\"2\"} 15\n";
        await sampler.SampleOnceAsync(ct);

        ClusterObservabilityService obs = new(h.Repo, gw, gwProvider, cache, timeProvider: clock);
        DashboardTrendsResponseDto trends = await obs.GetDashboardTrendsAsync(
            Admin,
            new DateTimeOffset(2026, 12, 19, 10, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 12, 19, 10, 3, 0, TimeSpan.Zero),
            metricNames: ["workers.online", "maguire_http_requests_total"],
            ct: ct);

        DashboardTrendSeriesDto workerSeries = trends.Series.First(s => s.MetricName == "workers.online");
        Assert.Equal(4, workerSeries.Points.Count);
        Assert.Equal(1, workerSeries.Points[0].Value);
        Assert.Equal(1, workerSeries.Points[1].Value);
        Assert.Null(workerSeries.Points[2].Value); // Missed 10:02 MUST remain null, NEVER 0!
        Assert.Equal(1, workerSeries.Points[3].Value);

        DashboardTrendSeriesDto inc1 = trends.Series.First(s => s.MetricName == "maguire_http_requests_total" && s.DimensionKey == "w-1@1");
        Assert.Null(inc1.Points[0].DeltaValue);
        Assert.Equal(40, inc1.Points[1].DeltaValue);
        DashboardTrendSeriesDto inc2 = trends.Series.First(s => s.MetricName == "maguire_http_requests_total" && s.DimensionKey == "w-1@2");
        Assert.Null(inc2.Points[3].DeltaValue); // Reset baseline on incarnation=2!

        // 3. Runtime connection registry encrypts credentials and NEVER returns plaintext
        AesGcmDataSourceSecretService secretSvc = new("runtime-reg-signing-secret-32-chars!");
        PlatformRuntimeRegistryService rtSvc = new(h.Repo, gwProvider, secretSvc, cache, clock);
        RuntimeConnectionSummaryDto createdRt = await rtSvc.CreateRuntimeAsync(Admin, new CreateRuntimeConnectionRequest(
            "eu-prod", "EU Production", "https://eu.example.internal", "ApiKey", "super-secret-host-key"), ct);
        Assert.True(createdRt.HasCredential);
        Assert.DoesNotContain("super-secret-host-key", JsonSerializer.Serialize(createdRt), StringComparison.Ordinal);
        IReadOnlyList<RuntimeConnectionSummaryDto> listRt = await rtSvc.ListRuntimesAsync(Admin, ct);
        Assert.DoesNotContain("super-secret-host-key", JsonSerializer.Serialize(listRt), StringComparison.Ordinal);
        await Assert.ThrowsAsync<PlatformForbiddenException>(() => rtSvc.CreateRuntimeAsync(OpA, new CreateRuntimeConnectionRequest("bad", "Bad", "https://x.internal"), ct));
    }

    [Fact]
    public async Task P14_PG16_Ecommerce_Toggle_Off_By_Default_And_Reenable_Preserves_Existing_Data()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (_, string platformApiDll) = LocatePlatformApiBinary();
        string dbName = $"maguire_p14_{Guid.NewGuid():N}";
        string pgConn = await CreateEphemeralPgDatabaseAsync(dbName, ct);
        const string webhookSecret = "p14-toggle-webhook-secret";
        const string tokenSecret = "p14-toggle-jwt-signing-secret-32chars";
        string seedUsersJson = JsonSerializer.Serialize(new[]
        {
            new { username = "op-a", displayName = "Op A", password = "OpA#Password1", role = "TenantOperator", tenantId = "tenant-a" },
        });
        int port = AllocateFreeLoopbackPort();
        ProcessHandle? proc = null;

        try
        {
            // Phase 1: Default generic mode (Solutions:Ecommerce:Enabled = false)
            proc = await StartPlatformApiProcessAsync(platformApiDll, pgConn, "http://127.0.0.1:19999", "unused", tokenSecret, webhookSecret, seedUsersJson, ct, fixedPort: port, ecommerceEnabled: false);
            using (HttpClient client = new() { BaseAddress = new Uri(proc.HttpUrl) })
            {
                string token = await LoginAsync(client, "op-a", "OpA#Password1", ct);
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

                HttpResponseMessage ecomResp = await client.GetAsync("/api/platform/v1/ecommerce/products", ct);
                Assert.Equal(HttpStatusCode.NotFound, ecomResp.StatusCode);

                // Generic signed webhook for ecommerce.product.collected still HMAC-verifies & deduplicates without touching ecommerce schema
                byte[] productPayload = JsonSerializer.SerializeToUtf8Bytes(new { tenantId = "tenant-a", sku = "SKU-OFF-1", price = 99.0m });
                string ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
                string sig = $"sha256={ComputeHmacHex(webhookSecret, ts, "p14-evt-1", productPayload)}";
                using HttpResponseMessage wh1 = await SendSignedWebhookAsync(client, "p14-evt-1", "ecommerce.product.collected", ts, sig, productPayload, ct);
                wh1.EnsureSuccessStatusCode();
                using HttpResponseMessage wh2 = await SendSignedWebhookAsync(client, "p14-evt-1", "ecommerce.product.collected", ts, sig, productPayload, ct);
                wh2.EnsureSuccessStatusCode();
                using JsonDocument whDoc2 = JsonDocument.Parse(await wh2.Content.ReadAsStringAsync(ct));
                Assert.True(whDoc2.RootElement.GetProperty("deduplicated").GetBoolean());
            }

            await using (NpgsqlConnection pg = new(pgConn))
            {
                await pg.OpenAsync(ct);
                Assert.Equal(0L, await ExecuteScalarInt64Async(pg, "SELECT COUNT(*) FROM information_schema.schemata WHERE schema_name = 'ecommerce';", ct));
                Assert.Equal(1L, await ExecuteScalarInt64Async(pg, "SELECT COUNT(*) FROM platform.webhook_inbox WHERE eventid = 'p14-evt-1';", ct));
            }

            await proc.DisposeAsync();
            proc = null;

            // Phase 2: Re-enable ecommerce (Solutions:Ecommerce:Enabled = true) -> schema initialized & endpoint returns 200
            proc = await StartPlatformApiProcessAsync(platformApiDll, pgConn, "http://127.0.0.1:19999", "unused", tokenSecret, webhookSecret, seedUsersJson, ct, fixedPort: port, ecommerceEnabled: true);
            using (HttpClient client = new() { BaseAddress = new Uri(proc.HttpUrl) })
            {
                string token = await LoginAsync(client, "op-a", "OpA#Password1", ct);
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
                Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/platform/v1/ecommerce/products", ct)).StatusCode);

                byte[] validProduct = JsonSerializer.SerializeToUtf8Bytes(new
                {
                    tenantId = "tenant-a", runId = "888", sku = "SKU-ON-1", title = "On Item", category = "gear",
                    price = 123.45m, currency = "USD", inStock = true, specSha256 = "abc",
                    collectedAtUtc = DateTimeOffset.UtcNow,
                });
                string ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
                string sig = $"sha256={ComputeHmacHex(webhookSecret, ts, "p14-evt-on-1", validProduct)}";
                (await SendSignedWebhookAsync(client, "p14-evt-on-1", "ecommerce.product.collected", ts, sig, validProduct, ct)).EnsureSuccessStatusCode();
            }

            await proc.DisposeAsync();
            proc = null;

            // Phase 3: Turn OFF again -> endpoint returns 404, existing ecommerce.* tables & rows preserved!
            proc = await StartPlatformApiProcessAsync(platformApiDll, pgConn, "http://127.0.0.1:19999", "unused", tokenSecret, webhookSecret, seedUsersJson, ct, fixedPort: port, ecommerceEnabled: false);
            using (HttpClient client = new() { BaseAddress = new Uri(proc.HttpUrl) })
            {
                string token = await LoginAsync(client, "op-a", "OpA#Password1", ct);
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
                Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/platform/v1/ecommerce/products", ct)).StatusCode);
            }

            await using (NpgsqlConnection pg = new(pgConn))
            {
                await pg.OpenAsync(ct);
                Assert.Equal(1L, await ExecuteScalarInt64Async(pg, "SELECT COUNT(*) FROM ecommerce.product_snapshot WHERE sku = 'SKU-ON-1';", ct));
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
    public async Task Wave3_Live_PlatformApi_Against_MaguireHost_And_PG16_Verifies_All_Endpoints_Multipart_And_P12()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (_, string hostDll, string platformApiDll, _) = LocateHostAndEcommerceBinaries();
        string dbName = $"maguire_w3live_{Guid.NewGuid():N}";
        string pgConn = await CreateEphemeralPgDatabaseAsync(dbName, ct);
        string tempDir = Path.Combine(Path.GetTempPath(), $"maguire_w3live_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string packagesRoot = Path.Combine(tempDir, "host_packages");
        Directory.CreateDirectory(packagesRoot);

        const string runtimeApiKey = "w3-runtime-api-key";
        const string webhookSecret = "w3-live-webhook-secret";
        const string tokenSecret = "w3-live-jwt-signing-secret-32chars!";
        string masterKey = Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData("w3-master-key-seed"u8));

        ProcessHandle? hostProc = null;
        ProcessHandle? platProc = null;
        try
        {
            string apiKeysEncoded = $"{runtimeApiKey}=tenant-a:true:spiders:write,policies:write,cluster:write,runs:write";
            hostProc = await StartHostProcessAsync(hostDll, pgConn, packagesRoot, apiKeysEncoded, "127.0.0.1:1", masterKey, ct);

            string seedUsersJson = JsonSerializer.Serialize(new[]
            {
                new { username = "admin", displayName = "Admin", password = "Admin#Password1", role = "PlatformAdmin", tenantId = "tenant-a" },
                new { username = "op-a", displayName = "Op A", password = "OpA#Password1", role = "TenantOperator", tenantId = "tenant-a" },
            });
            platProc = await StartPlatformApiProcessAsync(platformApiDll, pgConn, hostProc.HttpUrl, runtimeApiKey, tokenSecret, webhookSecret, seedUsersJson, ct, ecommerceEnabled: false);

            using HttpClient adminClient = new() { BaseAddress = new Uri(platProc.HttpUrl) };
            adminClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await LoginAsync(adminClient, "admin", "Admin#Password1", ct));

            // 1. Verify /monitoring/overview exposes enriched capability booleans
            JsonElement overview = await GetJsonAsync(adminClient, "/api/platform/v1/monitoring/overview", ct);
            JsonElement caps = overview.GetProperty("capabilities");
            Assert.True(caps.GetProperty("supportsRunCatalog").GetBoolean());
            Assert.True(caps.GetProperty("supportsFailuresCatalog").GetBoolean());
            Assert.True(caps.GetProperty("supportsPlanExecutions").GetBoolean());
            Assert.True(caps.GetProperty("supportsResourcesSnapshot").GetBoolean());
            Assert.True(caps.GetProperty("supportsWorkerRunActivity").GetBoolean());
            Assert.True(caps.GetProperty("supportsRunAssets").GetBoolean());
            Assert.False(caps.GetProperty("ecommerceEnabled").GetBoolean());

            // 2. Verify all new Wave 3A GET endpoints succeed against real Maguire.Host F01–F05
            string[] getPaths =
            [
                "/api/platform/v1/dashboard/overview",
                "/api/platform/v1/dashboard/trends",
                "/api/platform/v1/spiders/catalog",
                "/api/platform/v1/packages",
                "/api/platform/v1/runs",
                "/api/platform/v1/plans",
                "/api/platform/v1/failures?mode=current",
                "/api/platform/v1/failures?mode=history",
                "/api/platform/v1/cluster/topology",
                "/api/platform/v1/resources/snapshot",
                "/api/platform/v1/settings/runtimes",
                "/api/platform/v1/settings/roles",
                "/api/platform/v1/settings/monitoring",
            ];
            foreach (string path in getPaths)
            {
                JsonElement doc = await GetJsonAsync(adminClient, path, ct);
                Assert.Equal(JsonValueKind.Object, doc.ValueKind);
            }

            // 3. Verify POST /packages/preview is exempt from strict JSON middleware (multipart/form-data)
            byte[] zipBytes = CreateSyntheticSpiderZip("preview-demo", "1.2.3", ["demo-sp-1", "demo-sp-2"], "1.0.0");
            using (MultipartFormDataContent form = new())
            {
                ByteArrayContent fileContent = new(zipBytes);
                fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                form.Add(fileContent, "file", "preview-demo.spider");
                using HttpResponseMessage previewResp = await adminClient.PostAsync("/api/platform/v1/packages/preview", form, ct);
                string body = await previewResp.Content.ReadAsStringAsync(ct);
                Assert.True(previewResp.IsSuccessStatusCode, $"preview failed: {previewResp.StatusCode} {body}");
                using JsonDocument pDoc = JsonDocument.Parse(body);
                Assert.Equal("preview-demo", pDoc.RootElement.GetProperty("packageId").GetString());
                Assert.Equal("1.2.3", pDoc.RootElement.GetProperty("version").GetString());
                Assert.Equal(2, pDoc.RootElement.GetProperty("spiderIds").GetArrayLength());
            }

            // 4. Verify runtime test endpoint returns healthy & never leaks API key
            using (HttpResponseMessage testRtResp = await adminClient.PostAsync("/api/platform/v1/settings/runtimes/default/test", null, ct))
            {
                string body = await testRtResp.Content.ReadAsStringAsync(ct);
                Assert.True(testRtResp.IsSuccessStatusCode, $"runtime test failed: {body}");
                Assert.DoesNotContain(runtimeApiKey, body, StringComparison.Ordinal);
                using JsonDocument rtDoc = JsonDocument.Parse(body);
                Assert.True(rtDoc.RootElement.GetProperty("healthy").GetBoolean());
            }

            // 5. Verify P12 distinct-entity 5-in-5m rule + ack/resolve on real PG16
            (await adminClient.PostAsJsonAsync("/api/platform/v1/alerts/rules", new
            {
                ruleId = "pg-rule-5-dead",
                tenantId = "tenant-a",
                name = "PG 5 Dead in 5m",
                metricKind = "DeadTaskCount",
                thresholdValue = 5,
                windowSeconds = 300,
                distinctTargetsOnly = true,
                isEnabled = true,
            }, ct)).EnsureSuccessStatusCode();

            long baseTs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            for (int i = 0; i < 5; i++)
            {
                string taskId = i == 4 ? "task-4" : $"task-{i + 1}"; // Duplicate notification for task-4!
                string evtId = $"pg-d-{i}";
                byte[] body = JsonSerializer.SerializeToUtf8Bytes(new { tenantId = "tenant-a", runId = "1", spiderId = "demo", taskId, occurredAtUtc = DateTimeOffset.FromUnixTimeMilliseconds(baseTs + i) });
                string ts = (baseTs + i).ToString(CultureInfo.InvariantCulture);
                string sig = $"sha256={ComputeHmacHex(webhookSecret, ts, evtId, body)}";
                (await SendSignedWebhookAsync(adminClient, evtId, "task.dead", ts, sig, body, ct)).EnsureSuccessStatusCode();
            }

            JsonElement incBefore = await GetJsonAsync(adminClient, "/api/platform/v1/alerts/incidents", ct);
            Assert.Equal(0, incBefore.GetProperty("items").GetArrayLength());

            byte[] body5 = JsonSerializer.SerializeToUtf8Bytes(new { tenantId = "tenant-a", runId = "1", spiderId = "demo", taskId = "task-5", occurredAtUtc = DateTimeOffset.FromUnixTimeMilliseconds(baseTs + 10) });
            string ts5 = (baseTs + 10).ToString(CultureInfo.InvariantCulture);
            string sig5 = $"sha256={ComputeHmacHex(webhookSecret, ts5, "pg-d-5", body5)}";
            (await SendSignedWebhookAsync(adminClient, "pg-d-5", "task.dead", ts5, sig5, body5, ct)).EnsureSuccessStatusCode();

            JsonElement incAfter = await GetJsonAsync(adminClient, "/api/platform/v1/alerts/incidents", ct);
            Assert.Equal(1, incAfter.GetProperty("items").GetArrayLength());
            string incidentId = incAfter.GetProperty("items")[0].GetProperty("incidentId").GetString()!;

            (await adminClient.PostAsJsonAsync($"/api/platform/v1/alerts/incidents/{incidentId}/ack", new { note = "checking" }, ct)).EnsureSuccessStatusCode();
            (await adminClient.PostAsJsonAsync($"/api/platform/v1/alerts/incidents/{incidentId}/resolve", new { note = "done" }, ct)).EnsureSuccessStatusCode();

            JsonElement incFinal = await GetJsonAsync(adminClient, "/api/platform/v1/alerts/incidents", ct);
            Assert.Equal("Resolved", incFinal.GetProperty("items")[0].GetProperty("status").GetString());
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

            await DropEphemeralPgDatabaseAsync(dbName);
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private static byte[] CreateSyntheticSpiderZip(string packageId, string version, string[] spiderIds, string sdkVersion)
    {
        using MemoryStream ms = new();
        using (ZipArchive zip = new(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            ZipArchiveEntry manifest = zip.CreateEntry("spider.json");
            using Stream s = manifest.Open();
            JsonSerializer.Serialize(s, new
            {
                packageId,
                version,
                sdkVersion,
                spiders = spiderIds.Select(static id => new { id }).ToArray(),
            });
        }

        return ms.ToArray();
    }

    private sealed class TempSqliteHarness : IDisposable
    {
        private readonly string _dir;
        public SqlSugarPlatformDbContext Db { get; }
        public SqlSugarPlatformRepository Repo { get; }
        public SqlSugarEcommerceResultRepository EcomRepo { get; }

        private TempSqliteHarness(string dir, SqlSugarPlatformDbContext db)
        {
            _dir = dir;
            Db = db;
            Repo = new SqlSugarPlatformRepository(db);
            EcomRepo = new SqlSugarEcommerceResultRepository(db);
        }

        public static async Task<TempSqliteHarness> CreateAsync(CancellationToken ct)
        {
            string dir = Path.Combine(Path.GetTempPath(), $"maguire_w3_{Guid.NewGuid():N}");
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
            if (Directory.Exists(_dir))
            {
                Directory.Delete(_dir, recursive: true);
            }
        }
    }

    private sealed class ManualTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
    }

    private sealed class SingleGatewayProvider(IRuntimeControlGateway gateway) : IRuntimeGatewayProvider
    {
        public IRuntimeControlGateway GetGateway(string runtimeId) => gateway;
        public void Invalidate(string runtimeId) { }
        public Task<IReadOnlyList<string>> ListEnabledRuntimeIdsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<string>>(["default"]);
    }

    private sealed class FakeWave3Gateway : IRuntimeControlGateway
    {
        public bool SupportsFullCatalog { get; set; }
        public bool SupportsPackageUpload { get; set; }
        public RuntimeRunsSummaryDto? SummaryToReturn { get; set; }
        public RuntimeResourcesSnapshotDto? SnapshotToReturn { get; set; }
        public List<RuntimeSpiderVersionDto> Spiders { get; set; } = [];
        public RuntimeWorkerSummaryDto[] Workers { get; set; } = [];
        public string PrometheusMetrics { get; set; } = string.Empty;
        public List<RuntimeRunCatalogEntryDto> CatalogRuns { get; set; } = [];
        public Dictionary<string, RuntimeRunDto> RunsById { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, JsonElement> Plans { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, IReadOnlyList<RuntimeTaskAttemptDto>> TaskAttempts { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, JsonElement> TasksByRun { get; } = new(StringComparer.Ordinal);
        public List<string> ReplayedTaskIds { get; } = [];
        public Func<string, string, string, RuntimeWorkerPluginStatusDto>? WorkerPluginStateFactory { get; set; }
        public Func<RuntimeSpiderVersionDto>? UploadResponseFactory { get; set; }
        public bool LastUploadActivate { get; private set; }
        public string? LastRequestedOperationsVersion { get; private set; }
        public string? LastCreatedSolutionId { get; private set; }
        public string? LastCreatedSourceKind { get; private set; }
        public string? LastCreatedPlanId { get; private set; }
        public IReadOnlyList<RuntimeTaskSubmissionDto>? LastCreatedTasks { get; private set; }
        public long? LastPolicyExpectedRevision { get; private set; }
        public int QueryRunsCallCount { get; set; }
        public int GetRunProgressCallCount { get; set; }
        public int PatchPlanCallCount { get; set; }
        private long _nextRunId = 200;

        public Task<HostCapabilitiesDto> GetCapabilitiesAsync(CancellationToken ct = default)
        {
            List<string> features = ["spiders", "operations", "runs", "workers"];
            if (SupportsFullCatalog)
            {
                features.AddRange(["runs-catalog", "runs-summary", "failures-catalog", "plans-catalog", "plan-executions", "resources-snapshot", "worker-activity", "run-workers", "run-assets"]);
            }

            if (SupportsPackageUpload)
            {
                features.Add("package-uploads");
            }

            return Task.FromResult(new HostCapabilitiesDto(
                "Maguire.Host", "net11.0", "sqlite", 11, "all", ["http/1.1"], features,
                SupportsFullCatalog, SupportsFullCatalog, SupportsFullCatalog, SupportsFullCatalog, SupportsFullCatalog,
                SupportsFullCatalog, SupportsFullCatalog, SupportsFullCatalog, SupportsFullCatalog, SupportsPackageUpload,
                JsonSerializer.SerializeToElement(new { product = "Maguire.Host", features })));
        }

        public Task<RuntimeResourcePolicyDto> UpsertResourcePolicyAsync(string scope, string scopeId, int maxConcurrency, double? maxRequestsPerSecond, long? maxBufferedBytes, long? expectedRevision, CancellationToken ct = default)
        {
            LastPolicyExpectedRevision = expectedRevision;
            return Task.FromResult(new RuntimeResourcePolicyDto(scope, scopeId, (expectedRevision ?? 0) + 1, maxConcurrency, maxRequestsPerSecond, maxBufferedBytes, "Active", 0, 0));
        }
        public Task<RuntimeSpiderVersionDto> InstallSpiderAsync(string sourcePath, bool activate, string? activationMode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<RuntimeSpiderVersionDto>> ListSpidersAsync(string? packageId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<RuntimeSpiderVersionDto>>(string.IsNullOrWhiteSpace(packageId) ? Spiders.ToArray() : Spiders.Where(s => s.PackageId == packageId).ToArray());
        public Task<RuntimeSpiderOperationsDto> GetSpiderOperationsAsync(string spiderId, string? version, CancellationToken ct = default)
        {
            LastRequestedOperationsVersion = version;
            return Task.FromResult(new RuntimeSpiderOperationsDto(spiderId, "multi-pkg", version ?? "2.0.0", "sha256:v", [], []));
        }
        public Task<RuntimeSpiderVersionControlResultDto> ControlSpiderVersionAsync(string spiderId, string version, string action, string? activationMode, string? reason, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeRunDto> CreateRunAsync(string tenantId, string solutionId, string spiderId, string? spiderVersion, bool sealInput, string? idempotencyKey, IReadOnlyList<RuntimeTaskSubmissionDto>? tasks, CancellationToken ct = default) =>
            CreateRunWithSourceAsync(tenantId, solutionId, spiderId, spiderVersion, sealInput, idempotencyKey, tasks, null, null, ct);
        public Task<RuntimeRunDto> CreateRunWithSourceAsync(string tenantId, string solutionId, string spiderId, string? spiderVersion, bool sealInput, string? idempotencyKey, IReadOnlyList<RuntimeTaskSubmissionDto>? tasks, string? sourceKind, string? planId, CancellationToken ct = default)
        {
            LastCreatedSolutionId = solutionId;
            LastCreatedSourceKind = sourceKind;
            LastCreatedPlanId = planId;
            LastCreatedTasks = tasks;
            string id = Interlocked.Increment(ref _nextRunId).ToString(CultureInfo.InvariantCulture);
            RuntimeRunDto r = new(id, tenantId, solutionId, spiderId, spiderId, spiderVersion ?? "1.0.0", "h", "Running", null, 1, 1, sealInput, tasks?.Count ?? 0, 0, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null, sourceKind, planId);
            RunsById[id] = r;
            return Task.FromResult(r);
        }
        public Task<JsonElement> SubmitRunTasksAsync(string runId, IReadOnlyList<RuntimeTaskSubmissionDto> tasks, bool seal, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeRunDto?> GetRunAsync(string runId, CancellationToken ct = default) =>
            Task.FromResult(RunsById.TryGetValue(runId, out RuntimeRunDto? r) ? r : null);
        public Task<RuntimeRunProgressDto?> GetRunProgressAsync(string runId, CancellationToken ct = default)
        {
            GetRunProgressCallCount++;
            return Task.FromResult<RuntimeRunProgressDto?>(new RuntimeRunProgressDto(runId, "Running", 1, 1, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, true, 0, null, null));
        }
        public Task<JsonElement> GetRunTasksAsync(string runId, string? cursor, int limit, string? state, string? businessKey, CancellationToken ct = default) =>
            Task.FromResult(TasksByRun.TryGetValue(runId, out JsonElement el) ? el : JsonSerializer.SerializeToElement(new { items = Array.Empty<object>() }));
        public Task<JsonElement> GetRunResultsAsync(string runId, string? cursor, int limit, string? businessKey, CancellationToken ct = default) =>
            Task.FromResult(JsonSerializer.SerializeToElement(new { items = Array.Empty<object>(), hasMore = false }));
        public Task<JsonElement> ControlRunAsync(string runId, string action, string? mode, long? expectedRevision, string? idempotencyKey, CancellationToken ct = default) => throw new NotSupportedException();
        public IAsyncEnumerable<RuntimeSseEventDto> StreamRunEventsAsync(string runId, long? lastEventId, bool once, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<RuntimeTaskAttemptDto>> GetTaskAttemptsAsync(string taskId, CancellationToken ct = default) =>
            Task.FromResult(TaskAttempts.TryGetValue(taskId, out var a) ? a : []);
        public Task<RuntimeTaskReplayDto> ReplayTaskAsync(string taskId, string? reason, CancellationToken ct = default)
        {
            ReplayedTaskIds.Add(taskId);
            string runId = TaskAttempts.TryGetValue(taskId, out var a) && a.Count > 0 ? a[0].RunId : "0";
            return Task.FromResult(new RuntimeTaskReplayDto(taskId, runId, "Dead", "Ready", 2, false));
        }
        public Task<JsonElement> CreatePlanAsync(CreateRuntimePlanRequest request, CancellationToken ct = default) =>
            Task.FromResult(JsonSerializer.SerializeToElement(new { planId = request.PlanId }));
        public Task<JsonElement> PatchPlanAsync(string planId, PatchRuntimePlanRequest request, CancellationToken ct = default)
        {
            PatchPlanCallCount++;
            return Task.FromResult(JsonSerializer.SerializeToElement(new { planId }));
        }
        public Task<JsonElement?> GetPlanAsync(string planId, CancellationToken ct = default) =>
            Task.FromResult(Plans.TryGetValue(planId, out JsonElement p) ? (JsonElement?)p : null);
        public Task<RuntimeMonitoringOverviewDto> GetMonitoringOverviewAsync(CancellationToken ct = default) =>
            Task.FromResult(new RuntimeMonitoringOverviewDto(JsonSerializer.SerializeToElement(new { product = "Maguire.Host" }), Workers, [], PrometheusMetrics));
        public Task<JsonElement> DrainWorkerAsync(string workerId, CancellationToken ct = default) => Task.FromResult(JsonSerializer.SerializeToElement(new { workerId }));
        public Task<JsonElement> CreateSubscriptionAsync(string subscriptionId, string tenantId, string kind, string destination, string? secretRef, string? eventTypeFilter, bool isActive, CancellationToken ct = default) => Task.FromResult(JsonSerializer.SerializeToElement(new { subscriptionId }));
        public Task PutTenantSecretAsync(string tenantId, string secretRef, string secretValue, CancellationToken ct = default) => Task.CompletedTask;
        public Task<RuntimeRunsCatalogPageDto> QueryRunsAsync(string? tenantId = null, string? spiderId = null, string? spiderVersion = null, IReadOnlyList<string>? states = null, string? sourceKind = null, string? planId = null, DateTimeOffset? createdFromUtc = null, DateTimeOffset? createdToUtc = null, string? cursor = null, int limit = 50, CancellationToken ct = default)
        {
            QueryRunsCallCount++;
            return Task.FromResult(new RuntimeRunsCatalogPageDto(CatalogRuns, null, false, DateTimeOffset.UtcNow, "complete"));
        }
        public Task<RuntimeRunsSummaryDto> GetRunsSummaryAsync(string? tenantId = null, string? spiderId = null, string? spiderVersion = null, IReadOnlyList<string>? states = null, string? sourceKind = null, string? planId = null, DateTimeOffset? createdFromUtc = null, DateTimeOffset? createdToUtc = null, IReadOnlyList<string>? spiderIds = null, CancellationToken ct = default) =>
            Task.FromResult(SummaryToReturn ?? new RuntimeRunsSummaryDto(new Dictionary<string, long>(), 0, 0, 0, 0, [], DateTimeOffset.UtcNow, "complete"));
        public Task<RuntimeFailuresCatalogPageDto> QueryFailuresAsync(string mode = "current", string? tenantId = null, string? runId = null, string? spiderId = null, string? businessKey = null, string? eventKind = null, DateTimeOffset? fromUtc = null, DateTimeOffset? toUtc = null, string? cursor = null, int limit = 50, bool includeSummary = true, CancellationToken ct = default) =>
            Task.FromResult(new RuntimeFailuresCatalogPageDto(mode, [], null, false, DateTimeOffset.UtcNow, null, new RuntimeFailuresCountSummaryDto(0, 0, 0), "complete"));
        public Task<RuntimePlansCatalogPageDto> QueryPlansAsync(string? tenantId = null, string? spiderId = null, bool? enabled = null, string? cursor = null, int limit = 50, CancellationToken ct = default) =>
            Task.FromResult(new RuntimePlansCatalogPageDto([], null, false, DateTimeOffset.UtcNow));
        public Task<RuntimePlanExecutionsPageDto> GetPlanExecutionsAsync(string planId, DateTimeOffset? fromUtc = null, DateTimeOffset? toUtc = null, string? cursor = null, int limit = 50, CancellationToken ct = default) =>
            Task.FromResult(new RuntimePlanExecutionsPageDto(planId, [], null, false, DateTimeOffset.UtcNow));
        public Task<RuntimeResourcesSnapshotDto> GetResourcesSnapshotAsync(string? scope = null, string? scopeId = null, string? tenantId = null, string? workerId = null, string? runId = null, string? stage = null, CancellationToken ct = default) =>
            Task.FromResult(SnapshotToReturn ?? new RuntimeResourcesSnapshotDto(DateTimeOffset.UtcNow, "complete", "w-1", 1, 100, 0, 0, 0, 0, [], [], null, null, null));
        public Task<RuntimeWorkerActivityResponseDto?> GetWorkerActivityAsync(string workerId, string? stage = null, string? spiderId = null, CancellationToken ct = default)
        {
            RuntimeWorkerPluginStatusDto[] plugins = WorkerPluginStateFactory is null
                ? []
                : Spiders.Select(s => WorkerPluginStateFactory(workerId, s.PackageId, s.Version)).ToArray();
            return Task.FromResult<RuntimeWorkerActivityResponseDto?>(new RuntimeWorkerActivityResponseDto(
                workerId, 1, "Active", false, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, 1, "complete", 0, 0, 0, 0, [], plugins, null, null, null));
        }
        public Task<RuntimeRunWorkersResponseDto> GetRunWorkersAsync(string runId, string? stage = null, string? spiderId = null, CancellationToken ct = default) =>
            Task.FromResult(new RuntimeRunWorkersResponseDto(runId, DateTimeOffset.UtcNow, "complete", 0, 0, 0, 0, []));
        public Task<RuntimeRunAssetsPageDto> GetRunAssetsAsync(string runId, string? cursor = null, int limit = 50, CancellationToken ct = default) =>
            Task.FromResult(new RuntimeRunAssetsPageDto(runId, [], null, false, 0, 0));
        public Task<RuntimeAssetContentHandle?> OpenRunAssetContentAsync(string runId, long referenceId, CancellationToken ct = default) =>
            Task.FromResult<RuntimeAssetContentHandle?>(new RuntimeAssetContentHandle(new MemoryStream(Encoding.UTF8.GetBytes("ok")), "text/plain", "note.txt", 2));
        public Task<RuntimeSpiderVersionDto> UploadSpiderPackageAsync(Stream packageStream, string fileName, bool activate = false, string? activationMode = null, CancellationToken ct = default)
        {
            LastUploadActivate = activate;
            return Task.FromResult(UploadResponseFactory!());
        }
    }
}
