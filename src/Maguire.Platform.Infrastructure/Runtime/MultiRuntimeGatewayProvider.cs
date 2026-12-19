using System.Collections.Concurrent;
using Maguire.Platform.Application.Ports;
using Maguire.Platform.Domain.Entities;
using Maguire.Platform.Domain.Exceptions;
using Maguire.Platform.Infrastructure.Security;

namespace Maguire.Platform.Infrastructure.Runtime;

/// <summary>
/// Resolves per-<c>runtimeId</c> <see cref="MaguireSdkRuntimeGateway"/> instances for multi-runtime governance (<c>P13</c>).
/// Seeds the <c>"default"</c> runtime from startup options and decrypts secondary runtime credentials on demand.
/// </summary>
public sealed class MultiRuntimeGatewayProvider(
    IPlatformRepository repository,
    MaguireRuntimeConnectionOptions defaultOptions,
    AesGcmDataSourceSecretService? secretService = null) : IRuntimeGatewayProvider, IDisposable
{
    private readonly ConcurrentDictionary<string, MaguireSdkRuntimeGateway> _gateways = new(StringComparer.Ordinal);
    private readonly MaguireSdkRuntimeGateway _defaultGateway = new(defaultOptions);

    public async Task SeedDefaultRuntimeIfMissingAsync(CancellationToken ct = default)
    {
        RuntimeConnection? existing = await repository.GetRuntimeConnectionAsync(PlatformRuntimeContext.DefaultRuntimeId, ct).ConfigureAwait(false);
        if (existing is not null)
        {
            return;
        }

        string authKind = !string.IsNullOrWhiteSpace(defaultOptions.BearerToken)
            ? "Bearer"
            : (!string.IsNullOrWhiteSpace(defaultOptions.ApiKey) ? "ApiKey" : "None");
        string? rawSecret = !string.IsNullOrWhiteSpace(defaultOptions.BearerToken)
            ? defaultOptions.BearerToken
            : defaultOptions.ApiKey;
        string? encrypted = !string.IsNullOrWhiteSpace(rawSecret) && secretService is not null
            ? secretService.ProtectSecret(rawSecret)
            : null;

        await repository.UpsertRuntimeConnectionAsync(
            new RuntimeConnection(
                RuntimeId: PlatformRuntimeContext.DefaultRuntimeId,
                Name: "Default Runtime",
                BaseUrl: defaultOptions.BaseAddress.ToString().TrimEnd('/'),
                AuthKind: authKind,
                EncryptedCredential: encrypted,
                CredentialRef: "startup:default",
                IsEnabled: true,
                IsDefault: true,
                LastTestedAtUtc: null,
                LastHealthState: "Unknown",
                CachedCapabilitiesJson: null,
                UpdatedAtUtc: DateTimeOffset.UtcNow),
            ct).ConfigureAwait(false);
    }

    public IRuntimeControlGateway GetGateway(string runtimeId)
    {
        string normalized = string.IsNullOrWhiteSpace(runtimeId) ? PlatformRuntimeContext.DefaultRuntimeId : runtimeId.Trim();
        if (string.Equals(normalized, PlatformRuntimeContext.DefaultRuntimeId, StringComparison.Ordinal))
        {
            return _gateways.GetOrAdd(normalized, _ => _defaultGateway);
        }

        return _gateways.GetOrAdd(normalized, id =>
        {
            RuntimeConnection? conn = repository.GetRuntimeConnectionAsync(id, CancellationToken.None).GetAwaiter().GetResult();
            if (conn is null)
            {
                throw new PlatformNotFoundException($"Runtime connection '{id}' was not found.");
            }

            if (!conn.IsEnabled)
            {
                throw new PlatformForbiddenException($"Runtime connection '{id}' is disabled.");
            }

            string? credential = null;
            if (!string.IsNullOrWhiteSpace(conn.EncryptedCredential) && secretService is not null)
            {
                credential = secretService.UnprotectSecret(conn.EncryptedCredential);
            }

            MaguireRuntimeConnectionOptions opts = new()
            {
                BaseAddress = new Uri(conn.BaseUrl, UriKind.Absolute),
                BearerToken = string.Equals(conn.AuthKind, "Bearer", StringComparison.OrdinalIgnoreCase) ? credential : null,
                ApiKey = string.Equals(conn.AuthKind, "ApiKey", StringComparison.OrdinalIgnoreCase) ? credential : null,
                Timeout = defaultOptions.Timeout,
            };
            return new MaguireSdkRuntimeGateway(opts);
        });
    }

    public void Invalidate(string runtimeId)
    {
        string normalized = string.IsNullOrWhiteSpace(runtimeId) ? PlatformRuntimeContext.DefaultRuntimeId : runtimeId.Trim();
        if (_gateways.TryRemove(normalized, out MaguireSdkRuntimeGateway? removed) && !ReferenceEquals(removed, _defaultGateway))
        {
            removed.Dispose();
        }
    }

    public async Task<IReadOnlyList<string>> ListEnabledRuntimeIdsAsync(CancellationToken ct = default)
    {
        IReadOnlyList<RuntimeConnection> rows = await repository.ListRuntimeConnectionsAsync(ct).ConfigureAwait(false);
        if (rows.Count == 0)
        {
            return [PlatformRuntimeContext.DefaultRuntimeId];
        }

        return rows.Where(static r => r.IsEnabled).Select(static r => r.RuntimeId).ToArray();
    }

    public void Dispose()
    {
        foreach (MaguireSdkRuntimeGateway gw in _gateways.Values)
        {
            if (!ReferenceEquals(gw, _defaultGateway))
            {
                gw.Dispose();
            }
        }

        _gateways.Clear();
        _defaultGateway.Dispose();
    }
}
