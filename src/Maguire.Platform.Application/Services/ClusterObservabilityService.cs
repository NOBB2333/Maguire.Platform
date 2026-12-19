using System.Text.Json;
using Maguire.Platform.Application.Contracts;
using Maguire.Platform.Application.Ports;
using Maguire.Platform.Domain.Entities;
using Maguire.Platform.Domain.Exceptions;
using Maguire.Platform.Domain.Security;

namespace Maguire.Platform.Application.Services;

public sealed class ClusterObservabilityService(
    IPlatformRepository repository,
    IRuntimeControlGateway runtimeGateway,
    IRuntimeGatewayProvider? gatewayProvider = null,
    IPlatformShortCache? shortCache = null,
    ICustomerCallMetricsReader? callMetricsReader = null,
    bool ecommerceEnabled = false,
    TimeProvider? timeProvider = null)
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private readonly ICustomerCallMetricsReader _callMetricsReader = callMetricsReader ?? NullCustomerCallMetricsReader.Instance;

    private Task<IRuntimeControlGateway> GetActiveGatewayAsync(CancellationToken ct) =>
        gatewayProvider is not null
            ? gatewayProvider.GetCurrentGatewayAsync(ct)
            : Task.FromResult(runtimeGateway);

    public async Task<RuntimeMonitoringOverviewDto> GetOverviewAsync(PlatformPrincipal actor, CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.ClusterObserve);
        string runtimeId = PlatformRuntimeContext.CurrentRuntimeId;
        string principalKey = BuildPrincipalScopeKey(actor);
        string? tenantFilter = actor.IsPlatformAdmin ? null : actor.TenantId;

        return await CachedReadAsync(
            runtimeId,
            principalKey,
            tenantFilter,
            "monitoring:overview",
            async token =>
            {
                IRuntimeControlGateway gw = await GetActiveGatewayAsync(token).ConfigureAwait(false);
                RuntimeMonitoringOverviewDto raw = await gw.GetMonitoringOverviewAsync(token).ConfigureAwait(false);
                JsonElement enrichedCaps = EnrichCapabilitiesJson(raw.Capabilities, ecommerceEnabled);
                return raw with { Capabilities = enrichedCaps };
            },
            ct).ConfigureAwait(false);
    }

    public async Task<DashboardOverviewDto> GetDashboardOverviewAsync(
        PlatformPrincipal actor,
        string? requestedTenantId = null,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.ClusterObserve);
        string runtimeId = PlatformRuntimeContext.CurrentRuntimeId;
        string? tenantFilter = PlatformAuthorization.ResolveAuthorizedTenantFilter(actor, requestedTenantId);
        string principalKey = BuildPrincipalScopeKey(actor);
        DateTimeOffset now = _timeProvider.GetUtcNow();
        DateTimeOffset todayStartUtc = new(now.Year, now.Month, now.Day, 0, 0, 0, TimeSpan.Zero);

        IRuntimeControlGateway gw = await GetActiveGatewayAsync(ct).ConfigureAwait(false);
        HostCapabilitiesDto caps = await TryGetCapabilitiesAsync(gw, ct).ConfigureAwait(false);

        // Authorized logical Spiders (deduplicated per (runtimeId, spiderId) across versions)
        IReadOnlyList<SpiderArtifactRegistration> artifacts = await repository
            .ListSpiderArtifactsForRuntimeAsync(runtimeId, tenantFilter, ct)
            .ConfigureAwait(false);
        HashSet<string> authorizedSpiderIds = new(StringComparer.Ordinal);
        foreach (SpiderArtifactRegistration a in artifacts)
        {
            if (a.SpiderIds is { Count: > 0 })
            {
                foreach (string sid in a.SpiderIds)
                {
                    if (!string.IsNullOrWhiteSpace(sid))
                    {
                        authorizedSpiderIds.Add(sid.Trim());
                    }
                }
            }
            else if (!string.IsNullOrWhiteSpace(a.SpiderId))
            {
                authorizedSpiderIds.Add(a.SpiderId.Trim());
            }
        }

        // If PlatformAdmin and host exposes spiders, include any externally installed spiders in the logical catalog
        if (actor.IsPlatformAdmin)
        {
            try
            {
                IReadOnlyList<RuntimeSpiderVersionDto> hostSpiders = await gw.ListSpidersAsync(null, ct).ConfigureAwait(false);
                foreach (RuntimeSpiderVersionDto hs in hostSpiders)
                {
                    foreach (string sid in hs.SpiderIds)
                    {
                        if (!string.IsNullOrWhiteSpace(sid))
                        {
                            authorizedSpiderIds.Add(sid.Trim());
                        }
                    }
                }
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
            }
        }

        // F01 summary (short-cached)
        RuntimeRunsSummaryDto? runSummary = null;
        RuntimeRunsSummaryDto? todayStartedSummary = null;
        RuntimeRunsSummaryDto? todayEndedSummary = null;
        string runCoverage = "legacy-id-only";

        if (caps.SupportsRunSummary)
        {
            string[]? spiderFilter = actor.IsPlatformAdmin ? null : authorizedSpiderIds.OrderBy(static s => s, StringComparer.Ordinal).ToArray();
            runSummary = await CachedReadAsync(
                runtimeId,
                principalKey,
                tenantFilter,
                $"runs:summary:{string.Join(',', spiderFilter ?? [])}",
                token => gw.GetRunsSummaryAsync(tenantId: tenantFilter, spiderIds: spiderFilter, ct: token),
                ct).ConfigureAwait(false);
            runCoverage = runSummary.Coverage;

            // Compute today-started and today-ended via bounded catalog query when supported
            if (caps.SupportsRunCatalog)
            {
                RuntimeRunsCatalogPageDto todayPage = await CachedReadAsync(
                    runtimeId,
                    principalKey,
                    tenantFilter,
                    $"runs:today:{todayStartUtc.ToUnixTimeSeconds()}",
                    token => gw.QueryRunsAsync(
                        tenantId: tenantFilter,
                        createdFromUtc: todayStartUtc.AddDays(-1),
                        limit: 200,
                        ct: token),
                    ct).ConfigureAwait(false);

                long startedToday = todayPage.Items.Count(i => i.Run.StartedAtUtc.HasValue && i.Run.StartedAtUtc.Value >= todayStartUtc);
                long endedToday = todayPage.Items.Count(i => i.Run.TerminalAtUtc.HasValue && i.Run.TerminalAtUtc.Value >= todayStartUtc);
                todayStartedSummary = runSummary with { TotalRunCount = startedToday };
                todayEndedSummary = runSummary with { TotalRunCount = endedToday };
            }
        }

        // Exact P01 logical Spider math:
        // 1 Spider with 3 Running Runs + 1 Spider with only Paused Run -> total=2, running=1, notRunning=1, pausedOnly=1, activeRuns=3
        long totalSpiders = authorizedSpiderIds.Count;
        long runningSpiders = 0;
        long pausedOnlySpiders = 0;
        long activeRuns = 0;
        IReadOnlyDictionary<string, long> stateCounts = new Dictionary<string, long>(StringComparer.Ordinal);
        string spiderCoverage = "legacy-id-only";

        if (runSummary is not null)
        {
            spiderCoverage = runSummary.Coverage;
            stateCounts = runSummary.StateCounts;
            Dictionary<string, RuntimeSpiderRunSummaryDto> bySpider = runSummary.Spiders
                .ToDictionary(static s => s.SpiderId, StringComparer.Ordinal);

            if (authorizedSpiderIds.Count == 0 && actor.IsPlatformAdmin)
            {
                totalSpiders = runSummary.Spiders.Count;
                runningSpiders = runSummary.ActiveSpiderCount;
                pausedOnlySpiders = runSummary.PausedOnlySpiderCount;
                activeRuns = runSummary.ActiveRunCount;
            }
            else
            {
                foreach (string spiderId in authorizedSpiderIds)
                {
                    if (bySpider.TryGetValue(spiderId, out RuntimeSpiderRunSummaryDto? s))
                    {
                        if (s.ActiveRunCount > 0)
                        {
                            runningSpiders++;
                        }
                        else if (s.PausedRunCount > 0)
                        {
                            pausedOnlySpiders++;
                        }
                    }
                }

                // Prefer F01 authoritative ActiveRunCount for matching authorized scope
                activeRuns = actor.IsPlatformAdmin
                    ? runSummary.ActiveRunCount
                    : runSummary.Spiders
                        .Where(s => authorizedSpiderIds.Contains(s.SpiderId))
                        .Sum(static s => s.ActiveRunCount);
            }
        }

        long? notRunningSpiders = string.Equals(spiderCoverage, "complete", StringComparison.OrdinalIgnoreCase)
            ? Math.Max(0, totalSpiders - runningSpiders)
            : null;

        // Failures (F01)
        long? currentDead = null;
        long? historyFailures = null;
        DateTimeOffset? failureCoverageFromUtc = null;
        string failureCoverage = "unavailable";

        if (caps.SupportsFailuresCatalog)
        {
            RuntimeFailuresCatalogPageDto currentFail = await CachedReadAsync(
                runtimeId,
                principalKey,
                tenantFilter,
                "failures:current:summary",
                token => gw.QueryFailuresAsync("current", tenantId: tenantFilter, limit: 1, includeSummary: true, ct: token),
                ct).ConfigureAwait(false);
            currentDead = currentFail.Summary?.TotalCount ?? currentFail.Items.Count;
            failureCoverage = currentFail.Coverage;

            RuntimeFailuresCatalogPageDto histFail = await CachedReadAsync(
                runtimeId,
                principalKey,
                tenantFilter,
                $"failures:history:summary:{todayStartUtc.ToUnixTimeSeconds()}",
                token => gw.QueryFailuresAsync("history", tenantId: tenantFilter, fromUtc: todayStartUtc, toUtc: now.AddMinutes(1), limit: 1, includeSummary: true, ct: token),
                ct).ConfigureAwait(false);
            historyFailures = histFail.Summary?.TotalCount ?? histFail.Items.Count;
            failureCoverageFromUtc = histFail.CoverageFromUtc;
        }

        // Resources & Workers (F03/F04)
        RuntimeMonitoringOverviewDto? overview = null;
        string resourceCoverage = "unavailable";
        try
        {
            overview = await CachedReadAsync(
                runtimeId,
                principalKey,
                tenantFilter,
                "monitoring:overview",
                async token =>
                {
                    RuntimeMonitoringOverviewDto raw = await gw.GetMonitoringOverviewAsync(token).ConfigureAwait(false);
                    return raw with { Capabilities = EnrichCapabilitiesJson(raw.Capabilities, ecommerceEnabled) };
                },
                ct).ConfigureAwait(false);
            resourceCoverage = "workers-only";
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
        }

        int totalWorkers = overview?.Workers.Count ?? 0;
        int onlineWorkers = overview?.Workers.Count(static w =>
            string.Equals(w.State, "Active", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(w.State, "Online", StringComparison.OrdinalIgnoreCase)) ?? 0;

        long? httpInUse = null;
        long? httpWaiters = null;
        int? browserActiveSessions = null;
        int? browserSlotsInUse = null;
        int? browserSlotLimit = null;
        int? downloadsInUse = null;
        int? downloadSlotLimit = null;

        if (caps.SupportsResourcesSnapshot)
        {
            RuntimeResourcesSnapshotDto snap = await CachedReadAsync(
                runtimeId,
                principalKey,
                tenantFilter,
                "resources:snapshot:global",
                token => gw.GetResourcesSnapshotAsync(tenantId: tenantFilter, ct: token),
                ct).ConfigureAwait(false);
            httpInUse = snap.TotalHttpInUse;
            httpWaiters = snap.TotalHttpWaiters;
            browserActiveSessions = snap.BrowserSessions?.ActiveSessionCount;
            RuntimeStageResourceSnapshotDto? browserStage = snap.Stages.FirstOrDefault(static s =>
                s.Stage.Contains("browser", StringComparison.OrdinalIgnoreCase) ||
                s.Stage.Contains("playwright", StringComparison.OrdinalIgnoreCase));
            if (browserStage is not null)
            {
                browserSlotsInUse = browserStage.InUse;
                browserSlotLimit = browserStage.Limit;
            }

            RuntimeStageResourceSnapshotDto? dlStage = snap.Stages.FirstOrDefault(static s =>
                s.Stage.Contains("download", StringComparison.OrdinalIgnoreCase) ||
                s.Stage.Contains("asset", StringComparison.OrdinalIgnoreCase));
            if (dlStage is not null)
            {
                downloadsInUse = dlStage.InUse;
                downloadSlotLimit = dlStage.Limit;
            }

            resourceCoverage = snap.Coverage;
        }

        // Platform Alerts & Customer Call Count
        IReadOnlyList<AlertIncident> allIncidents = actor.HasPermission(PlatformPermission.AlertsRead)
            ? (await repository.ListAlertIncidentsAsync(tenantFilter, 100, ct).ConfigureAwait(false))
                .Where(i => string.Equals(i.RuntimeId, runtimeId, StringComparison.Ordinal))
                .ToArray()
            : [];
        long openAlerts = allIncidents.Count(static i => string.Equals(i.Status, "Open", StringComparison.OrdinalIgnoreCase));
        long ackAlerts = allIncidents.Count(static i => string.Equals(i.Status, "Acknowledged", StringComparison.OrdinalIgnoreCase));
        long customerRequests = await _callMetricsReader.CountRequestsSinceAsync(runtimeId, tenantFilter, todayStartUtc, ct).ConfigureAwait(false);
        long customerErrors = await _callMetricsReader.CountErrorsSinceAsync(runtimeId, tenantFilter, todayStartUtc, ct).ConfigureAwait(false);

        // Recent runs (single F01 call, zero N+1)
        List<RunListItemDto> recentRuns = [];
        if (caps.SupportsRunCatalog && actor.HasPermission(PlatformPermission.RunsRead))
        {
            RuntimeRunsCatalogPageDto recentPage = await CachedReadAsync(
                runtimeId,
                principalKey,
                tenantFilter,
                "runs:recent:8",
                token => gw.QueryRunsAsync(tenantId: tenantFilter, limit: 8, ct: token),
                ct).ConfigureAwait(false);
            string[] ids = recentPage.Items.Select(static i => i.Run.RunId).ToArray();
            Dictionary<string, ManagedRunBinding> bindings = (await repository.GetRunBindingsByIdsAsync(runtimeId, ids, ct).ConfigureAwait(false))
                .ToDictionary(static b => b.RunId, StringComparer.Ordinal);
            foreach (RuntimeRunCatalogEntryDto entry in recentPage.Items)
            {
                bindings.TryGetValue(entry.Run.RunId, out ManagedRunBinding? b);
                recentRuns.Add(new RunListItemDto(
                    Binding: b,
                    LiveRun: entry.Run,
                    Run: entry.Run,
                    LiveProgress: null,
                    TaskCounts: entry.TaskCounts,
                    RuntimeId: runtimeId,
                    IsExternal: b is null,
                    CreatedBy: b?.CreatedBy,
                    IsReadOnly: b?.DataSourceId is null,
                    SourceKind: entry.Run.SourceKind ?? b?.SourceKind,
                    PlanId: entry.Run.PlanId ?? b?.PlanId));
            }
        }

        Dictionary<string, bool> capabilityFlags = BuildCapabilityFlags(caps, ecommerceEnabled);
        return new DashboardOverviewDto(
            RuntimeId: runtimeId,
            AsOfUtc: now,
            Coverage: runCoverage,
            Spiders: new DashboardSpiderCountsDto(totalSpiders, runningSpiders, notRunningSpiders, pausedOnlySpiders, spiderCoverage, now),
            Runs: new DashboardRunCountsDto(activeRuns, todayStartedSummary?.TotalRunCount, todayEndedSummary?.TotalRunCount, stateCounts, runCoverage, now),
            Failures: new DashboardFailureCountsDto(currentDead, historyFailures, failureCoverageFromUtc, failureCoverage, now),
            Resources: new DashboardResourceCountsDto(onlineWorkers, totalWorkers, httpInUse, httpWaiters, browserActiveSessions, browserSlotsInUse, browserSlotLimit, downloadsInUse, downloadSlotLimit, resourceCoverage, now),
            Platform: new DashboardPlatformCountsDto(openAlerts, ackAlerts, customerRequests, ecommerceEnabled, now),
            RecentRuns: recentRuns,
            RecentIncidents: allIncidents.Take(8).ToArray(),
            Capabilities: capabilityFlags,
            TenantId: tenantFilter,
            CoverageNotice: string.Equals(runCoverage, "complete", StringComparison.OrdinalIgnoreCase) ? null : "Partial or legacy host coverage; unavailable counters remain null.",
            CustomerApiErrors: customerErrors);
    }

    public async Task<DashboardTrendsResponseDto> GetDashboardTrendsAsync(
        PlatformPrincipal actor,
        DateTimeOffset? fromUtc = null,
        DateTimeOffset? toUtc = null,
        string? requestedTenantId = null,
        IReadOnlyList<string>? metricNames = null,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.ClusterObserve);
        string runtimeId = PlatformRuntimeContext.CurrentRuntimeId;
        string? tenantFilter = PlatformAuthorization.ResolveAuthorizedTenantFilter(actor, requestedTenantId);

        DateTimeOffset end = MetricBucketSamplerService.FloorToMinuteUtc(toUtc ?? _timeProvider.GetUtcNow());
        DateTimeOffset start = MetricBucketSamplerService.FloorToMinuteUtc(fromUtc ?? end.AddHours(-1));
        if (end < start)
        {
            throw new PlatformValidationException("toUtc must be greater than or equal to fromUtc.");
        }

        if ((end - start).TotalDays > 31)
        {
            throw new PlatformValidationException("Dashboard trends range cannot exceed 31 days.");
        }

        IReadOnlyList<MetricBucket> buckets = await repository.QueryMetricBucketsAsync(
            runtimeId,
            tenantFilter,
            metricNames,
            start,
            end,
            ct).ConfigureAwait(false);

        // Emit explicit null points for missing 1-minute slots (NEVER synthesize 0!)
        int totalMinutes = Math.Clamp((int)((end - start).TotalMinutes) + 1, 1, 1440);
        DateTimeOffset seriesStart = totalMinutes < (int)((end - start).TotalMinutes) + 1
            ? end.AddMinutes(-(totalMinutes - 1))
            : start;

        List<DashboardTrendSeriesDto> seriesList = [];
        foreach (IGrouping<(string MetricName, string DimensionKey), MetricBucket> group in buckets.GroupBy(static b => (b.MetricName, b.DimensionKey)))
        {
            Dictionary<DateTimeOffset, MetricBucket> byMinute = group
                .GroupBy(static b => MetricBucketSamplerService.FloorToMinuteUtc(b.BucketStartUtc))
                .ToDictionary(static g => g.Key, static g => g.OrderByDescending(static x => x.SampleCount).First());

            List<DashboardTrendPointDto> points = new(totalMinutes);
            for (int i = 0; i < totalMinutes; i++)
            {
                DateTimeOffset slot = seriesStart.AddMinutes(i);
                if (byMinute.TryGetValue(slot, out MetricBucket? b))
                {
                    points.Add(new DashboardTrendPointDto(slot, b.LastValue, b.MinValue, b.MaxValue, b.SampleCount, b.DeltaValue));
                }
                else
                {
                    points.Add(new DashboardTrendPointDto(slot, null, null, null, 0, null));
                }
            }

            seriesList.Add(new DashboardTrendSeriesDto(
                group.Key.MetricName,
                group.Key.DimensionKey,
                InferUnit(group.Key.MetricName),
                points));
        }

        List<DashboardTrendBucketDto> trendBuckets = new(totalMinutes);
        for (int i = 0; i < totalMinutes; i++)
        {
            DateTimeOffset slot = seriesStart.AddMinutes(i);
            double? throughput = FindMetricPoint(seriesList, slot, "tasks.throughput", "throughput");
            double? backlog = FindMetricPoint(seriesList, slot, "tasks.backlog", "backlog");
            double? failures = FindMetricPoint(seriesList, slot, "tasks.failures", "failures");
            double? httpRate = FindMetricPoint(seriesList, slot, "maguire_http_requests_total", "http.rps", useDelta: true);
            double? browserSessions = FindMetricPoint(seriesList, slot, "browser.sessions", "browser_active_sessions");
            int sampleSum = seriesList.Sum(s => s.Points[i].SampleCount);
            trendBuckets.Add(new DashboardTrendBucketDto(
                BucketUtc: slot,
                Throughput: throughput,
                Backlog: backlog,
                Failures: failures,
                HttpRatePerSec: httpRate.HasValue ? httpRate.Value / 60.0 : null,
                BrowserActiveSessions: browserSessions,
                SampleCount: sampleSum));
        }

        return new DashboardTrendsResponseDto(
            runtimeId,
            seriesStart,
            end,
            60,
            seriesList,
            TenantId: tenantFilter,
            Coverage: seriesList.Count > 0 ? "complete" : "partial",
            Buckets: trendBuckets)
        {
            AsOfUtc = _timeProvider.GetUtcNow(),
        };
    }

    private static double? FindMetricPoint(
        IReadOnlyList<DashboardTrendSeriesDto> seriesList,
        DateTimeOffset slot,
        string primaryName,
        string fallbackFragment,
        bool useDelta = false)
    {
        DashboardTrendSeriesDto? matched = seriesList.FirstOrDefault(s =>
            string.Equals(s.MetricName, primaryName, StringComparison.OrdinalIgnoreCase) ||
            s.MetricName.Contains(fallbackFragment, StringComparison.OrdinalIgnoreCase));
        if (matched is null)
        {
            return null;
        }

        DashboardTrendPointDto? pt = matched.Points.FirstOrDefault(p => p.BucketStartUtc == slot);
        if (pt is null || pt.SampleCount == 0)
        {
            return null;
        }

        return useDelta ? pt.DeltaValue : pt.Value;
    }

    public async Task<ClusterTopologyResponseDto> GetClusterTopologyAsync(PlatformPrincipal actor, CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.ClusterObserve);
        string runtimeId = PlatformRuntimeContext.CurrentRuntimeId;
        IRuntimeControlGateway gw = await GetActiveGatewayAsync(ct).ConfigureAwait(false);
        HostCapabilitiesDto caps = await TryGetCapabilitiesAsync(gw, ct).ConfigureAwait(false);
        RuntimeMonitoringOverviewDto overview = await GetOverviewAsync(actor, ct).ConfigureAwait(false);

        HashSet<string>? allowedPackageIds = null;
        if (!actor.IsPlatformAdmin)
        {
            allowedPackageIds = await GetAuthorizedTenantPackageIdsAsync(runtimeId, actor.TenantId, ct).ConfigureAwait(false);
        }

        List<RuntimeWorkerActivityResponseDto> activities = [];
        string coverage = "workers-only";
        if (caps.SupportsWorkerActivity)
        {
            coverage = "complete";
            foreach (RuntimeWorkerSummaryDto worker in overview.Workers)
            {
                try
                {
                    RuntimeWorkerActivityResponseDto? act = await gw.GetWorkerActivityAsync(worker.WorkerId, ct: ct).ConfigureAwait(false);
                    if (act is not null)
                    {
                        if (!actor.IsPlatformAdmin)
                        {
                            act = FilterWorkerActivityForTenant(act, actor.TenantId, allowedPackageIds!);
                        }

                        activities.Add(act);
                    }
                }
                catch (Exception) when (!ct.IsCancellationRequested)
                {
                    coverage = "partial";
                }
            }
        }

        List<ClusterTopologyNodeDto> nodes = [];
        List<ClusterTopologyEdgeDto> edges = [];
        HashSet<string> addedNodeIds = new(StringComparer.Ordinal);
        void AddNode(ClusterTopologyNodeDto n)
        {
            if (addedNodeIds.Add(n.Id))
            {
                nodes.Add(n);
            }
        }

        foreach (RuntimeWorkerSummaryDto w in overview.Workers)
        {
            AddNode(new ClusterTopologyNodeDto($"worker:{w.WorkerId}", "worker", $"{w.WorkerId} (inc {w.Incarnation})", w.State, WorkerId: w.WorkerId));
        }

        foreach (RuntimeWorkerActivityResponseDto act in activities)
        {
            foreach (RuntimeWorkerActivityRowDto row in act.Activities)
            {
                string runNodeId = $"run:{row.RunId}";
                string spiderNodeId = $"spider:{row.SpiderId}";
                AddNode(new ClusterTopologyNodeDto(runNodeId, "run", $"Run {row.RunId}", SpiderId: row.SpiderId, RunId: row.RunId, Version: row.SpiderVersion));
                AddNode(new ClusterTopologyNodeDto(spiderNodeId, "spider", row.SpiderId, SpiderId: row.SpiderId, Version: row.SpiderVersion));
                edges.Add(new ClusterTopologyEdgeDto($"worker:{act.WorkerId}", runNodeId, row.Stage, row.Executing + row.LeasedPending));
                edges.Add(new ClusterTopologyEdgeDto(runNodeId, spiderNodeId, "executes", 1));
            }
        }

        return new ClusterTopologyResponseDto(
            runtimeId,
            _timeProvider.GetUtcNow(),
            coverage,
            overview.Workers,
            overview.Partitions,
            activities,
            Nodes: nodes,
            Edges: edges,
            HasReliableMachineIds: false);
    }

    private async Task<HashSet<string>> GetAuthorizedTenantPackageIdsAsync(string runtimeId, string tenantId, CancellationToken ct)
    {
        IReadOnlyList<SpiderArtifactRegistration> artifacts = await repository
            .ListSpiderArtifactsForRuntimeAsync(runtimeId, tenantId, ct)
            .ConfigureAwait(false);
        return artifacts
            .Select(static a => a.PackageId)
            .Where(static p => !string.IsNullOrWhiteSpace(p))
            .ToHashSet(StringComparer.Ordinal);
    }

    private static RuntimeWorkerActivityResponseDto FilterWorkerActivityForTenant(
        RuntimeWorkerActivityResponseDto act,
        string tenantId,
        HashSet<string> allowedPackageIds)
    {
        RuntimeWorkerActivityRowDto[] tenantRows = act.Activities
            .Where(r => string.Equals(r.TenantId, tenantId, StringComparison.Ordinal))
            .ToArray();
        RuntimeWorkerPluginStatusDto[] tenantPlugins = act.Plugins
            .Where(p => allowedPackageIds.Contains(p.PackageId))
            .ToArray();
        return act with
        {
            Activities = tenantRows,
            Plugins = tenantPlugins,
            TotalLeasedPending = tenantRows.Sum(static r => r.LeasedPending),
            TotalExecuting = tenantRows.Sum(static r => r.Executing),
            ActiveBrowserSessions = tenantRows.Sum(static r => r.ActiveBrowserSessions),
            ActiveDownloads = tenantRows.Sum(static r => r.ActiveDownloads),
        };
    }

    public async Task<RuntimeWorkerActivityResponseDto> GetWorkerActivityAsync(
        PlatformPrincipal actor,
        string workerId,
        string? stage = null,
        string? spiderId = null,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.ClusterObserve);
        if (string.IsNullOrWhiteSpace(workerId))
        {
            throw new PlatformValidationException("WorkerId is required.");
        }

        string runtimeId = PlatformRuntimeContext.CurrentRuntimeId;
        string normalizedWorker = workerId.Trim();
        return await CachedReadAsync(
            runtimeId,
            BuildPrincipalScopeKey(actor),
            actor.IsPlatformAdmin ? null : actor.TenantId,
            $"worker:{normalizedWorker}:activity:{stage ?? ""}:{spiderId ?? ""}",
            async token =>
            {
                IRuntimeControlGateway gw = await GetActiveGatewayAsync(token).ConfigureAwait(false);
                RuntimeWorkerActivityResponseDto? activity = await gw.GetWorkerActivityAsync(normalizedWorker, stage, spiderId, token).ConfigureAwait(false);
                if (activity is null)
                {
                    throw new PlatformNotFoundException($"Worker '{normalizedWorker}' was not found.");
                }

                if (!actor.IsPlatformAdmin)
                {
                    HashSet<string> allowedPackageIds = await GetAuthorizedTenantPackageIdsAsync(runtimeId, actor.TenantId, token).ConfigureAwait(false);
                    return FilterWorkerActivityForTenant(activity, actor.TenantId, allowedPackageIds);
                }

                return activity;
            },
            ct).ConfigureAwait(false);
    }

    public async Task<RuntimeRunWorkersResponseDto> GetRunWorkersAsync(
        PlatformPrincipal actor,
        string runId,
        string? stage = null,
        string? spiderId = null,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.RunsRead);
        string runtimeId = PlatformRuntimeContext.CurrentRuntimeId;
        IRuntimeControlGateway gw = await GetActiveGatewayAsync(ct).ConfigureAwait(false);
        ManagedRunBinding? binding = await repository.GetRunBindingAsync(runtimeId, runId, ct).ConfigureAwait(false);
        if (binding is not null)
        {
            PlatformAuthorization.ResolveAuthorizedTenant(actor, binding.TenantId);
        }
        else if (!actor.IsPlatformAdmin)
        {
            RuntimeRunDto? liveRun = await gw.GetRunAsync(runId, ct).ConfigureAwait(false)
                ?? throw new PlatformNotFoundException($"Run '{runId}' was not found.");
            PlatformAuthorization.ResolveAuthorizedTenant(actor, liveRun.TenantId);
        }

        return await gw.GetRunWorkersAsync(runId, stage, spiderId, ct).ConfigureAwait(false);
    }

    public async Task<WorkerDrainPreviewDto> GetWorkerDrainPreviewAsync(
        PlatformPrincipal actor,
        string workerId,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.ClusterObserve);
        if (!actor.IsPlatformAdmin)
        {
            throw new PlatformForbiddenException("Only PlatformAdmin may inspect cluster worker drain impact.");
        }

        string runtimeId = PlatformRuntimeContext.CurrentRuntimeId;
        RuntimeMonitoringOverviewDto overview = await GetOverviewAsync(actor, ct).ConfigureAwait(false);
        RuntimeWorkerSummaryDto worker = overview.Workers.FirstOrDefault(w => string.Equals(w.WorkerId, workerId, StringComparison.Ordinal))
            ?? throw new PlatformNotFoundException($"Worker '{workerId}' was not found.");
        int[] ownedPartitionIds = overview.Partitions
            .Where(p => string.Equals(p.OwnerWorkerId, workerId, StringComparison.Ordinal))
            .Select(static p => p.PartitionId)
            .OrderBy(static id => id)
            .ToArray();
        int ownedPartitions = ownedPartitionIds.Length;

        int activeTasks = 0;
        int browserSessions = 0;
        int downloads = 0;
        string[] affectedRuns = [];
        string coverage = "partitions-only";

        try
        {
            IRuntimeControlGateway gw = await GetActiveGatewayAsync(ct).ConfigureAwait(false);
            RuntimeWorkerActivityResponseDto? act = await gw.GetWorkerActivityAsync(workerId, ct: ct).ConfigureAwait(false);
            if (act is not null)
            {
                activeTasks = act.TotalExecuting + act.TotalLeasedPending;
                browserSessions = act.ActiveBrowserSessions;
                downloads = act.ActiveDownloads;
                affectedRuns = act.Activities.Select(static a => a.RunId).Distinct(StringComparer.Ordinal).OrderBy(static r => r, StringComparer.Ordinal).ToArray();
                coverage = act.Coverage;
            }
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
        }

        return new WorkerDrainPreviewDto(
            RuntimeId: runtimeId,
            WorkerId: worker.WorkerId,
            CurrentState: worker.State,
            OwnedPartitionCount: ownedPartitions,
            ActiveTaskCount: activeTasks,
            ActiveBrowserSessions: browserSessions,
            ActiveDownloads: downloads,
            AffectedRunIds: affectedRuns,
            Coverage: coverage,
            AsOfUtc: _timeProvider.GetUtcNow(),
            ActivePartitionIds: ownedPartitionIds);
    }

    public async Task<ResourcesSnapshotResponseDto> GetResourcesSnapshotAsync(
        PlatformPrincipal actor,
        string? scope = null,
        string? scopeId = null,
        string? requestedTenantId = null,
        string? workerId = null,
        string? runId = null,
        string? stage = null,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.ClusterObserve);
        string runtimeId = PlatformRuntimeContext.CurrentRuntimeId;
        string? tenantFilter = PlatformAuthorization.ResolveAuthorizedTenantFilter(actor, requestedTenantId);
        string principalKey = BuildPrincipalScopeKey(actor);
        string cacheKey = $"resources:snapshot:{scope ?? ""}:{scopeId ?? ""}:{workerId ?? ""}:{runId ?? ""}:{stage ?? ""}";

        return await CachedReadAsync(
            runtimeId,
            principalKey,
            tenantFilter,
            cacheKey,
            async token =>
            {
                IRuntimeControlGateway gw = await GetActiveGatewayAsync(token).ConfigureAwait(false);
                HostCapabilitiesDto caps = await TryGetCapabilitiesAsync(gw, token).ConfigureAwait(false);
                RuntimeResourcesSnapshotDto? snapshot = null;
                string coverage = "datasources-only";

                if (caps.SupportsResourcesSnapshot)
                {
                    snapshot = await gw.GetResourcesSnapshotAsync(scope, scopeId, tenantFilter, workerId, runId, stage, token).ConfigureAwait(false);
                    coverage = snapshot.Coverage;
                }

                IReadOnlyList<AuthorizedDataSource> boundDataSources = await repository.ListDataSourcesAsync(tenantFilter, token).ConfigureAwait(false);
                HashSet<string>? allowedPackageIds = null;
                if (!actor.IsPlatformAdmin)
                {
                    allowedPackageIds = await GetAuthorizedTenantPackageIdsAsync(runtimeId, actor.TenantId, token).ConfigureAwait(false);
                }

                List<RuntimeWorkerActivityResponseDto> workerActivities = [];
                if (caps.SupportsWorkerActivity)
                {
                    RuntimeMonitoringOverviewDto overview = await gw.GetMonitoringOverviewAsync(token).ConfigureAwait(false);
                    foreach (RuntimeWorkerSummaryDto w in overview.Workers)
                    {
                        if (!string.IsNullOrWhiteSpace(workerId) && !string.Equals(w.WorkerId, workerId, StringComparison.Ordinal))
                        {
                            continue;
                        }

                        try
                        {
                            RuntimeWorkerActivityResponseDto? act = await gw.GetWorkerActivityAsync(w.WorkerId, stage, ct: token).ConfigureAwait(false);
                            if (act is not null)
                            {
                                if (!actor.IsPlatformAdmin)
                                {
                                    act = FilterWorkerActivityForTenant(act, actor.TenantId, allowedPackageIds!);
                                }

                                workerActivities.Add(act);
                            }
                        }
                        catch (Exception) when (!token.IsCancellationRequested)
                        {
                            coverage = "partial";
                        }
                    }
                }

                // Never sum Global + Source caps; preserve unclamped current vs target during quota drain.
                DateTimeOffset asOf = _timeProvider.GetUtcNow();
                ResourceQuotaSnapshotDto[] policies = snapshot is null
                    ? []
                    : snapshot.Scopes.Select(static s =>
                    {
                        int max = s.MaxConcurrency ?? 0;
                        int granted = s.GrantedConcurrency ?? 0;
                        int inUse = s.InUseConcurrency ?? 0;
                        int available = s.AvailableConcurrency ?? Math.Max(0, max - inUse);
                        int frozen = s.FrozenConcurrency ?? 0;
                        bool isConverging = string.Equals(s.EnforcementState, "Draining", StringComparison.OrdinalIgnoreCase) || granted > max;
                        return new ResourceQuotaSnapshotDto(
                            s.Scope,
                            s.ScopeId,
                            s.PolicyRevision,
                            max,
                            isConverging ? max : null,
                            granted,
                            inUse,
                            available,
                            frozen,
                            s.Waiters?.CurrentWaiting,
                            s.MaxRequestsPerSecond,
                            s.EnforcementState,
                            isConverging);
                    }).ToArray();

                RuntimeStageResourceSnapshotDto? httpStage = snapshot?.Stages.FirstOrDefault(static s => s.Stage.Contains("http", StringComparison.OrdinalIgnoreCase));
                RuntimeStageResourceSnapshotDto? browserStage = snapshot?.Stages.FirstOrDefault(static s =>
                    s.Stage.Contains("browser", StringComparison.OrdinalIgnoreCase) ||
                    s.Stage.Contains("playwright", StringComparison.OrdinalIgnoreCase));
                RuntimeStageResourceSnapshotDto? dlStage = snapshot?.Stages.FirstOrDefault(static s =>
                    s.Stage.Contains("download", StringComparison.OrdinalIgnoreCase) ||
                    s.Stage.Contains("asset", StringComparison.OrdinalIgnoreCase));

                List<StageWorkerBreakdownDto> breakdowns = [];
                foreach (RuntimeWorkerActivityResponseDto wa in workerActivities)
                {
                    foreach (RuntimeWorkerActivityRowDto r in wa.Activities)
                    {
                        string st = r.Stage.Contains("browser", StringComparison.OrdinalIgnoreCase) ? "browser"
                            : r.Stage.Contains("download", StringComparison.OrdinalIgnoreCase) ? "download"
                            : "http";
                        breakdowns.Add(new StageWorkerBreakdownDto(
                            wa.WorkerId,
                            wa.Incarnation,
                            r.SpiderId,
                            r.RunId,
                            st,
                            r.ActiveBrowserSessions,
                            r.ActiveBrowserSessions,
                            st == "download" ? r.ActiveDownloads : r.Executing,
                            r.LeasedPending));
                    }
                }

                int onlineWorkers = workerActivities.Count(static w => !w.IsStale && (string.Equals(w.State, "Active", StringComparison.OrdinalIgnoreCase) || string.Equals(w.State, "Online", StringComparison.OrdinalIgnoreCase)));
                return new ResourcesSnapshotResponseDto(
                    RuntimeId: runtimeId,
                    AsOfUtc: asOf,
                    Coverage: coverage,
                    Snapshot: snapshot,
                    BoundDataSources: boundDataSources,
                    WorkerActivities: workerActivities,
                    HierarchyNoteNonAdditive: true,
                    OnlineWorkerCount: onlineWorkers,
                    ExpectedWorkerCount: workerActivities.Count,
                    Policies: policies,
                    Http: new StageHttpMetricsDto(
                        snapshot?.TotalHttpInUse ?? httpStage?.InUse,
                        httpStage?.Limit,
                        null,
                        null,
                        snapshot?.TotalHttpWaiters ?? snapshot?.HttpWaiters?.CurrentWaiting ?? httpStage?.Waiters.CurrentWaiting,
                        null,
                        snapshot?.AsOfUtc,
                        RateAvailable: false),
                    Browser: new StageBrowserMetricsDto(
                        snapshot?.BrowserSessions?.ActiveSessionCount,
                        browserStage?.InUse,
                        browserStage?.Limit,
                        browserStage?.Waiters.CurrentWaiting,
                        snapshot?.BrowserSessions?.TotalCreateFailures,
                        snapshot?.AsOfUtc),
                    Download: new StageDownloadMetricsDto(
                        dlStage?.InUse,
                        dlStage?.Limit,
                        null,
                        dlStage?.Waiters.CurrentWaiting,
                        null,
                        snapshot?.AsOfUtc),
                    Breakdowns: breakdowns);
            },
            ct).ConfigureAwait(false);
    }

    public async Task<RuntimeResourcePolicyDto> PatchResourcePolicyAsync(
        PlatformPrincipal actor,
        string scope,
        string scopeId,
        PatchResourcePolicyRequest request,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.DataSourcesWrite);
        if (string.IsNullOrWhiteSpace(scope) || string.IsNullOrWhiteSpace(scopeId))
        {
            throw new PlatformValidationException("Scope and ScopeId are required.");
        }

        if (request.MaxConcurrency <= 0)
        {
            throw new PlatformValidationException("MaxConcurrency must be positive.");
        }

        string normalizedScope = scope.Trim();
        string normalizedScopeId = scopeId.Trim();
        string auditTenantId = actor.TenantId;

        if (string.Equals(normalizedScope, "Global", StringComparison.OrdinalIgnoreCase))
        {
            if (!actor.IsPlatformAdmin)
            {
                throw new PlatformForbiddenException("Only PlatformAdmin may modify Global resource policies.");
            }
        }
        else if (string.Equals(normalizedScope, "Tenant", StringComparison.OrdinalIgnoreCase))
        {
            PlatformAuthorization.ResolveAuthorizedTenant(actor, normalizedScopeId);
            auditTenantId = normalizedScopeId;
        }
        else if (string.Equals(normalizedScope, "Source", StringComparison.OrdinalIgnoreCase))
        {
            AuthorizedDataSource? ds = await repository.GetDataSourceAsync(normalizedScopeId, ct).ConfigureAwait(false);
            if (ds is not null)
            {
                PlatformAuthorization.ResolveAuthorizedTenant(actor, ds.TenantId);
                auditTenantId = ds.TenantId;
            }
            else if (!actor.IsPlatformAdmin)
            {
                throw new PlatformNotFoundException($"Authorized data source '{normalizedScopeId}' was not found.");
            }
        }
        else if (!actor.IsPlatformAdmin)
        {
            throw new PlatformForbiddenException($"Only PlatformAdmin may modify '{normalizedScope}' resource policies.");
        }

        IRuntimeControlGateway gw = await GetActiveGatewayAsync(ct).ConfigureAwait(false);
        RuntimeResourcePolicyDto updated = await gw.UpsertResourcePolicyAsync(
            normalizedScope,
            normalizedScopeId,
            request.MaxConcurrency,
            request.MaxRequestsPerSecond,
            request.MaxBufferedBytes,
            request.ExpectedRevision,
            ct).ConfigureAwait(false);

        if (string.Equals(normalizedScope, "Source", StringComparison.OrdinalIgnoreCase))
        {
            var existingRecord = await repository.GetDataSourceWithSecretAsync(normalizedScopeId, ct).ConfigureAwait(false);
            if (existingRecord is not null)
            {
                await repository.UpsertDataSourceAsync(
                    existingRecord.Value.DataSource with
                    {
                        MaxConcurrency = updated.MaxConcurrency,
                        MaxRequestsPerSecond = updated.MaxRequestsPerSecond ?? existingRecord.Value.DataSource.MaxRequestsPerSecond,
                        PolicyRevision = updated.PolicyRevision,
                        UpdatedAtUtc = _timeProvider.GetUtcNow(),
                    },
                    existingRecord.Value.EncryptedSigningSecret,
                    ct).ConfigureAwait(false);
            }
        }

        shortCache?.Invalidate(PlatformRuntimeContext.CurrentRuntimeId);

        await PlatformAuthorization.WriteAuditAsync(
            repository,
            actor,
            auditTenantId,
            action: "resource_policy.patch",
            resourceType: "resource_policy",
            resourceId: $"{normalizedScope}:{normalizedScopeId}",
            detail: new { request.MaxConcurrency, request.MaxRequestsPerSecond, request.MaxBufferedBytes, request.ExpectedRevision, updated.PolicyRevision, updated.ActiveConcurrency, updated.EnforcementState },
            ct: ct).ConfigureAwait(false);

        return updated;
    }

    public async Task<JsonElement> DrainWorkerAsync(
        PlatformPrincipal actor,
        string workerId,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.ClusterObserve);
        if (!actor.IsPlatformAdmin)
        {
            throw new PlatformForbiddenException("Only PlatformAdmin may drain cluster workers.");
        }

        IRuntimeControlGateway gw = await GetActiveGatewayAsync(ct).ConfigureAwait(false);
        JsonElement result = await gw.DrainWorkerAsync(workerId, ct).ConfigureAwait(false);
        shortCache?.Invalidate(PlatformRuntimeContext.CurrentRuntimeId);

        await PlatformAuthorization.WriteAuditAsync(
            repository,
            actor,
            actor.TenantId,
            action: "worker.drain",
            resourceType: "cluster_worker",
            resourceId: workerId,
            detail: new { workerId },
            ct: ct).ConfigureAwait(false);

        return result;
    }

    internal static Dictionary<string, bool> BuildCapabilityFlags(HostCapabilitiesDto caps, bool ecommerceEnabled) =>
        new(StringComparer.Ordinal)
        {
            ["supportsRunCatalog"] = caps.SupportsRunCatalog,
            ["supportsRunSummary"] = caps.SupportsRunSummary,
            ["supportsFailuresCatalog"] = caps.SupportsFailuresCatalog,
            ["supportsPlansCatalog"] = caps.SupportsPlansCatalog,
            ["supportsPlanExecutions"] = caps.SupportsPlanExecutions,
            ["supportsResourcesSnapshot"] = caps.SupportsResourcesSnapshot,
            ["supportsWorkerRunActivity"] = caps.SupportsWorkerActivity && caps.SupportsRunWorkers,
            ["supportsWorkerActivity"] = caps.SupportsWorkerActivity,
            ["supportsRunWorkers"] = caps.SupportsRunWorkers,
            ["supportsRunAssets"] = caps.SupportsRunAssets,
            ["supportsPackageUpload"] = caps.SupportsPackageUpload,
            ["ecommerceEnabled"] = ecommerceEnabled,
        };

    internal static JsonElement EnrichCapabilitiesJson(JsonElement original, bool ecommerceEnabled)
    {
        Dictionary<string, object?> map = new(StringComparer.Ordinal);
        HashSet<string> features = new(StringComparer.OrdinalIgnoreCase);

        if (original.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty p in original.EnumerateObject())
            {
                map[p.Name] = JsonSerializer.Deserialize<object?>(p.Value.GetRawText());
                if (string.Equals(p.Name, "features", StringComparison.OrdinalIgnoreCase) &&
                    p.Value.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement f in p.Value.EnumerateArray())
                    {
                        if (f.ValueKind == JsonValueKind.String && f.GetString() is { Length: > 0 } fv)
                        {
                            features.Add(fv);
                        }
                    }
                }
            }
        }

        map["supportsRunCatalog"] = features.Contains("runs-catalog");
        map["supportsRunSummary"] = features.Contains("runs-summary");
        map["supportsFailuresCatalog"] = features.Contains("failures-catalog");
        map["supportsPlansCatalog"] = features.Contains("plans-catalog");
        map["supportsPlanExecutions"] = features.Contains("plan-executions");
        map["supportsResourcesSnapshot"] = features.Contains("resources-snapshot");
        map["supportsWorkerRunActivity"] = features.Contains("worker-activity") && features.Contains("run-workers");
        map["supportsWorkerActivity"] = features.Contains("worker-activity");
        map["supportsRunWorkers"] = features.Contains("run-workers");
        map["supportsRunAssets"] = features.Contains("run-assets");
        map["supportsPackageUpload"] = features.Contains("package-uploads");
        map["ecommerceEnabled"] = ecommerceEnabled;

        return JsonSerializer.SerializeToElement(map);
    }

    private static async Task<HostCapabilitiesDto> TryGetCapabilitiesAsync(IRuntimeControlGateway gw, CancellationToken ct)
    {
        try
        {
            return await gw.GetCapabilitiesAsync(ct).ConfigureAwait(false);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            using JsonDocument empty = JsonDocument.Parse("{}");
            return new HostCapabilitiesDto("Maguire.Host", "unknown", "unknown", 0, "unknown", [], [], false, false, false, false, false, false, false, false, false, false, empty.RootElement.Clone());
        }
    }

    private Task<T> CachedReadAsync<T>(
        string runtimeId,
        string principalKey,
        string? tenantFilter,
        string key,
        Func<CancellationToken, Task<T>> factory,
        CancellationToken ct) =>
        shortCache is not null
            ? shortCache.GetOrCreateAsync(runtimeId, principalKey, tenantFilter, key, factory, ct: ct)
            : factory(ct);

    internal static string BuildPrincipalScopeKey(PlatformPrincipal actor) =>
        $"{actor.Role}:{actor.TenantId}:{string.Join(',', actor.Permissions.OrderBy(static p => p, StringComparer.Ordinal))}";

    private static string InferUnit(string metricName)
    {
        if (metricName.Contains("bytes", StringComparison.OrdinalIgnoreCase))
        {
            return "bytes";
        }

        if (metricName.Contains("cpu", StringComparison.OrdinalIgnoreCase) || metricName.Contains("percent", StringComparison.OrdinalIgnoreCase))
        {
            return "%";
        }

        return "count";
    }
}
