using System.Collections.Concurrent;
using System.Globalization;
using Maguire.Platform.Application.Contracts;
using Maguire.Platform.Application.Ports;
using Maguire.Platform.Domain.Entities;

namespace Maguire.Platform.Application.Services;

/// <summary>
/// Fixed-interval 1-minute <see cref="MetricBucket"/> sampler independent of viewer count.
/// Records gauges with sampleCount/last/min/max and computes monotonic counter deltas strictly per
/// <c>(runtimeId, workerId, workerIncarnation, metricName)</c>, resetting baseline on incarnation change
/// and NEVER writing <c>0</c> for missed intervals.
/// </summary>
public sealed class MetricBucketSamplerService(
    IPlatformRepository repository,
    IRuntimeGatewayProvider gatewayProvider,
    IMonitoringSettingsProvider settingsProvider,
    TimeProvider? timeProvider = null)
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private readonly ConcurrentDictionary<CounterKey, double> _counterBaselines = new();
    private int _sampling;

    public async Task<int> SampleOnceAsync(CancellationToken ct = default)
    {
        if (!settingsProvider.MetricSamplingEnabled)
        {
            return 0;
        }

        if (Interlocked.CompareExchange(ref _sampling, 1, 0) != 0)
        {
            return 0;
        }

        try
        {
            DateTimeOffset now = _timeProvider.GetUtcNow();
            DateTimeOffset bucketStart = FloorToMinuteUtc(now);
            IReadOnlyList<string> runtimeIds = await gatewayProvider.ListEnabledRuntimeIdsAsync(ct).ConfigureAwait(false);
            int bucketsWritten = 0;

            foreach (string runtimeId in runtimeIds)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    bucketsWritten += await SampleRuntimeAsync(runtimeId, bucketStart, ct).ConfigureAwait(false);
                }
                catch (Exception) when (!ct.IsCancellationRequested)
                {
                    // Never synthesize 0 buckets when a runtime is temporarily unreachable.
                }
            }

            if (settingsProvider.MetricRetentionDays > 0)
            {
                DateTimeOffset cutoff = now.AddDays(-settingsProvider.MetricRetentionDays);
                await repository.PruneMetricBucketsOlderThanAsync(cutoff, ct).ConfigureAwait(false);
            }

            return bucketsWritten;
        }
        finally
        {
            Interlocked.Exchange(ref _sampling, 0);
        }
    }

    private async Task<int> SampleRuntimeAsync(string runtimeId, DateTimeOffset bucketStart, CancellationToken ct)
    {
        IRuntimeControlGateway gateway = await gatewayProvider.GetGatewayAsync(runtimeId, ct).ConfigureAwait(false);
        HostCapabilitiesDto caps = await gateway.GetCapabilitiesAsync(ct).ConfigureAwait(false);
        int written = 0;

        // 1. Run summary gauges (if supported by Host)
        if (caps.SupportsRunSummary)
        {
            RuntimeRunsSummaryDto summary = await gateway.GetRunsSummaryAsync(ct: ct).ConfigureAwait(false);
            await RecordGaugeAsync(runtimeId, "*", "runs.active", "all", bucketStart, summary.ActiveRunCount, ct).ConfigureAwait(false);
            await RecordGaugeAsync(runtimeId, "*", "spiders.active", "all", bucketStart, summary.ActiveSpiderCount, ct).ConfigureAwait(false);
            written += 2;
        }

        // 2. Failures current gauge (if supported by Host)
        if (caps.SupportsFailuresCatalog)
        {
            RuntimeFailuresCatalogPageDto failures = await gateway.QueryFailuresAsync(
                mode: "current",
                limit: 1,
                includeSummary: true,
                ct: ct).ConfigureAwait(false);
            if (failures.Summary is not null)
            {
                await RecordGaugeAsync(runtimeId, "*", "tasks.dead_current", "all", bucketStart, failures.Summary.TotalCount, ct).ConfigureAwait(false);
                written++;
            }
        }

        // 3. Resources snapshot gauges (if supported by Host)
        if (caps.SupportsResourcesSnapshot)
        {
            RuntimeResourcesSnapshotDto snap = await gateway.GetResourcesSnapshotAsync(ct: ct).ConfigureAwait(false);
            if (snap.TotalHttpInUse.HasValue)
            {
                await RecordGaugeAsync(runtimeId, "*", "http.in_use", "all", bucketStart, snap.TotalHttpInUse.Value, ct).ConfigureAwait(false);
                written++;
            }

            if (snap.TotalHttpWaiters.HasValue)
            {
                await RecordGaugeAsync(runtimeId, "*", "http.waiters", "all", bucketStart, snap.TotalHttpWaiters.Value, ct).ConfigureAwait(false);
                written++;
            }

            if (snap.BrowserSessions is not null)
            {
                await RecordGaugeAsync(runtimeId, "*", "browser.active_sessions", "all", bucketStart, snap.BrowserSessions.ActiveSessionCount, ct).ConfigureAwait(false);
                written++;
            }

            foreach (RuntimeStageResourceSnapshotDto stage in snap.Stages)
            {
                await RecordGaugeAsync(runtimeId, "*", $"stage.{stage.Stage.ToLowerInvariant()}.in_use", stage.Stage, bucketStart, stage.InUse, ct).ConfigureAwait(false);
                written++;
            }
        }

        // 4. Workers & per-(runtimeId, workerId, incarnation) Prometheus counter deltas
        RuntimeMonitoringOverviewDto overview = await gateway.GetMonitoringOverviewAsync(ct).ConfigureAwait(false);
        int onlineWorkers = overview.Workers.Count(static w => string.Equals(w.State, "Active", StringComparison.OrdinalIgnoreCase) || string.Equals(w.State, "Online", StringComparison.OrdinalIgnoreCase));
        await RecordGaugeAsync(runtimeId, "*", "workers.online", "all", bucketStart, onlineWorkers, ct).ConfigureAwait(false);
        written++;

        // Parse monotonic counters from Prometheus text when present
        if (!string.IsNullOrWhiteSpace(overview.MetricsPrometheusText))
        {
            written += await RecordWorkerCounterDeltasAsync(runtimeId, bucketStart, overview, ct).ConfigureAwait(false);
        }

        return written;
    }

    private async Task<int> RecordWorkerCounterDeltasAsync(
        string runtimeId,
        DateTimeOffset bucketStart,
        RuntimeMonitoringOverviewDto overview,
        CancellationToken ct)
    {
        Dictionary<string, long> workerIncarnations = new(StringComparer.Ordinal);
        foreach (RuntimeWorkerSummaryDto w in overview.Workers)
        {
            workerIncarnations[w.WorkerId] = w.Incarnation;
        }

        int written = 0;
        string[] lines = overview.MetricsPrometheusText.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (string line in lines)
        {
            if (line.StartsWith('#'))
            {
                continue;
            }

            if (!TryParsePrometheusSample(line, out string metricName, out Dictionary<string, string> labels, out double value))
            {
                continue;
            }

            if (!metricName.EndsWith("_total", StringComparison.Ordinal))
            {
                continue;
            }

            if (!labels.TryGetValue("worker_id", out string? workerId) &&
                !labels.TryGetValue("worker", out workerId))
            {
                continue;
            }

            long incarnation = 0;
            if (labels.TryGetValue("incarnation", out string? rawInc) &&
                long.TryParse(rawInc, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsedInc))
            {
                incarnation = parsedInc;
            }
            else if (workerIncarnations.TryGetValue(workerId, out long knownInc))
            {
                incarnation = knownInc;
            }

            // Reset baseline if incarnation changed for this worker+metric
            CounterKey key = new(runtimeId, workerId, incarnation, metricName);
            double? delta = null;
            if (_counterBaselines.TryGetValue(key, out double previous))
            {
                if (value >= previous)
                {
                    delta = value - previous;
                }
            }
            else
            {
                // Prune stale baselines for older incarnations of the same (runtimeId, workerId, metricName)
                foreach (CounterKey existingKey in _counterBaselines.Keys)
                {
                    if (string.Equals(existingKey.RuntimeId, runtimeId, StringComparison.Ordinal) &&
                        string.Equals(existingKey.WorkerId, workerId, StringComparison.Ordinal) &&
                        string.Equals(existingKey.MetricName, metricName, StringComparison.Ordinal) &&
                        existingKey.WorkerIncarnation != incarnation)
                    {
                        _counterBaselines.TryRemove(existingKey, out _);
                    }
                }
            }

            _counterBaselines[key] = value;

            string dim = $"{workerId}@{incarnation.ToString(CultureInfo.InvariantCulture)}";
            string bucketId = BuildBucketId(runtimeId, "*", metricName, dim, bucketStart);
            await repository.UpsertMetricBucketAsync(
                new MetricBucket(
                    BucketId: bucketId,
                    RuntimeId: runtimeId,
                    TenantId: "*",
                    MetricName: metricName,
                    DimensionKey: dim,
                    BucketStartUtc: bucketStart,
                    SampleCount: 1,
                    LastValue: value,
                    MinValue: value,
                    MaxValue: value,
                    DeltaValue: delta),
                ct).ConfigureAwait(false);
            written++;
        }

        return written;
    }

    private Task RecordGaugeAsync(
        string runtimeId,
        string tenantId,
        string metricName,
        string dimensionKey,
        DateTimeOffset bucketStart,
        double value,
        CancellationToken ct)
    {
        string bucketId = BuildBucketId(runtimeId, tenantId, metricName, dimensionKey, bucketStart);
        return repository.UpsertMetricBucketAsync(
            new MetricBucket(
                BucketId: bucketId,
                RuntimeId: runtimeId,
                TenantId: tenantId,
                MetricName: metricName,
                DimensionKey: dimensionKey,
                BucketStartUtc: bucketStart,
                SampleCount: 1,
                LastValue: value,
                MinValue: value,
                MaxValue: value,
                DeltaValue: null),
            ct);
    }

    public static DateTimeOffset FloorToMinuteUtc(DateTimeOffset utc)
    {
        DateTimeOffset u = utc.ToUniversalTime();
        return new DateTimeOffset(u.Year, u.Month, u.Day, u.Hour, u.Minute, 0, TimeSpan.Zero);
    }

    public static string BuildBucketId(string runtimeId, string tenantId, string metricName, string dimensionKey, DateTimeOffset bucketStartUtc) =>
        $"{runtimeId}|{tenantId}|{metricName}|{dimensionKey}|{bucketStartUtc.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)}";

    internal static bool TryParsePrometheusSample(
        string line,
        out string metricName,
        out Dictionary<string, string> labels,
        out double value)
    {
        metricName = string.Empty;
        labels = new Dictionary<string, string>(StringComparer.Ordinal);
        value = 0;

        int braceStart = line.IndexOf('{');
        int valueIdx;
        if (braceStart >= 0)
        {
            int braceEnd = line.IndexOf('}', braceStart + 1);
            if (braceEnd < 0)
            {
                return false;
            }

            metricName = line[..braceStart].Trim();
            string rawLabels = line[(braceStart + 1)..braceEnd];
            foreach (string part in rawLabels.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                int eq = part.IndexOf('=');
                if (eq <= 0)
                {
                    continue;
                }

                string k = part[..eq].Trim();
                string v = part[(eq + 1)..].Trim().Trim('"');
                labels[k] = v;
            }

            valueIdx = braceEnd + 1;
        }
        else
        {
            int ws = line.IndexOfAny([' ', '\t']);
            if (ws <= 0)
            {
                return false;
            }

            metricName = line[..ws].Trim();
            valueIdx = ws + 1;
        }

        string rest = line[valueIdx..].Trim();
        int space = rest.IndexOfAny([' ', '\t']);
        string numPart = space >= 0 ? rest[..space] : rest;
        if (string.IsNullOrEmpty(metricName) ||
            !double.TryParse(numPart, NumberStyles.Float, CultureInfo.InvariantCulture, out value) ||
            double.IsNaN(value) ||
            double.IsInfinity(value))
        {
            return false;
        }

        return true;
    }

    private readonly record struct CounterKey(string RuntimeId, string WorkerId, long WorkerIncarnation, string MetricName);
}
