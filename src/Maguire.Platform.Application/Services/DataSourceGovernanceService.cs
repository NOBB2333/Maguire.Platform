using Maguire.Platform.Application.Contracts;
using Maguire.Platform.Application.Ports;
using Maguire.Platform.Domain.Entities;
using Maguire.Platform.Domain.Exceptions;
using Maguire.Platform.Domain.Security;

namespace Maguire.Platform.Application.Services;

public sealed class DataSourceGovernanceService(
    IPlatformRepository repository,
    IRuntimeControlGateway runtimeGateway,
    IDataSourceSecretService? secretService = null,
    IRuntimeGatewayProvider? gatewayProvider = null,
    IPlatformShortCache? shortCache = null)
{
    private Task<IRuntimeControlGateway> GetActiveGatewayAsync(CancellationToken ct) =>
        gatewayProvider is not null
            ? gatewayProvider.GetCurrentGatewayAsync(ct)
            : Task.FromResult(runtimeGateway);
    public async Task<AuthorizedDataSource> RegisterOrUpdateDataSourceAsync(
        PlatformPrincipal actor,
        RegisterDataSourceRequest request,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.DataSourcesWrite);
        string tenantId = PlatformAuthorization.ResolveAuthorizedTenant(actor, request.TenantId);

        if (string.IsNullOrWhiteSpace(request.DataSourceId) ||
            string.IsNullOrWhiteSpace(request.Name) ||
            request.AllowedDomains is null ||
            request.AllowedDomains.Count == 0)
        {
            throw new PlatformValidationException("DataSourceId, Name, and at least one allowed domain are required.");
        }

        if (request.MaxConcurrency <= 0 || request.MaxRequestsPerSecond <= 0)
        {
            throw new PlatformValidationException("MaxConcurrency and MaxRequestsPerSecond must be positive.");
        }

        if (string.IsNullOrWhiteSpace(request.ProtocolAuthorizationNote))
        {
            throw new PlatformValidationException("ProtocolAuthorizationNote is required to attest authorized collection scope.");
        }

        string dsId = request.DataSourceId.Trim();
        string? normalizedRequestedSecretRef = string.IsNullOrWhiteSpace(request.SecretRef)
            ? null
            : PlatformAuthorization.ValidateAndNormalizeSecretRef(request.SecretRef);
        string? encryptedNewSecret = null;
        string? plaintextSecretForVault = null;
        if (!string.IsNullOrWhiteSpace(request.SigningSecret))
        {
            string trimmedSecret = request.SigningSecret.Trim();
            encryptedNewSecret = secretService is not null
                ? secretService.ProtectSecret(trimmedSecret)
                : throw new PlatformValidationException("DataSource secret protection service is unavailable.");
            plaintextSecretForVault = trimmedSecret;
        }

        bool reservedNew = await repository.TryReserveDataSourceOwnershipAsync(dsId, tenantId, ct).ConfigureAwait(false);
        try
        {
            var existingRecord = reservedNew
                ? null
                : await repository.GetDataSourceWithSecretAsync(dsId, ct).ConfigureAwait(false);
            AuthorizedDataSource? existing = existingRecord?.DataSource;
            if (existing is not null && !string.Equals(existing.TenantId, tenantId, StringComparison.Ordinal))
            {
                throw new PlatformForbiddenException($"DataSource '{dsId}' belongs to another tenant.");
            }

            string? secretRef = normalizedRequestedSecretRef ?? existing?.SecretRef;
            string? encryptedSigningSecret = encryptedNewSecret ?? existingRecord?.EncryptedSigningSecret;
            if (plaintextSecretForVault is not null)
            {
                secretRef ??= PlatformAuthorization.BuildDefaultDataSourceSecretRef(tenantId, dsId);
            }
            else if (!string.IsNullOrWhiteSpace(secretRef))
            {
                secretRef = PlatformAuthorization.ValidateAndNormalizeSecretRef(secretRef);
            }

            IRuntimeControlGateway gw = await GetActiveGatewayAsync(ct).ConfigureAwait(false);
            RuntimeResourcePolicyDto policy = await gw.UpsertResourcePolicyAsync(
                scope: "Source",
                scopeId: dsId,
                maxConcurrency: request.MaxConcurrency,
                maxRequestsPerSecond: request.MaxRequestsPerSecond,
                maxBufferedBytes: null,
                expectedRevision: existing?.PolicyRevision,
                ct: ct).ConfigureAwait(false);

            if (plaintextSecretForVault is not null && !string.IsNullOrWhiteSpace(secretRef))
            {
                await gw.PutTenantSecretAsync(tenantId, secretRef, plaintextSecretForVault, ct).ConfigureAwait(false);
            }

            DateTimeOffset now = DateTimeOffset.UtcNow;
            AuthorizedDataSource saved = new(
                DataSourceId: dsId,
                TenantId: tenantId,
                Name: request.Name.Trim(),
                AllowedDomains: request.AllowedDomains.Select(static d => d.Trim()).Where(static d => d.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                MaxConcurrency: request.MaxConcurrency,
                MaxRequestsPerSecond: request.MaxRequestsPerSecond,
                ProtocolAuthorizationNote: request.ProtocolAuthorizationNote.Trim(),
                PolicyRevision: policy.PolicyRevision,
                IsActive: true,
                CreatedAtUtc: existing?.CreatedAtUtc ?? now,
                UpdatedAtUtc: now,
                SecretRef: secretRef,
                HasSigningSecret: !string.IsNullOrWhiteSpace(encryptedSigningSecret) || !string.IsNullOrWhiteSpace(secretRef));

            await repository.UpsertDataSourceAsync(saved, encryptedSigningSecret, ct).ConfigureAwait(false);
            shortCache?.Invalidate(PlatformRuntimeContext.CurrentRuntimeId, tenantId);
            await PlatformAuthorization.WriteAuditAsync(
                repository,
                actor,
                tenantId,
                action: "datasource.upsert",
                resourceType: "platform_datasource",
                resourceId: saved.DataSourceId,
                detail: new
                {
                    saved.Name,
                    saved.AllowedDomains,
                    saved.MaxConcurrency,
                    saved.MaxRequestsPerSecond,
                    saved.PolicyRevision,
                },
                ct: ct).ConfigureAwait(false);

            return saved;
        }
        catch
        {
            if (reservedNew)
            {
                try
                {
                    await repository.ReleaseDataSourceReservationIfUncommittedAsync(dsId, tenantId, CancellationToken.None).ConfigureAwait(false);
                }
                catch
                {
                }
            }

            throw;
        }
    }

    public async Task<IReadOnlyList<AuthorizedDataSource>> ListDataSourcesAsync(
        PlatformPrincipal actor,
        string? tenantId = null,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.DataSourcesRead);
        string? filterTenant = PlatformAuthorization.ResolveAuthorizedTenantFilter(actor, tenantId);

        return await repository.ListDataSourcesAsync(filterTenant, ct).ConfigureAwait(false);
    }
}
