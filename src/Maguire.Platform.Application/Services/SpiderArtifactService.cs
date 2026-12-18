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
    IRuntimeControlGateway runtimeGateway)
{
    private const int MaxPackageEntryCount = 4096;
    private const long MaxPackageEntryBytes = 64L * 1024L * 1024L;
    private const long MaxPackageUncompressedBytes = 256L * 1024L * 1024L;
    private const long MaxManifestBytes = 1024L * 1024L;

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
        string[] SpiderIds);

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
            string artifactId = $"{frozen.PackageId}@{frozen.Version}";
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
                UpdatedAtUtc: now);

            bool createdNewReservation = await repository
                .ReserveSpiderPackageVersionAsync(reservation, ct)
                .ConfigureAwait(false);

            try
            {
                RuntimeSpiderVersionDto installed = await runtimeGateway.InstallSpiderAsync(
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
                        .ListSpiderArtifactsAsync(tenantId, ct)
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
                    UpdatedAtUtc: updatedAt);

                await repository.UpsertSpiderArtifactAsync(registration, ct).ConfigureAwait(false);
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

    public async Task<IReadOnlyList<RuntimeSpiderVersionDto>> ListSpidersAsync(
        PlatformPrincipal actor,
        string? packageId = null,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.SpidersRead);
        IReadOnlyList<RuntimeSpiderVersionDto> runtimeSpiders = await runtimeGateway.ListSpidersAsync(packageId, ct).ConfigureAwait(false);
        if (actor.IsPlatformAdmin)
        {
            return runtimeSpiders;
        }

        IReadOnlyList<SpiderArtifactRegistration> tenantArtifacts = await repository
            .ListSpiderArtifactsAsync(actor.TenantId, ct)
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
                .ListSpiderArtifactsAsync(null, ct)
                .ConfigureAwait(false);
            SpiderArtifactRegistration[] matches = allArtifacts
                .Where(r =>
                    (string.Equals(r.PackageId, spiderId, StringComparison.Ordinal) ||
                     string.Equals(r.SpiderId, spiderId, StringComparison.Ordinal)) &&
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

        return await runtimeGateway.GetSpiderOperationsAsync(spiderId, version, ct).ConfigureAwait(false);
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
            .ListSpiderArtifactsAsync(null, ct)
            .ConfigureAwait(false);
        SpiderArtifactRegistration? matched = allArtifacts.FirstOrDefault(r =>
            (string.Equals(r.PackageId, spiderId, StringComparison.Ordinal) ||
             string.Equals(r.SpiderId, spiderId, StringComparison.Ordinal)) &&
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

        RuntimeSpiderVersionControlResultDto result = await runtimeGateway.ControlSpiderVersionAsync(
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

        (string packageId, string version, string[] spiderIds) = ParseAndValidateManifest(manifestBytes);
        string contentHash = $"sha256:{Convert.ToHexStringLower(hasher.GetHashAndReset())}";
        return new FrozenPackageInfo(stagingDir, frozenArchivePath, packageId, version, contentHash, spiderIds);
    }

    private static (string PackageId, string Version, string[] SpiderIds) ParseAndValidateManifest(byte[] utf8Bytes)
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

        return (pkg, ver, spiderIds.ToArray());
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
