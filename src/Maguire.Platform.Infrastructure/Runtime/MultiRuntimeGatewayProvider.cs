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
    private readonly ConcurrentDictionary<string, Lazy<Task<MaguireSdkRuntimeGateway>>> _gateways = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<(MaguireSdkRuntimeGateway Gateway, DateTimeOffset DisposeAfterUtc)> _retired = new();
    private readonly MaguireSdkRuntimeGateway _defaultGateway = new(defaultOptions);
    private readonly TimeSpan _retirementGracePeriod =
        (defaultOptions.Timeout > TimeSpan.Zero ? defaultOptions.Timeout : TimeSpan.FromSeconds(60)) + TimeSpan.FromSeconds(15);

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

    public async Task<IRuntimeControlGateway> GetGatewayAsync(string runtimeId, CancellationToken ct = default)
    {
        DrainExpiredRetiredGateways();
        string normalized = NormalizeRuntimeId(runtimeId);

        Lazy<Task<MaguireSdkRuntimeGateway>> lazy = _gateways.GetOrAdd(
            normalized,
            id => new Lazy<Task<MaguireSdkRuntimeGateway>>(
                () => CreateGatewayForRuntimeAsync(id),
                LazyThreadSafetyMode.ExecutionAndPublication));

        try
        {
            return await lazy.Value.WaitAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            if (lazy.IsValueCreated && (lazy.Value.IsFaulted || lazy.Value.IsCanceled))
            {
                _gateways.TryRemove(new KeyValuePair<string, Lazy<Task<MaguireSdkRuntimeGateway>>>(normalized, lazy));
            }

            throw;
        }
    }

    public IRuntimeControlGateway GetGateway(string runtimeId)
    {
        DrainExpiredRetiredGateways();
        string normalized = NormalizeRuntimeId(runtimeId);

        if (_gateways.TryGetValue(normalized, out Lazy<Task<MaguireSdkRuntimeGateway>>? existing) &&
            existing.IsValueCreated &&
            existing.Value.IsCompletedSuccessfully)
        {
            return existing.Value.Result;
        }

        return Task.Run(() => GetGatewayAsync(normalized, CancellationToken.None)).GetAwaiter().GetResult();
    }

    public void Invalidate(string runtimeId)
    {
        DrainExpiredRetiredGateways();
        string normalized = NormalizeRuntimeId(runtimeId);
        if (_gateways.TryRemove(normalized, out Lazy<Task<MaguireSdkRuntimeGateway>>? removed) && removed.IsValueCreated)
        {
            Task<MaguireSdkRuntimeGateway> task = removed.Value;
            if (task.IsCompletedSuccessfully)
            {
                RetireGateway(task.Result);
            }
            else if (!task.IsCompleted)
            {
                _ = task.ContinueWith(
                    t =>
                    {
                        if (t.IsCompletedSuccessfully)
                        {
                            RetireGateway(t.Result);
                        }
                    },
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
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
        foreach (Lazy<Task<MaguireSdkRuntimeGateway>> lazy in _gateways.Values)
        {
            if (lazy.IsValueCreated && lazy.Value.IsCompletedSuccessfully && !ReferenceEquals(lazy.Value.Result, _defaultGateway))
            {
                lazy.Value.Result.Dispose();
            }
        }

        _gateways.Clear();
        while (_retired.TryDequeue(out (MaguireSdkRuntimeGateway Gateway, DateTimeOffset _) item))
        {
            if (!ReferenceEquals(item.Gateway, _defaultGateway))
            {
                item.Gateway.Dispose();
            }
        }

        _defaultGateway.Dispose();
    }

    private async Task<MaguireSdkRuntimeGateway> CreateGatewayForRuntimeAsync(string id)
    {
        RuntimeConnection? conn = await repository.GetRuntimeConnectionAsync(id, CancellationToken.None).ConfigureAwait(false);
        if (conn is null)
        {
            if (string.Equals(id, PlatformRuntimeContext.DefaultRuntimeId, StringComparison.Ordinal))
            {
                return _defaultGateway;
            }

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
        else if (string.Equals(id, PlatformRuntimeContext.DefaultRuntimeId, StringComparison.Ordinal) &&
                 string.Equals(conn.CredentialRef, "startup:default", StringComparison.Ordinal))
        {
            credential = string.Equals(conn.AuthKind, "Bearer", StringComparison.OrdinalIgnoreCase)
                ? defaultOptions.BearerToken
                : (string.Equals(conn.AuthKind, "ApiKey", StringComparison.OrdinalIgnoreCase) ? defaultOptions.ApiKey : null);
        }

        Uri targetUri = new(conn.BaseUrl, UriKind.Absolute);
        string defaultBaseUrl = defaultOptions.BaseAddress.ToString().TrimEnd('/');
        string connBaseUrl = targetUri.ToString().TrimEnd('/');
        string? bearerToken = string.Equals(conn.AuthKind, "Bearer", StringComparison.OrdinalIgnoreCase) ? credential : null;
        string? apiKey = string.Equals(conn.AuthKind, "ApiKey", StringComparison.OrdinalIgnoreCase) ? credential : null;

        if (string.Equals(id, PlatformRuntimeContext.DefaultRuntimeId, StringComparison.Ordinal) &&
            string.Equals(connBaseUrl, defaultBaseUrl, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(bearerToken, defaultOptions.BearerToken, StringComparison.Ordinal) &&
            string.Equals(apiKey, defaultOptions.ApiKey, StringComparison.Ordinal))
        {
            return _defaultGateway;
        }

        MaguireRuntimeConnectionOptions opts = new()
        {
            BaseAddress = targetUri,
            BearerToken = bearerToken,
            ApiKey = apiKey,
            Timeout = defaultOptions.Timeout,
        };
        return new MaguireSdkRuntimeGateway(opts);
    }

    private void RetireGateway(MaguireSdkRuntimeGateway gateway)
    {
        if (ReferenceEquals(gateway, _defaultGateway))
        {
            return;
        }

        // Defer HttpClient disposal beyond request timeout so in-flight requests never fail with ObjectDisposedException.
        _retired.Enqueue((gateway, DateTimeOffset.UtcNow.Add(_retirementGracePeriod)));
    }

    private void DrainExpiredRetiredGateways()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        int count = _retired.Count;
        for (int i = 0; i < count; i++)
        {
            if (!_retired.TryDequeue(out (MaguireSdkRuntimeGateway Gateway, DateTimeOffset DisposeAfterUtc) entry))
            {
                break;
            }

            if (entry.DisposeAfterUtc <= now)
            {
                entry.Gateway.Dispose();
            }
            else
            {
                _retired.Enqueue(entry);
            }
        }
    }

    private static string NormalizeRuntimeId(string runtimeId) =>
        string.IsNullOrWhiteSpace(runtimeId) ? PlatformRuntimeContext.DefaultRuntimeId : runtimeId.Trim();
}
