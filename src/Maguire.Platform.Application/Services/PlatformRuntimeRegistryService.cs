using System.Text.Json;
using Maguire.Platform.Application.Contracts;
using Maguire.Platform.Application.Ports;
using Maguire.Platform.Domain.Entities;
using Maguire.Platform.Domain.Exceptions;
using Maguire.Platform.Domain.Security;

namespace Maguire.Platform.Application.Services;

/// <summary>
/// P13 multi-runtime connection registry service. Credentials are encrypted via
/// <see cref="IDataSourceSecretService"/> and NEVER returned in plaintext.
/// </summary>
public sealed class PlatformRuntimeRegistryService(
    IPlatformRepository repository,
    IRuntimeGatewayProvider gatewayProvider,
    IDataSourceSecretService? secretService = null,
    IPlatformShortCache? shortCache = null,
    TimeProvider? timeProvider = null)
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task<IReadOnlyList<RuntimeConnectionSummaryDto>> ListRuntimesAsync(
        PlatformPrincipal actor,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.ClusterObserve);
        IReadOnlyList<RuntimeConnection> rows = await repository.ListRuntimeConnectionsAsync(ct).ConfigureAwait(false);
        return rows.Select(ToSummary).ToArray();
    }

    public async Task<RuntimeConnectionSummaryDto> CreateRuntimeAsync(
        PlatformPrincipal actor,
        CreateRuntimeConnectionRequest request,
        CancellationToken ct = default)
    {
        EnsureAdmin(actor);
        if (string.IsNullOrWhiteSpace(request.RuntimeId) ||
            string.IsNullOrWhiteSpace(request.Name) ||
            string.IsNullOrWhiteSpace(request.BaseUrl))
        {
            throw new PlatformValidationException("RuntimeId, Name, and BaseUrl are required.");
        }

        string runtimeId = NormalizeRuntimeId(request.RuntimeId);
        ValidateBaseUrl(request.BaseUrl);

        RuntimeConnection? existing = await repository.GetRuntimeConnectionAsync(runtimeId, ct).ConfigureAwait(false);
        if (existing is not null)
        {
            throw new PlatformConflictException($"Runtime connection '{runtimeId}' already exists.");
        }

        string authKind = NormalizeAuthKind(request.AuthKind);
        string? encryptedCredential = ProtectCredentialIfProvided(request.Credential);
        string? credentialRef = string.IsNullOrWhiteSpace(request.CredentialRef)
            ? null
            : PlatformAuthorization.ValidateAndNormalizeSecretRef(request.CredentialRef);

        RuntimeConnection entity = new(
            RuntimeId: runtimeId,
            Name: request.Name.Trim(),
            BaseUrl: request.BaseUrl.Trim().TrimEnd('/'),
            AuthKind: authKind,
            EncryptedCredential: encryptedCredential,
            CredentialRef: credentialRef,
            IsEnabled: request.IsEnabled,
            IsDefault: string.Equals(runtimeId, PlatformRuntimeContext.DefaultRuntimeId, StringComparison.Ordinal),
            LastTestedAtUtc: null,
            LastHealthState: "Unknown",
            CachedCapabilitiesJson: null,
            UpdatedAtUtc: _timeProvider.GetUtcNow());

        await repository.UpsertRuntimeConnectionAsync(entity, ct).ConfigureAwait(false);
        gatewayProvider.Invalidate(runtimeId);
        shortCache?.Invalidate(runtimeId);

        await PlatformAuthorization.WriteAuditAsync(
            repository,
            actor,
            actor.TenantId,
            action: "runtime.create",
            resourceType: "runtime_connection",
            resourceId: entity.RuntimeId,
            detail: new { entity.Name, entity.BaseUrl, entity.AuthKind, entity.IsEnabled, entity.CredentialRef },
            ct: ct).ConfigureAwait(false);

        return ToSummary(entity);
    }

    public async Task<RuntimeConnectionSummaryDto> PatchRuntimeAsync(
        PlatformPrincipal actor,
        string runtimeId,
        PatchRuntimeConnectionRequest request,
        CancellationToken ct = default)
    {
        EnsureAdmin(actor);
        string normalizedId = NormalizeRuntimeId(runtimeId);
        RuntimeConnection existing = await repository.GetRuntimeConnectionAsync(normalizedId, ct).ConfigureAwait(false)
            ?? throw new PlatformNotFoundException($"Runtime connection '{normalizedId}' was not found.");

        string nextBaseUrl = string.IsNullOrWhiteSpace(request.BaseUrl) ? existing.BaseUrl : request.BaseUrl.Trim().TrimEnd('/');
        ValidateBaseUrl(nextBaseUrl);

        string nextAuthKind = string.IsNullOrWhiteSpace(request.AuthKind) ? existing.AuthKind : NormalizeAuthKind(request.AuthKind);
        string? nextEncrypted = request.Credential is not null
            ? (string.IsNullOrWhiteSpace(request.Credential) ? null : ProtectCredentialIfProvided(request.Credential))
            : existing.EncryptedCredential;
        string? nextCredentialRef = request.CredentialRef is not null
            ? (string.IsNullOrWhiteSpace(request.CredentialRef) ? null : PlatformAuthorization.ValidateAndNormalizeSecretRef(request.CredentialRef))
            : existing.CredentialRef;

        RuntimeConnection updated = existing with
        {
            Name = string.IsNullOrWhiteSpace(request.Name) ? existing.Name : request.Name.Trim(),
            BaseUrl = nextBaseUrl,
            AuthKind = nextAuthKind,
            EncryptedCredential = nextEncrypted,
            CredentialRef = nextCredentialRef,
            IsEnabled = request.IsEnabled ?? existing.IsEnabled,
            UpdatedAtUtc = _timeProvider.GetUtcNow(),
        };

        await repository.UpsertRuntimeConnectionAsync(updated, ct).ConfigureAwait(false);
        gatewayProvider.Invalidate(normalizedId);
        shortCache?.Invalidate(normalizedId);

        await PlatformAuthorization.WriteAuditAsync(
            repository,
            actor,
            actor.TenantId,
            action: "runtime.patch",
            resourceType: "runtime_connection",
            resourceId: updated.RuntimeId,
            detail: new { updated.Name, updated.BaseUrl, updated.AuthKind, updated.IsEnabled, updated.CredentialRef, CredentialRotated = request.Credential is not null },
            ct: ct).ConfigureAwait(false);

        return ToSummary(updated);
    }

    public async Task<RuntimeTestResultDto> TestRuntimeAsync(
        PlatformPrincipal actor,
        string runtimeId,
        CancellationToken ct = default)
    {
        EnsureAdmin(actor);
        string normalizedId = NormalizeRuntimeId(runtimeId);
        RuntimeConnection existing = await repository.GetRuntimeConnectionAsync(normalizedId, ct).ConfigureAwait(false)
            ?? throw new PlatformNotFoundException($"Runtime connection '{normalizedId}' was not found.");

        DateTimeOffset testedAt = _timeProvider.GetUtcNow();
        gatewayProvider.Invalidate(normalizedId);
        try
        {
            IRuntimeControlGateway gw = await gatewayProvider.GetGatewayAsync(normalizedId, ct).ConfigureAwait(false);
            HostCapabilitiesDto caps = await gw.GetCapabilitiesAsync(ct).ConfigureAwait(false);
            string capsJson = caps.RawJson.GetRawText();

            RuntimeConnection updated = existing with
            {
                LastTestedAtUtc = testedAt,
                LastHealthState = "Healthy",
                CachedCapabilitiesJson = capsJson,
                UpdatedAtUtc = testedAt,
            };
            await repository.UpsertRuntimeConnectionAsync(updated, ct).ConfigureAwait(false);

            await PlatformAuthorization.WriteAuditAsync(
                repository,
                actor,
                actor.TenantId,
                action: "runtime.test",
                resourceType: "runtime_connection",
                resourceId: normalizedId,
                detail: new { Healthy = true, caps.SchemaVersion, caps.StorageProvider, caps.Role },
                succeeded: true,
                ct: ct).ConfigureAwait(false);

            return new RuntimeTestResultDto(normalizedId, true, "Healthy", caps, null, testedAt);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            string safeError = ex.Message.Length > 512 ? ex.Message[..512] : ex.Message;
            RuntimeConnection updated = existing with
            {
                LastTestedAtUtc = testedAt,
                LastHealthState = "Unhealthy",
                UpdatedAtUtc = testedAt,
            };
            await repository.UpsertRuntimeConnectionAsync(updated, ct).ConfigureAwait(false);

            await PlatformAuthorization.WriteAuditAsync(
                repository,
                actor,
                actor.TenantId,
                action: "runtime.test",
                resourceType: "runtime_connection",
                resourceId: normalizedId,
                detail: new { Healthy = false, Error = safeError },
                succeeded: false,
                ct: ct).ConfigureAwait(false);

            return new RuntimeTestResultDto(normalizedId, false, "Unhealthy", null, safeError, testedAt);
        }
    }

    public static RuntimeConnectionSummaryDto ToSummary(RuntimeConnection row)
    {
        JsonElement? cachedCaps = null;
        if (!string.IsNullOrWhiteSpace(row.CachedCapabilitiesJson))
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(row.CachedCapabilitiesJson);
                cachedCaps = doc.RootElement.Clone();
            }
            catch (JsonException)
            {
            }
        }

        return new RuntimeConnectionSummaryDto(
            RuntimeId: row.RuntimeId,
            Name: row.Name,
            BaseUrl: row.BaseUrl,
            AuthKind: row.AuthKind,
            HasCredential: !string.IsNullOrWhiteSpace(row.EncryptedCredential) || !string.IsNullOrWhiteSpace(row.CredentialRef),
            CredentialRef: row.CredentialRef,
            IsEnabled: row.IsEnabled,
            IsDefault: row.IsDefault,
            LastTestedAtUtc: row.LastTestedAtUtc,
            LastHealthState: row.LastHealthState,
            CachedCapabilities: cachedCaps,
            UpdatedAtUtc: row.UpdatedAtUtc);
    }

    private string? ProtectCredentialIfProvided(string? plaintext)
    {
        if (string.IsNullOrWhiteSpace(plaintext))
        {
            return null;
        }

        return secretService is not null
            ? secretService.ProtectSecret(plaintext.Trim())
            : throw new PlatformValidationException("Credential encryption service is unavailable.");
    }

    private static void EnsureAdmin(PlatformPrincipal actor)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.ClusterObserve);
        if (!actor.IsPlatformAdmin)
        {
            throw new PlatformForbiddenException("Only PlatformAdmin may manage runtime connections.");
        }
    }

    private static string NormalizeRuntimeId(string runtimeId)
    {
        string trimmed = runtimeId.Trim();
        if (trimmed.Length is 0 or > 64 || !trimmed.All(static ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.'))
        {
            throw new PlatformValidationException("RuntimeId must be 1..64 characters matching [A-Za-z0-9._-].");
        }

        return trimmed;
    }

    private static string NormalizeAuthKind(string? authKind)
    {
        if (string.IsNullOrWhiteSpace(authKind))
        {
            return "ApiKey";
        }

        string normalized = authKind.Trim();
        if (string.Equals(normalized, "ApiKey", StringComparison.OrdinalIgnoreCase))
        {
            return "ApiKey";
        }

        if (string.Equals(normalized, "Bearer", StringComparison.OrdinalIgnoreCase))
        {
            return "Bearer";
        }

        if (string.Equals(normalized, "None", StringComparison.OrdinalIgnoreCase))
        {
            return "None";
        }

        throw new PlatformValidationException("AuthKind must be 'ApiKey', 'Bearer', or 'None'.");
    }

    private static void ValidateBaseUrl(string rawUrl)
    {
        if (!Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new PlatformValidationException("Runtime BaseUrl must be an absolute HTTP(S) URI.");
        }
    }
}
