using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Maguire.Platform.Application.Contracts;
using Maguire.Platform.Application.Ports;
using Maguire.Platform.Domain.Entities;
using Maguire.Platform.Domain.Exceptions;
using Maguire.Platform.Domain.Security;

namespace Maguire.Platform.Application.Services;

public sealed class SpiderArtifactService(
    IPlatformRepository repository,
    IRuntimeControlGateway runtimeGateway,
    IRuntimeGatewayProvider? gatewayProvider = null,
    IPlatformShortCache? shortCache = null,
    string? sharedPackagesDirectory = null)
{
    private const int MaxPackageEntryCount = 4096;
    private const long MaxPackageEntryBytes = 64L * 1024L * 1024L;
    private const long MaxPackageUncompressedBytes = 256L * 1024L * 1024L;
    private const long MaxManifestBytes = 1024L * 1024L;

    private Task<IRuntimeControlGateway> GetActiveGatewayAsync(CancellationToken ct) =>
        gatewayProvider is not null
            ? gatewayProvider.GetCurrentGatewayAsync(ct)
            : Task.FromResult(runtimeGateway);

    private static readonly HashSet<string> IgnoredNoiseFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        ".DS_Store",
        "Thumbs.db",
        ".verified",
    };

    private static readonly HashSet<string> IncompleteMarkers = new(StringComparer.OrdinalIgnoreCase)
    {
        ".writing",
        ".incomplete",
        ".tmp",
    };

    private sealed record FrozenPackageInfo(
        string StagingDir,
        string FrozenArchivePath,
        string PackageId,
        string Version,
        string ContentHash,
        string SdkVersion,
        string[] SpiderIds,
        int EntryCount,
        long UncompressedBytes);

    public async Task<SpiderArtifactRegistration> DeploySpiderAsync(
        PlatformPrincipal actor,
        DeploySpiderRequest request,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.SpidersDeploy);
        string tenantId = PlatformAuthorization.ResolveAuthorizedTenant(actor, request.TenantId);

        if (string.IsNullOrWhiteSpace(request.SourcePath))
        {
            throw new PlatformValidationException("SourcePath is required.");
        }

        string sourcePath = request.SourcePath.Trim();
        FrozenPackageInfo frozen = await InspectAndFreezeImmutablePackageOrThrowAsync(sourcePath, ct).ConfigureAwait(false);

        try
        {
            string runtimeId = PlatformRuntimeContext.CurrentRuntimeId;
            string artifactId = BuildArtifactId(runtimeId, frozen.PackageId, frozen.Version);
            DateTimeOffset now = DateTimeOffset.UtcNow;
            SpiderArtifactRegistration reservation = new(
                ArtifactId: artifactId,
                TenantId: tenantId,
                PackageId: frozen.PackageId,
                Version: frozen.Version,
                ContentHash: frozen.ContentHash,
                SpiderId: frozen.SpiderIds[0],
                SourcePath: sourcePath,
                LifecycleState: "Reserving",
                IsDefaultActive: false,
                Revision: 0,
                RegisteredBy: actor.Username,
                CreatedAtUtc: now,
                UpdatedAtUtc: now,
                RuntimeId: runtimeId,
                SpiderIds: frozen.SpiderIds);

            bool createdNewReservation = await repository
                .ReserveSpiderPackageVersionAsync(reservation, ct)
                .ConfigureAwait(false);

            try
            {
                IRuntimeControlGateway gw = await GetActiveGatewayAsync(ct).ConfigureAwait(false);
                RuntimeSpiderVersionDto installed = await gw.InstallSpiderAsync(
                    frozen.FrozenArchivePath,
                    request.Activate,
                    request.ActivationMode,
                    ct).ConfigureAwait(false);

                if (!string.Equals(installed.PackageId, frozen.PackageId, StringComparison.Ordinal) ||
                    !string.Equals(installed.Version, frozen.Version, StringComparison.Ordinal))
                {
                    throw new PlatformValidationException(
                        $"Installed package identity '{installed.PackageId}@{installed.Version}' mismatches verified manifest '{frozen.PackageId}@{frozen.Version}'.");
                }

                if (installed.ContentHash.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(installed.ContentHash, frozen.ContentHash, StringComparison.OrdinalIgnoreCase))
                {
                    throw new PlatformValidationException(
                        $"Installed package content hash '{installed.ContentHash}' mismatches verified digest '{frozen.ContentHash}'.");
                }

                DateTimeOffset updatedAt = DateTimeOffset.UtcNow;
                string primarySpiderId = installed.SpiderIds.FirstOrDefault() ?? frozen.SpiderIds[0];
                DateTimeOffset createdAt = now;
                if (!createdNewReservation)
                {
                    IReadOnlyList<SpiderArtifactRegistration> existingList = await repository
                        .ListSpiderArtifactsForRuntimeAsync(runtimeId, tenantId, ct)
                        .ConfigureAwait(false);
                    SpiderArtifactRegistration? existing = existingList.FirstOrDefault(r =>
                        string.Equals(r.ArtifactId, artifactId, StringComparison.Ordinal));
                    if (existing is not null)
                    {
                        createdAt = existing.CreatedAtUtc;
                    }
                }

                SpiderArtifactRegistration registration = new(
                    ArtifactId: artifactId,
                    TenantId: tenantId,
                    PackageId: installed.PackageId,
                    Version: installed.Version,
                    ContentHash: installed.ContentHash,
                    SpiderId: primarySpiderId,
                    SourcePath: sourcePath,
                    LifecycleState: installed.State,
                    IsDefaultActive: installed.IsDefaultActive,
                    Revision: installed.Revision,
                    RegisteredBy: actor.Username,
                    CreatedAtUtc: createdAt,
                    UpdatedAtUtc: updatedAt,
                    RuntimeId: runtimeId,
                    SpiderIds: installed.SpiderIds.Count > 0 ? installed.SpiderIds : frozen.SpiderIds);

                await repository.UpsertSpiderArtifactAsync(registration, ct).ConfigureAwait(false);
                shortCache?.Invalidate(runtimeId, tenantId);
                await PlatformAuthorization.WriteAuditAsync(
                    repository,
                    actor,
                    tenantId,
                    action: "spider.deploy",
                    resourceType: "platform_spider_artifact",
                    resourceId: registration.ArtifactId,
                    detail: new
                    {
                        registration.PackageId,
                        registration.Version,
                        registration.ContentHash,
                        registration.SpiderId,
                        SpiderIds = registration.SpiderIds,
                        registration.LifecycleState,
                        request.Activate,
                    },
                    ct: ct).ConfigureAwait(false);

                return registration;
            }
            catch
            {
                if (createdNewReservation)
                {
                    try
                    {
                        await repository
                            .RollbackSpiderReservationIfPendingAsync(artifactId, tenantId, CancellationToken.None)
                            .ConfigureAwait(false);
                    }
                    catch
                    {
                    }
                }

                throw;
            }
        }
        finally
        {
            TryDeleteDirectory(frozen.StagingDir);
        }
    }

    public async Task<PackagePreviewDto> PreviewPackageAsync(
        PlatformPrincipal actor,
        Stream packageStream,
        string fileName,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.SpidersDeploy);
        ArgumentNullException.ThrowIfNull(packageStream);

        FrozenPackageInfo frozen = await InspectAndFreezeStreamOrThrowAsync(packageStream, fileName, ct).ConfigureAwait(false);
        try
        {
            return new PackagePreviewDto(
                frozen.PackageId,
                frozen.Version,
                frozen.ContentHash,
                frozen.SdkVersion,
                frozen.SpiderIds,
                frozen.EntryCount,
                frozen.UncompressedBytes);
        }
        finally
        {
            TryDeleteDirectory(frozen.StagingDir);
        }
    }

    public async Task<SpiderArtifactRegistration> UploadPackageAsync(
        PlatformPrincipal actor,
        Stream packageStream,
        string fileName,
        string? requestedTenantId = null,
        bool activate = false,
        string? activationMode = null,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.SpidersDeploy);
        string tenantId = PlatformAuthorization.ResolveAuthorizedTenant(actor, requestedTenantId);
        string runtimeId = PlatformRuntimeContext.CurrentRuntimeId;
        ArgumentNullException.ThrowIfNull(packageStream);

        FrozenPackageInfo frozen = await InspectAndFreezeStreamOrThrowAsync(packageStream, fileName, ct).ConfigureAwait(false);
        try
        {
            string artifactId = BuildArtifactId(runtimeId, frozen.PackageId, frozen.Version);
            DateTimeOffset now = DateTimeOffset.UtcNow;
            SpiderArtifactRegistration reservation = new(
                ArtifactId: artifactId,
                TenantId: tenantId,
                PackageId: frozen.PackageId,
                Version: frozen.Version,
                ContentHash: frozen.ContentHash,
                SpiderId: frozen.SpiderIds[0],
                SourcePath: $"upload:{Path.GetFileName(string.IsNullOrWhiteSpace(fileName) ? "package.spider" : fileName)}",
                LifecycleState: "Reserving",
                IsDefaultActive: false,
                Revision: 0,
                RegisteredBy: actor.Username,
                CreatedAtUtc: now,
                UpdatedAtUtc: now,
                RuntimeId: runtimeId,
                SpiderIds: frozen.SpiderIds);

            bool createdNewReservation = await repository
                .ReserveSpiderPackageVersionAsync(reservation, ct)
                .ConfigureAwait(false);

            string? copiedSharedPath = null;
            try
            {
                IRuntimeControlGateway gw = await GetActiveGatewayAsync(ct).ConfigureAwait(false);
                RuntimeSpiderVersionDto installed;
                string persistedSourcePath;

                // Shared path preferred when explicitly configured and reachable by local Host; otherwise F06 upload endpoint.
                if (!string.IsNullOrWhiteSpace(sharedPackagesDirectory) && Directory.Exists(sharedPackagesDirectory))
                {
                    string safeName = $"{frozen.PackageId}-{frozen.Version}-{Guid.NewGuid():N}.spider";
                    string sharedPath = Path.Combine(Path.GetFullPath(sharedPackagesDirectory), safeName);
                    File.Copy(frozen.FrozenArchivePath, sharedPath, overwrite: false);
                    copiedSharedPath = sharedPath;
                    persistedSourcePath = sharedPath;
                    installed = await gw.InstallSpiderAsync(sharedPath, activate, activationMode, ct).ConfigureAwait(false);
                }
                else
                {
                    HostCapabilitiesDto caps = await gw.GetCapabilitiesAsync(ct).ConfigureAwait(false);
                    if (!caps.SupportsPackageUpload)
                    {
                        throw new PlatformValidationException(
                            "Connected Maguire.Host does not enable 'package-uploads' and no shared packages directory is configured. " +
                            "Enable EnablePackageUploads on the Host or use controlled shared-path installation (POST /api/platform/v1/spiders).");
                    }

                    await using FileStream uploadFs = new(frozen.FrozenArchivePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                    installed = await gw.UploadSpiderPackageAsync(
                        uploadFs,
                        Path.GetFileName(string.IsNullOrWhiteSpace(fileName) ? $"{frozen.PackageId}-{frozen.Version}.spider" : fileName),
                        activate,
                        activationMode,
                        ct).ConfigureAwait(false);
                    persistedSourcePath = reservation.SourcePath;
                }

                if (!string.Equals(installed.PackageId, frozen.PackageId, StringComparison.Ordinal) ||
                    !string.Equals(installed.Version, frozen.Version, StringComparison.Ordinal))
                {
                    throw new PlatformValidationException(
                        $"Uploaded package identity '{installed.PackageId}@{installed.Version}' mismatches verified manifest '{frozen.PackageId}@{frozen.Version}'.");
                }

                if (installed.ContentHash.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(installed.ContentHash, frozen.ContentHash, StringComparison.OrdinalIgnoreCase))
                {
                    throw new PlatformValidationException(
                        $"Uploaded package content hash '{installed.ContentHash}' mismatches verified digest '{frozen.ContentHash}'.");
                }

                DateTimeOffset createdAt = now;
                if (!createdNewReservation)
                {
                    IReadOnlyList<SpiderArtifactRegistration> existingList = await repository
                        .ListSpiderArtifactsForRuntimeAsync(runtimeId, tenantId, ct)
                        .ConfigureAwait(false);
                    SpiderArtifactRegistration? existing = existingList.FirstOrDefault(r =>
                        string.Equals(r.ArtifactId, artifactId, StringComparison.Ordinal));
                    if (existing is not null)
                    {
                        createdAt = existing.CreatedAtUtc;
                    }
                }

                string[] effectiveSpiders = installed.SpiderIds.Count > 0
                    ? installed.SpiderIds.ToArray()
                    : frozen.SpiderIds;

                SpiderArtifactRegistration registration = new(
                    ArtifactId: artifactId,
                    TenantId: tenantId,
                    PackageId: installed.PackageId,
                    Version: installed.Version,
                    ContentHash: installed.ContentHash,
                    SpiderId: effectiveSpiders[0],
                    SourcePath: persistedSourcePath,
                    LifecycleState: installed.State,
                    IsDefaultActive: installed.IsDefaultActive,
                    Revision: installed.Revision,
                    RegisteredBy: actor.Username,
                    CreatedAtUtc: createdAt,
                    UpdatedAtUtc: DateTimeOffset.UtcNow,
                    RuntimeId: runtimeId,
                    SpiderIds: effectiveSpiders);

                await repository.UpsertSpiderArtifactAsync(registration, ct).ConfigureAwait(false);
                shortCache?.Invalidate(runtimeId, tenantId);

                await PlatformAuthorization.WriteAuditAsync(
                    repository,
                    actor,
                    tenantId,
                    action: "package.upload",
                    resourceType: "platform_spider_artifact",
                    resourceId: registration.ArtifactId,
                    detail: new { registration.PackageId, registration.Version, registration.ContentHash, SpiderIds = effectiveSpiders, activate, registration.LifecycleState },
                    ct: ct).ConfigureAwait(false);

                return registration;
            }
            catch
            {
                TryDeleteFile(copiedSharedPath);
                if (createdNewReservation)
                {
                    try
                    {
                        await repository.RollbackSpiderReservationIfPendingAsync(artifactId, tenantId, CancellationToken.None).ConfigureAwait(false);
                    }
                    catch
                    {
                    }
                }

                throw;
            }
        }
        finally
        {
            TryDeleteDirectory(frozen.StagingDir);
        }
    }

    public async Task<LogicalSpiderCatalogResponseDto> GetLogicalSpiderCatalogAsync(
        PlatformPrincipal actor,
        string? requestedTenantId = null,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.SpidersRead);
        string runtimeId = PlatformRuntimeContext.CurrentRuntimeId;
        string? tenantFilter = PlatformAuthorization.ResolveAuthorizedTenantFilter(actor, requestedTenantId);
        IRuntimeControlGateway gw = await GetActiveGatewayAsync(ct).ConfigureAwait(false);
        DateTimeOffset now = DateTimeOffset.UtcNow;

        IReadOnlyList<RuntimeSpiderVersionDto> hostVersions = await gw.ListSpidersAsync(null, ct).ConfigureAwait(false);
        IReadOnlyList<SpiderArtifactRegistration> registrations = await repository
            .ListSpiderArtifactsForRuntimeAsync(runtimeId, tenantFilter, ct)
            .ConfigureAwait(false);

        // Determine authorized package versions (for non-admin, strictly intersect local tenant registrations)
        List<(RuntimeSpiderVersionDto Version, string Source)> visibleVersions = [];
        if (actor.IsPlatformAdmin)
        {
            Dictionary<string, SpiderArtifactRegistration> regMap = registrations
                .GroupBy(static r => $"{r.PackageId}@{r.Version}", StringComparer.Ordinal)
                .ToDictionary(static g => g.Key, static g => g.First(), StringComparer.Ordinal);
            foreach (RuntimeSpiderVersionDto hv in hostVersions)
            {
                string key = $"{hv.PackageId}@{hv.Version}";
                string source = regMap.TryGetValue(key, out SpiderArtifactRegistration? reg)
                    ? (reg.SourcePath.StartsWith("upload:", StringComparison.OrdinalIgnoreCase) ? "upload" : "path")
                    : "host";
                visibleVersions.Add((hv, source));
            }
        }
        else
        {
            HashSet<string> allowedKeys = new(
                registrations.Select(static r => $"{r.PackageId}@{r.Version}"),
                StringComparer.Ordinal);
            foreach (RuntimeSpiderVersionDto hv in hostVersions)
            {
                if (allowedKeys.Contains($"{hv.PackageId}@{hv.Version}"))
                {
                    SpiderArtifactRegistration reg = registrations.First(r =>
                        string.Equals(r.PackageId, hv.PackageId, StringComparison.Ordinal) &&
                        string.Equals(r.Version, hv.Version, StringComparison.Ordinal));
                    visibleVersions.Add((hv, reg.SourcePath.StartsWith("upload:", StringComparison.OrdinalIgnoreCase) ? "upload" : "path"));
                }
            }
        }

        // Group strictly by logical spiderId across all versions (P02: 1 pkg * 3 versions * 2 spiders = 2 catalog rows!)
        Dictionary<string, (string PackageId, string Source, List<SpiderVersionRefDto> Versions)> logicalMap = new(StringComparer.Ordinal);
        foreach ((RuntimeSpiderVersionDto hv, string source) in visibleVersions)
        {
            IReadOnlyList<string> spiderIds = hv.SpiderIds;
            if (spiderIds.Count == 0)
            {
                continue;
            }

            SpiderVersionRefDto verRef = new(hv.PackageId, hv.Version, hv.ContentHash, hv.State, hv.IsDefaultActive, hv.Revision, hv.UpdatedAtUtc);
            foreach (string rawSid in spiderIds)
            {
                if (string.IsNullOrWhiteSpace(rawSid))
                {
                    continue;
                }

                string sid = rawSid.Trim();
                if (!logicalMap.TryGetValue(sid, out var entry))
                {
                    entry = (hv.PackageId, source, []);
                    logicalMap[sid] = entry;
                }

                if (!entry.Versions.Any(v => string.Equals(v.Version, verRef.Version, StringComparison.Ordinal) && string.Equals(v.PackageId, verRef.PackageId, StringComparison.Ordinal)))
                {
                    entry.Versions.Add(verRef);
                }
            }
        }

        // Enrich with F01 summary, F04 worker counts, and F02 next scheduled plan fire
        string coverage = "complete";
        Dictionary<string, RuntimeSpiderRunSummaryDto> runBySpider = new(StringComparer.Ordinal);
        Dictionary<string, HashSet<string>> workersBySpider = new(StringComparer.Ordinal);
        Dictionary<string, (DateTimeOffset NextFire, string PlanId)> nextPlanBySpider = new(StringComparer.Ordinal);

        HostCapabilitiesDto? caps = null;
        try
        {
            caps = await gw.GetCapabilitiesAsync(ct).ConfigureAwait(false);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            coverage = "legacy-id-only";
        }

        if (caps is { SupportsRunSummary: true } && logicalMap.Count > 0)
        {
            try
            {
                RuntimeRunsSummaryDto summary = await gw.GetRunsSummaryAsync(
                    tenantId: tenantFilter,
                    spiderIds: actor.IsPlatformAdmin ? null : logicalMap.Keys.ToArray(),
                    ct: ct).ConfigureAwait(false);
                foreach (RuntimeSpiderRunSummaryDto s in summary.Spiders)
                {
                    runBySpider[s.SpiderId] = s;
                }

                if (!string.Equals(summary.Coverage, "complete", StringComparison.OrdinalIgnoreCase))
                {
                    coverage = summary.Coverage;
                }
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                coverage = "partial";
            }
        }
        else if (caps is not { SupportsRunSummary: true })
        {
            coverage = "legacy-id-only";
        }

        if (caps is { SupportsWorkerActivity: true })
        {
            try
            {
                RuntimeMonitoringOverviewDto overview = await gw.GetMonitoringOverviewAsync(ct).ConfigureAwait(false);
                foreach (RuntimeWorkerSummaryDto w in overview.Workers)
                {
                    RuntimeWorkerActivityResponseDto? act = await gw.GetWorkerActivityAsync(w.WorkerId, ct: ct).ConfigureAwait(false);
                    if (act is null)
                    {
                        continue;
                    }

                    foreach (RuntimeWorkerActivityRowDto row in act.Activities)
                    {
                        if (!actor.IsPlatformAdmin && !string.Equals(row.TenantId, actor.TenantId, StringComparison.Ordinal))
                        {
                            continue;
                        }

                        if (!workersBySpider.TryGetValue(row.SpiderId, out HashSet<string>? set))
                        {
                            set = new HashSet<string>(StringComparer.Ordinal);
                            workersBySpider[row.SpiderId] = set;
                        }

                        set.Add($"{w.WorkerId}@{w.Incarnation}");
                    }
                }
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
            }
        }

        if (caps is { SupportsPlansCatalog: true })
        {
            try
            {
                RuntimePlansCatalogPageDto plans = await gw.QueryPlansAsync(tenantId: tenantFilter, enabled: true, limit: 200, ct: ct).ConfigureAwait(false);
                foreach (RuntimePlanCatalogItemDto p in plans.Items)
                {
                    if (!p.NextFireAtUtc.HasValue)
                    {
                        continue;
                    }

                    if (!nextPlanBySpider.TryGetValue(p.SpiderId, out var existing) || p.NextFireAtUtc.Value < existing.NextFire)
                    {
                        nextPlanBySpider[p.SpiderId] = (p.NextFireAtUtc.Value, p.PlanId);
                    }
                }
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
            }
        }

        List<LogicalSpiderCatalogItemDto> items = [];
        foreach ((string spiderId, var entry) in logicalMap.OrderBy(static kv => kv.Key, StringComparer.Ordinal))
        {
            SpiderVersionRefDto[] orderedVersions = entry.Versions
                .OrderByDescending(static v => v.IsDefaultActive)
                .ThenByDescending(static v => v.UpdatedAtUtc)
                .ToArray();
            string? defaultVer = orderedVersions.FirstOrDefault(static v => v.IsDefaultActive)?.Version ?? orderedVersions.FirstOrDefault()?.Version;
            runBySpider.TryGetValue(spiderId, out RuntimeSpiderRunSummaryDto? rs);
            int? workerCount = caps is { SupportsWorkerActivity: true }
                ? (workersBySpider.TryGetValue(spiderId, out HashSet<string>? wSet) ? wSet.Count : 0)
                : null;
            (DateTimeOffset NextFire, string PlanId)? nextPlan = nextPlanBySpider.TryGetValue(spiderId, out var np) ? np : null;

            items.Add(new LogicalSpiderCatalogItemDto(
                RuntimeId: runtimeId,
                SpiderId: spiderId,
                PackageId: entry.PackageId,
                DefaultVersion: defaultVer,
                Versions: orderedVersions,
                Source: entry.Source,
                ActiveRunCount: rs?.ActiveRunCount ?? (caps is { SupportsRunSummary: true } ? 0 : null),
                PausedRunCount: rs?.PausedRunCount ?? (caps is { SupportsRunSummary: true } ? 0 : null),
                TotalRunCount: rs?.TotalRunCount ?? (caps is { SupportsRunSummary: true } ? 0 : null),
                ParticipatingWorkerCount: workerCount,
                LastStartedAtUtc: rs?.LastStartedAtUtc,
                LastSucceededTerminalAtUtc: rs?.LastSucceededTerminalAtUtc,
                NextScheduledFireAtUtc: nextPlan?.NextFire,
                NextPlanId: nextPlan?.PlanId,
                Coverage: coverage));
        }

        return new LogicalSpiderCatalogResponseDto(runtimeId, items, now, coverage);
    }

    public async Task<PackagesMatrixResponseDto> GetPackagesMatrixAsync(
        PlatformPrincipal actor,
        string? packageId = null,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.SpidersRead);
        string runtimeId = PlatformRuntimeContext.CurrentRuntimeId;
        IRuntimeControlGateway gw = await GetActiveGatewayAsync(ct).ConfigureAwait(false);
        DateTimeOffset now = DateTimeOffset.UtcNow;

        IReadOnlyList<RuntimeSpiderVersionDto> versions = await ListSpidersAsync(actor, packageId, ct).ConfigureAwait(false);
        string coverage = "versions-only";
        List<RuntimeWorkerSummaryDto> observedWorkers = [];
        Dictionary<string, List<RuntimeWorkerPluginStatusDto>> pluginsByWorkerKey = new(StringComparer.Ordinal);

        try
        {
            HostCapabilitiesDto caps = await gw.GetCapabilitiesAsync(ct).ConfigureAwait(false);
            RuntimeMonitoringOverviewDto overview = await gw.GetMonitoringOverviewAsync(ct).ConfigureAwait(false);
            observedWorkers.AddRange(overview.Workers);

            if (caps.SupportsWorkerActivity)
            {
                coverage = "complete";
                foreach (RuntimeWorkerSummaryDto w in observedWorkers)
                {
                    try
                    {
                        RuntimeWorkerActivityResponseDto? act = await gw.GetWorkerActivityAsync(w.WorkerId, ct: ct).ConfigureAwait(false);
                        if (act is not null)
                        {
                            pluginsByWorkerKey[$"{w.WorkerId}@{w.Incarnation}"] = act.Plugins.ToList();
                        }
                        else
                        {
                            coverage = "partial";
                        }
                    }
                    catch (Exception) when (!ct.IsCancellationRequested)
                    {
                        coverage = "partial";
                    }
                }
            }
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
        }

        List<PackageMatrixItemDto> items = [];
        foreach (RuntimeSpiderVersionDto v in versions)
        {
            List<PackageWorkerStatusDto> workerStatuses = new(observedWorkers.Count);
            int loadedCount = 0;
            int failedCount = 0;
            foreach (RuntimeWorkerSummaryDto w in observedWorkers)
            {
                string wk = $"{w.WorkerId}@{w.Incarnation}";
                RuntimeWorkerPluginStatusDto? matchedPlugin = pluginsByWorkerKey.TryGetValue(wk, out var plugins)
                    ? plugins.FirstOrDefault(p =>
                        string.Equals(p.PackageId, v.PackageId, StringComparison.Ordinal) &&
                        string.Equals(p.Version, v.Version, StringComparison.Ordinal))
                    : null;

                string loadState = matchedPlugin?.State ?? "Unknown";
                if (string.Equals(loadState, "Loaded", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(loadState, "Active", StringComparison.OrdinalIgnoreCase))
                {
                    loadedCount++;
                }
                else if (loadState.Contains("Fail", StringComparison.OrdinalIgnoreCase) ||
                         loadState.Contains("Error", StringComparison.OrdinalIgnoreCase))
                {
                    failedCount++;
                }

                workerStatuses.Add(new PackageWorkerStatusDto(
                    w.WorkerId,
                    w.Incarnation,
                    w.State,
                    loadState,
                    matchedPlugin?.SanitizedError,
                    matchedPlugin?.ConfirmedAtUtc));
            }

            items.Add(new PackageMatrixItemDto(
                RuntimeId: runtimeId,
                PackageId: v.PackageId,
                Version: v.Version,
                ContentHash: v.ContentHash,
                SdkVersion: v.SdkVersion,
                SpiderIds: v.SpiderIds,
                LifecycleState: v.State,
                IsDefaultActive: v.IsDefaultActive,
                Revision: v.Revision,
                UpdatedAtUtc: v.UpdatedAtUtc,
                ObservedWorkerCount: observedWorkers.Count,
                LoadedWorkerCount: loadedCount,
                FailedWorkerCount: failedCount,
                Workers: workerStatuses,
                Coverage: coverage));
        }

        return new PackagesMatrixResponseDto(runtimeId, items, observedWorkers.Count, now, coverage);
    }

    public async Task<IReadOnlyList<RuntimeSpiderVersionDto>> ListSpidersAsync(
        PlatformPrincipal actor,
        string? packageId = null,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.SpidersRead);
        IRuntimeControlGateway gw = await GetActiveGatewayAsync(ct).ConfigureAwait(false);
        IReadOnlyList<RuntimeSpiderVersionDto> runtimeSpiders = await gw.ListSpidersAsync(packageId, ct).ConfigureAwait(false);
        if (actor.IsPlatformAdmin)
        {
            return runtimeSpiders;
        }

        IReadOnlyList<SpiderArtifactRegistration> tenantArtifacts = await repository
            .ListSpiderArtifactsForRuntimeAsync(PlatformRuntimeContext.CurrentRuntimeId, actor.TenantId, ct)
            .ConfigureAwait(false);

        return runtimeSpiders
            .Where(s => tenantArtifacts.Any(a =>
                string.Equals(a.PackageId, s.PackageId, StringComparison.Ordinal) &&
                string.Equals(a.Version, s.Version, StringComparison.Ordinal)))
            .ToArray();
    }

    public async Task<RuntimeSpiderOperationsDto> GetSpiderOperationsAsync(
        PlatformPrincipal actor,
        string spiderId,
        string? version = null,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.SpidersRead);
        if (!actor.IsPlatformAdmin)
        {
            string? trimmedVersion = string.IsNullOrWhiteSpace(version) ? null : version.Trim();
            IReadOnlyList<SpiderArtifactRegistration> allArtifacts = await repository
                .ListSpiderArtifactsForRuntimeAsync(PlatformRuntimeContext.CurrentRuntimeId, null, ct)
                .ConfigureAwait(false);
            SpiderArtifactRegistration[] matches = allArtifacts
                .Where(r =>
                    (string.Equals(r.PackageId, spiderId, StringComparison.Ordinal) ||
                     string.Equals(r.SpiderId, spiderId, StringComparison.Ordinal) ||
                     (r.SpiderIds is not null && r.SpiderIds.Contains(spiderId, StringComparer.Ordinal))) &&
                    (trimmedVersion is null || string.Equals(r.Version, trimmedVersion, StringComparison.Ordinal)))
                .ToArray();

            if (matches.Length == 0)
            {
                throw new PlatformNotFoundException($"Spider '{spiderId}' was not found.");
            }

            if (!matches.Any(m => string.Equals(m.TenantId, actor.TenantId, StringComparison.Ordinal)))
            {
                throw new PlatformForbiddenException($"Spider '{spiderId}' belongs to another tenant.");
            }
        }

        IRuntimeControlGateway gw = await GetActiveGatewayAsync(ct).ConfigureAwait(false);
        return await gw.GetSpiderOperationsAsync(spiderId, version, ct).ConfigureAwait(false);
    }

    public async Task<RuntimeSpiderVersionControlResultDto> ControlSpiderVersionAsync(
        PlatformPrincipal actor,
        string spiderId,
        string version,
        string action,
        ControlSpiderVersionRequest? request,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.SpidersDeploy);

        IReadOnlyList<SpiderArtifactRegistration> allArtifacts = await repository
            .ListSpiderArtifactsForRuntimeAsync(PlatformRuntimeContext.CurrentRuntimeId, null, ct)
            .ConfigureAwait(false);
        SpiderArtifactRegistration? matched = allArtifacts.FirstOrDefault(r =>
            (string.Equals(r.PackageId, spiderId, StringComparison.Ordinal) ||
             string.Equals(r.SpiderId, spiderId, StringComparison.Ordinal) ||
             (r.SpiderIds is not null && r.SpiderIds.Contains(spiderId, StringComparer.Ordinal))) &&
            string.Equals(r.Version, version, StringComparison.Ordinal));

        if (matched is null && !actor.IsPlatformAdmin)
        {
            throw new PlatformNotFoundException($"Spider '{spiderId}' version '{version}' was not found.");
        }

        if (matched is not null &&
            !actor.IsPlatformAdmin &&
            !string.Equals(matched.TenantId, actor.TenantId, StringComparison.Ordinal))
        {
            throw new PlatformForbiddenException($"Spider '{spiderId}' version '{version}' belongs to another tenant.");
        }

        IRuntimeControlGateway gw = await GetActiveGatewayAsync(ct).ConfigureAwait(false);
        RuntimeSpiderVersionControlResultDto result = await gw.ControlSpiderVersionAsync(
            spiderId,
            version,
            action,
            request?.ActivationMode,
            request?.Reason,
            ct).ConfigureAwait(false);

        if (matched is not null)
        {
            await repository.UpsertSpiderArtifactAsync(
                matched with
                {
                    LifecycleState = result.State,
                    IsDefaultActive = result.IsDefaultActive,
                    Revision = result.Revision,
                    UpdatedAtUtc = DateTimeOffset.UtcNow,
                },
                ct).ConfigureAwait(false);
        }

        shortCache?.Invalidate(PlatformRuntimeContext.CurrentRuntimeId, matched?.TenantId);

        string auditTenantId = matched?.TenantId ?? actor.TenantId;
        await PlatformAuthorization.WriteAuditAsync(
            repository,
            actor,
            auditTenantId,
            action: $"spider.{action}",
            resourceType: "platform_spider_artifact",
            resourceId: $"{result.PackageId}@{result.Version}",
            detail: new { result.OperationId, result.State, result.IsDefaultActive, result.Revision },
            ct: ct).ConfigureAwait(false);

        return result;
    }

    private static async Task<FrozenPackageInfo> InspectAndFreezeStreamOrThrowAsync(
        Stream packageStream,
        string fileName,
        CancellationToken ct)
    {
        string stagingDir = Path.Combine(Path.GetTempPath(), $"maguire_plat_pkg_{Guid.NewGuid():N}");
        Directory.CreateDirectory(stagingDir);
        string frozenArchivePath = Path.Combine(stagingDir, "package.spider");
        string safeLabel = string.IsNullOrWhiteSpace(fileName) ? "upload.spider" : Path.GetFileName(fileName);

        try
        {
            await using (FileStream dst = new(frozenArchivePath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await CopyBoundedAsync(packageStream, dst, MaxPackageUncompressedBytes, safeLabel, ct).ConfigureAwait(false);
            }

            return InspectFrozenArchive(stagingDir, frozenArchivePath);
        }
        catch (PlatformValidationException)
        {
            TryDeleteDirectory(stagingDir);
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            TryDeleteDirectory(stagingDir);
            throw new PlatformValidationException($"Invalid or unreadable spider package '{safeLabel}': {ex.Message}");
        }
    }

    private static async Task<FrozenPackageInfo> InspectAndFreezeImmutablePackageOrThrowAsync(
        string sourcePath,
        CancellationToken ct)
    {
        string stagingDir = Path.Combine(Path.GetTempPath(), $"maguire_plat_pkg_{Guid.NewGuid():N}");
        Directory.CreateDirectory(stagingDir);
        string frozenArchivePath = Path.Combine(stagingDir, "package.spider");

        try
        {
            if (File.Exists(sourcePath))
            {
                await using (FileStream src = new(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                await using (FileStream dst = new(frozenArchivePath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    await CopyBoundedAsync(src, dst, MaxPackageUncompressedBytes, sourcePath, ct).ConfigureAwait(false);
                }

                return InspectFrozenArchive(stagingDir, frozenArchivePath);
            }

            if (Directory.Exists(sourcePath))
            {
                FreezeDirectoryIntoArchive(sourcePath, frozenArchivePath, ct);
                return InspectFrozenArchive(stagingDir, frozenArchivePath);
            }

            throw new PlatformValidationException($"Spider package source '{sourcePath}' does not exist.");
        }
        catch (PlatformValidationException)
        {
            TryDeleteDirectory(stagingDir);
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            TryDeleteDirectory(stagingDir);
            throw new PlatformValidationException($"Invalid or unreadable spider package '{sourcePath}': {ex.Message}");
        }
    }

    private static async Task CopyBoundedAsync(
        Stream source,
        Stream destination,
        long maxBytes,
        string sourcePath,
        CancellationToken ct)
    {
        byte[] buffer = new byte[64 * 1024];
        long total = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > maxBytes)
            {
                throw new PlatformValidationException($"Spider package '{sourcePath}' exceeds maximum allowed archive size.");
            }

            await destination.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
        }

        if (total == 0)
        {
            throw new PlatformValidationException($"Spider package '{sourcePath}' is empty.");
        }
    }

    private static void FreezeDirectoryIntoArchive(string sourceDirectory, string frozenArchivePath, CancellationToken ct)
    {
        string rootFull = EnsureTrailingSeparator(Path.GetFullPath(sourceDirectory));
        foreach (string dir in Directory.EnumerateDirectories(rootFull, "*", SearchOption.AllDirectories))
        {
            ct.ThrowIfCancellationRequested();
            EnsureNoSymlinkEscape(rootFull, dir);
        }

        List<(string RelativePath, string FullPath)> entries = [];
        long totalBytes = 0;
        foreach (string filePath in Directory.EnumerateFiles(rootFull, "*", SearchOption.AllDirectories))
        {
            ct.ThrowIfCancellationRequested();
            EnsureNoSymlinkEscape(rootFull, filePath);

            string fileName = Path.GetFileName(filePath);
            if (IsIncompleteMarker(fileName))
            {
                throw new PlatformValidationException($"Spider package directory '{sourceDirectory}' contains incomplete marker '{fileName}'.");
            }

            if (IgnoredNoiseFiles.Contains(fileName))
            {
                continue;
            }

            string rel = NormalizeAndValidateRelativePath(Path.GetRelativePath(rootFull, filePath));
            long len = new FileInfo(filePath).Length;
            if (len > MaxPackageEntryBytes)
            {
                throw new PlatformValidationException($"Package entry '{rel}' exceeds MaxEntryBytes.");
            }

            totalBytes += len;
            if (totalBytes > MaxPackageUncompressedBytes)
            {
                throw new PlatformValidationException("Spider package exceeds MaxUncompressedBytes.");
            }

            entries.Add((rel, filePath));
            if (entries.Count > MaxPackageEntryCount)
            {
                throw new PlatformValidationException("Spider package exceeds MaxEntryCount.");
            }
        }

        entries.Sort(static (a, b) => StringComparer.Ordinal.Compare(a.RelativePath, b.RelativePath));

        using FileStream outFs = new(frozenArchivePath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using ZipArchive archive = new(outFs, ZipArchiveMode.Create, leaveOpen: false);
        foreach ((string rel, string fullPath) in entries)
        {
            ct.ThrowIfCancellationRequested();
            ZipArchiveEntry entry = archive.CreateEntry(rel, CompressionLevel.Fastest);
            using Stream entryStream = entry.Open();
            using FileStream srcFs = new(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            srcFs.CopyTo(entryStream);
        }
    }

    private static FrozenPackageInfo InspectFrozenArchive(string stagingDir, string frozenArchivePath)
    {
        using FileStream fs = new(frozenArchivePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using ZipArchive archive = new(fs, ZipArchiveMode.Read, leaveOpen: false);

        List<(string RelativePath, ZipArchiveEntry Entry)> entries = [];
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
            {
                continue;
            }

            string fileName = Path.GetFileName(entry.FullName);
            if (IsIncompleteMarker(fileName))
            {
                throw new PlatformValidationException($"Spider package contains incomplete staging marker '{fileName}'.");
            }

            if (IgnoredNoiseFiles.Contains(fileName))
            {
                continue;
            }

            string normalized = NormalizeAndValidateRelativePath(entry.FullName);
            entries.Add((normalized, entry));
            if (entries.Count > MaxPackageEntryCount)
            {
                throw new PlatformValidationException("Spider package archive exceeds MaxEntryCount.");
            }
        }

        entries.Sort(static (a, b) => StringComparer.Ordinal.Compare(a.RelativePath, b.RelativePath));

        using IncrementalHash hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[64 * 1024];
        Span<byte> lenBytes = stackalloc byte[8];
        long totalBytes = 0;
        byte[]? manifestBytes = null;

        foreach ((string rel, ZipArchiveEntry entry) in entries)
        {
            using Stream entryStream = entry.Open();
            using MemoryStream measured = new();
            long entryBytes = 0;
            int read;
            while ((read = entryStream.Read(buffer, 0, buffer.Length)) > 0)
            {
                entryBytes += read;
                totalBytes += read;

                if (entryBytes > MaxPackageEntryBytes)
                {
                    throw new PlatformValidationException($"Archive entry '{rel}' exceeds MaxEntryBytes.");
                }

                if (totalBytes > MaxPackageUncompressedBytes)
                {
                    throw new PlatformValidationException("Spider package archive exceeds MaxUncompressedBytes.");
                }

                measured.Write(buffer, 0, read);
            }

            if (string.Equals(rel, "spider.json", StringComparison.Ordinal))
            {
                if (entryBytes > MaxManifestBytes)
                {
                    throw new PlatformValidationException("spider.json exceeds maximum allowed manifest size.");
                }

                manifestBytes = measured.ToArray();
            }

            hasher.AppendData(Encoding.UTF8.GetBytes(rel));
            hasher.AppendData([0]);
            BinaryPrimitives.WriteInt64LittleEndian(lenBytes, entryBytes);
            hasher.AppendData(lenBytes);
            hasher.AppendData(measured.GetBuffer().AsSpan(0, (int)entryBytes));
        }

        if (manifestBytes is null)
        {
            throw new PlatformValidationException("Spider package is missing required 'spider.json' manifest.");
        }

        (string packageId, string version, string sdkVersion, string[] spiderIds) = ParseAndValidateManifest(manifestBytes);
        string contentHash = $"sha256:{Convert.ToHexStringLower(hasher.GetHashAndReset())}";
        return new FrozenPackageInfo(stagingDir, frozenArchivePath, packageId, version, contentHash, sdkVersion, spiderIds, entries.Count, totalBytes);
    }

    private static (string PackageId, string Version, string SdkVersion, string[] SpiderIds) ParseAndValidateManifest(byte[] utf8Bytes)
    {
        ReadOnlySpan<byte> span = utf8Bytes;
        if (span.Length >= 3 && span[0] == 0xEF && span[1] == 0xBB && span[2] == 0xBF)
        {
            span = span[3..];
        }

        using JsonDocument doc = JsonDocument.Parse(span.ToArray());
        JsonElement root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new PlatformValidationException("spider.json root must be a JSON object.");
        }

        string? pkg = root.TryGetProperty("packageId", out JsonElement pkgEl) && pkgEl.ValueKind == JsonValueKind.String
            ? pkgEl.GetString()?.Trim()
            : null;
        string? ver = root.TryGetProperty("version", out JsonElement verEl) && verEl.ValueKind == JsonValueKind.String
            ? verEl.GetString()?.Trim()
            : null;
        string sdkVer = root.TryGetProperty("sdkVersion", out JsonElement sdkEl) && sdkEl.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(sdkEl.GetString())
            ? sdkEl.GetString()!.Trim()
            : "unknown";

        if (string.IsNullOrWhiteSpace(pkg) || string.IsNullOrWhiteSpace(ver))
        {
            throw new PlatformValidationException("spider.json must declare non-empty 'packageId' and 'version'.");
        }

        if (!root.TryGetProperty("spiders", out JsonElement spidersEl) || spidersEl.ValueKind != JsonValueKind.Array)
        {
            throw new PlatformValidationException("spider.json must declare a non-empty 'spiders' array.");
        }

        List<string> spiderIds = [];
        foreach (JsonElement item in spidersEl.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object ||
                !item.TryGetProperty("id", out JsonElement idEl) ||
                idEl.ValueKind != JsonValueKind.String)
            {
                throw new PlatformValidationException("Every entry in spider.json 'spiders' must declare a non-empty 'id'.");
            }

            string? sid = idEl.GetString()?.Trim();
            if (string.IsNullOrWhiteSpace(sid))
            {
                throw new PlatformValidationException("Every entry in spider.json 'spiders' must declare a non-empty 'id'.");
            }

            spiderIds.Add(sid);
        }

        if (spiderIds.Count == 0)
        {
            throw new PlatformValidationException("spider.json 'spiders' must contain at least one spider declaration.");
        }

        return (pkg, ver, sdkVer, spiderIds.ToArray());
    }

    private static bool IsIncompleteMarker(string fileName) =>
        IncompleteMarkers.Contains(fileName) ||
        fileName.EndsWith(".writing", StringComparison.OrdinalIgnoreCase) ||
        fileName.EndsWith(".incomplete", StringComparison.OrdinalIgnoreCase);

    private static string NormalizeAndValidateRelativePath(string rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath) || rawPath.IndexOf('\0') >= 0)
        {
            throw new PlatformValidationException($"Invalid package entry path '{rawPath}'.");
        }

        string replaced = rawPath.Replace('\\', '/');
        if (replaced.StartsWith('/') ||
            replaced.StartsWith('~') ||
            (replaced.Length >= 2 && replaced[1] == ':') ||
            Path.IsPathRooted(replaced))
        {
            throw new PlatformValidationException($"Rooted or path-traversal package entry rejected: '{rawPath}'.");
        }

        string[] segments = replaced.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 || segments.Any(static s => s is "." or ".."))
        {
            throw new PlatformValidationException($"Invalid package entry path '{rawPath}'.");
        }

        return string.Join('/', segments);
    }

    private static void EnsureNoSymlinkEscape(string rootDirectory, string path)
    {
        FileSystemInfo info = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
        if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            FileSystemInfo? target = info.ResolveLinkTarget(returnFinalTarget: true);
            if (target is null)
            {
                throw new PlatformValidationException($"Unresolvable symlink rejected in spider package: '{path}'.");
            }

            string targetFull = Path.GetFullPath(target.FullName);
            if (!targetFull.StartsWith(rootDirectory, StringComparison.Ordinal))
            {
                throw new PlatformValidationException($"Symlink escaping package root rejected: '{path}'.");
            }
        }
    }

    private static void TryDeleteFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
        }
    }

    private static string BuildArtifactId(string runtimeId, string packageId, string version) =>
        string.IsNullOrWhiteSpace(runtimeId) || string.Equals(runtimeId, "default", StringComparison.Ordinal)
            ? $"{packageId}@{version}"
            : $"{runtimeId}::{packageId}@{version}";

    private static string EnsureTrailingSeparator(string path) =>
        path.EndsWith(Path.DirectorySeparatorChar) ? path : path + Path.DirectorySeparatorChar;

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
        }
    }
}
