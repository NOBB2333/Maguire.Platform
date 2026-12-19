using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Maguire.Platform.Application.Contracts;
using Maguire.Platform.Application.Ports;
using Maguire.Platform.Domain.Entities;
using Maguire.Platform.Domain.Exceptions;
using Maguire.Platform.Domain.Security;

namespace Maguire.Platform.Application.Services;

public sealed class OpenApiCallMetricsReader(IOpenApiRepository openApiRepository) : ICustomerCallMetricsReader
{
    public Task<long> CountRequestsSinceAsync(string runtimeId, string? tenantId, DateTimeOffset fromUtc, CancellationToken ct = default) =>
        openApiRepository.CountRequestsSinceAsync(runtimeId, tenantId, fromUtc, ct);

    public Task<long> CountErrorsSinceAsync(string runtimeId, string? tenantId, DateTimeOffset fromUtc, CancellationToken ct = default) =>
        openApiRepository.CountErrorsSinceAsync(runtimeId, tenantId, fromUtc, ct);
}

public sealed class DefaultRealtimeSpiderInvoker(
    IPlatformRepository repository,
    IRuntimeGatewayProvider gatewayProvider) : IRealtimeSpiderInvoker
{
    public async Task<RealtimeSpiderInvocationOutcome> InvokeAsync(
        CustomerAuthContext caller,
        RealtimeExtractRequest request,
        CancellationToken ct = default)
    {
        IRuntimeControlGateway gw = await gatewayProvider.GetGatewayAsync(caller.App.RuntimeId, ct).ConfigureAwait(false);
        IReadOnlyList<SpiderArtifactRegistration> artifacts = await repository
            .ListSpiderArtifactsForRuntimeAsync(caller.App.RuntimeId, caller.App.TenantId, ct)
            .ConfigureAwait(false);

        SpiderArtifactRegistration[] activeArtifacts = artifacts
            .OrderByDescending(static a => a.IsDefaultActive)
            .ThenByDescending(static a => a.UpdatedAtUtc)
            .ToArray();

        string primarySpiderId = activeArtifacts.FirstOrDefault()?.SpiderId ?? "catalog.primary";
        string? primaryVersion = activeArtifacts.FirstOrDefault()?.Version;
        string secondarySpiderId = activeArtifacts
            .SelectMany(static a => a.SpiderIds is { Count: > 0 } ? a.SpiderIds : [a.SpiderId])
            .Distinct(StringComparer.Ordinal)
            .Skip(1)
            .FirstOrDefault() ?? primarySpiderId;

        IReadOnlyList<AuthorizedDataSource> dataSources = await repository
            .ListDataSourcesAsync(caller.App.TenantId, ct)
            .ConfigureAwait(false);
        AuthorizedDataSource? activeDs = dataSources.FirstOrDefault(static d => d.IsActive);
        string? defaultBaseUri = ResolveDefaultBaseUri(activeDs);

        List<RealtimeSpiderStepResultDto> steps = [];
        List<string> warnings = [];
        List<string> runIds = [];
        string? realInvocationId = null;

        // Step 1: Invoke primary configured Spider via Framework POST /v1/spiders/{id}/operations/{op}/invoke
        (JsonElement primaryData, string primaryStatus, string? primaryInvId, string? primaryRunId, string? primaryWarn) =
            await InvokeSpiderStepAsync(gw, caller, primarySpiderId, primaryVersion, activeDs, defaultBaseUri, request, "primary", ct).ConfigureAwait(false);
        steps.Add(new RealtimeSpiderStepResultDto("primary", primarySpiderId, primaryStatus, primaryData));
        if (!string.IsNullOrWhiteSpace(primaryInvId))
        {
            realInvocationId = primaryInvId;
        }

        if (!string.IsNullOrWhiteSpace(primaryRunId))
        {
            runIds.Add(primaryRunId);
        }

        if (!string.IsNullOrWhiteSpace(primaryWarn))
        {
            warnings.Add(primaryWarn);
        }

        // Step 2: Optional enrichment spider step (strictly 1 billed customer API call for both steps!)
        if (request.IncludeEnrichment)
        {
            (JsonElement secondaryData, string secondaryStatus, string? secondaryInvId, string? secondaryRunId, string? secondaryWarn) =
                await InvokeSpiderStepAsync(gw, caller, secondarySpiderId, primaryVersion, activeDs, defaultBaseUri, request, "enrichment", ct).ConfigureAwait(false);
            steps.Add(new RealtimeSpiderStepResultDto("enrichment", secondarySpiderId, secondaryStatus, secondaryData));
            realInvocationId ??= secondaryInvId;
            if (!string.IsNullOrWhiteSpace(secondaryRunId))
            {
                runIds.Add(secondaryRunId);
            }

            if (!string.IsNullOrWhiteSpace(secondaryWarn))
            {
                warnings.Add(secondaryWarn);
            }
        }

        return new RealtimeSpiderInvocationOutcome(
            realInvocationId ?? $"inv_{Guid.NewGuid():N}",
            runIds,
            steps,
            warnings);
    }

    private static async Task<(JsonElement Data, string Status, string? InvocationId, string? RunId, string? Warning)> InvokeSpiderStepAsync(
        IRuntimeControlGateway gw,
        CustomerAuthContext caller,
        string spiderId,
        string? spiderVersion,
        AuthorizedDataSource? activeDs,
        string? defaultBaseUri,
        RealtimeExtractRequest request,
        string stepName,
        CancellationToken ct)
    {
        if (activeDs is null || string.IsNullOrWhiteSpace(defaultBaseUri))
        {
            return (
                JsonSerializer.SerializeToElement(new
                {
                    step = stepName,
                    spiderId,
                    query = request.Query,
                    category = request.Category,
                    mode = "fallback-no-active-datasource",
                }),
                "Degraded",
                null,
                null,
                $"No active authorized DataSource configured for step '{stepName}'.");
        }

        try
        {
            RuntimeSpiderOperationsDto ops = await gw.GetSpiderOperationsAsync(spiderId, spiderVersion, ct).ConfigureAwait(false);
            RuntimeSpiderOperationDto? targetOp =
                ops.Operations.FirstOrDefault(static o => o.IsOpenApi) ??
                ops.Operations.FirstOrDefault();
            if (targetOp is null)
            {
                return (
                    JsonSerializer.SerializeToElement(new { step = stepName, spiderId, query = request.Query, mode = "fallback-no-operation" }),
                    "Degraded",
                    null,
                    null,
                    $"Spider '{spiderId}' exposes no invocable operation.");
            }

            JsonElement serverInput = JsonSerializer.SerializeToElement(new
            {
                baseUri = defaultBaseUri,
                topic = request.Query,
                query = request.Query,
                category = request.Category,
            });

            RuntimeSpiderInvocationResultDto result = await gw.InvokeSpiderOperationAsync(
                spiderId: spiderId,
                operationId: targetOp.OperationId,
                input: serverInput,
                businessKey: $"rt:{stepName}:{request.Query}",
                waitTimeoutMs: 10_000,
                solutionId: "general",
                tenantId: caller.App.TenantId,
                spiderVersion: spiderVersion,
                sourceId: activeDs.DataSourceId,
                authorizationScope: $"tenant:{caller.App.TenantId}",
                ct: ct).ConfigureAwait(false);

            JsonElement stepPayload = JsonSerializer.SerializeToElement(new
            {
                step = stepName,
                spiderId,
                operationId = targetOp.OperationId,
                invocationId = result.InvocationId,
                state = result.State,
                result = result.Result,
                error = result.ErrorMessage,
            });
            return (stepPayload, result.State, result.InvocationId, result.RunId, null);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            return (
                JsonSerializer.SerializeToElement(new
                {
                    step = stepName,
                    spiderId,
                    query = request.Query,
                    category = request.Category,
                    note = $"Host invoke unavailable: {ex.GetType().Name}",
                }),
                "Degraded",
                null,
                null,
                $"Realtime invoke unavailable for '{spiderId}': {ex.GetType().Name}");
        }
    }

    internal static string? ResolveDefaultBaseUri(AuthorizedDataSource? ds)
    {
        if (ds is null || ds.AllowedDomains.Count == 0)
        {
            return null;
        }

        string raw = ds.AllowedDomains[0].Trim();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        if (raw.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return raw.TrimEnd('/');
        }

        return $"http://{raw.TrimStart('*', '.')}";
    }
}

public sealed class CustomerOpenApiService : IDisposable
{
    private const string KeyPrefixHeader = "mk_live_";
    private static readonly HashSet<string> ForbiddenCustomerFields = new(StringComparer.OrdinalIgnoreCase)
    {
        "targetUrl", "url", "uri", "baseUri", "internalUrl", "callbackUrl", "host", "endpoint", "tenantId", "runId",
        "secretRef", "dataSourceId", "sourceId",
    };

    private readonly IOpenApiRepository _openApiRepo;
    private readonly IPlatformRepository _platformRepo;
    private readonly IRuntimeGatewayProvider _gatewayProvider;
    private readonly IRealtimeSpiderInvoker _realtimeInvoker;
    private readonly ICustomerRateLimiter _rateLimiter;
    private readonly OpenApiAsyncJobBindingOptions _asyncJobOptions;
    private readonly TimeProvider _timeProvider;
    private readonly IDataSourceSecretService? _secretService;

    public CustomerOpenApiService(
        IOpenApiRepository openApiRepo,
        IPlatformRepository platformRepo,
        IRuntimeGatewayProvider gatewayProvider,
        IRealtimeSpiderInvoker? realtimeInvoker = null,
        OpenApiAsyncJobBindingOptions? asyncJobOptions = null,
        TimeProvider? timeProvider = null,
        ICustomerRateLimiter? rateLimiter = null,
        IDataSourceSecretService? secretService = null)
    {
        _openApiRepo = openApiRepo;
        _platformRepo = platformRepo;
        _gatewayProvider = gatewayProvider;
        _realtimeInvoker = realtimeInvoker ?? new DefaultRealtimeSpiderInvoker(platformRepo, gatewayProvider);
        _asyncJobOptions = asyncJobOptions ?? new OpenApiAsyncJobBindingOptions();
        _timeProvider = timeProvider ?? TimeProvider.System;
        _rateLimiter = rateLimiter ?? AllowAllCustomerRateLimiter.Instance;
        _secretService = secretService;
    }

    // ── Admin Endpoints (/api/platform/v1/*) ───────────────────────────────────

    public IReadOnlyList<OpenApiEndpointDto> ListEndpoints(PlatformPrincipal actor)
    {
        EnsureAdminPermission(actor);
        return OpenApiEndpointCatalog.ListDtos();
    }

    public async Task<IReadOnlyList<ApiClientDto>> ListClientsAsync(PlatformPrincipal actor, CancellationToken ct = default)
    {
        EnsureAdminPermission(actor);
        string? tenantFilter = actor.IsPlatformAdmin ? null : actor.TenantId;
        IReadOnlyList<ApiClient> clients = await _openApiRepo.ListClientsAsync(tenantFilter, ct).ConfigureAwait(false);
        return clients.Select(ToClientDto).ToArray();
    }

    public async Task<ApiClientDto> CreateClientAsync(PlatformPrincipal actor, CreateApiClientRequest request, CancellationToken ct = default)
    {
        EnsureAdminPermission(actor);
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            throw new PlatformValidationException("Client name is required.");
        }

        string clientId = string.IsNullOrWhiteSpace(request.ClientId)
            ? $"cli_{Guid.NewGuid():N}"[..16]
            : NormalizeIdentifier(request.ClientId, "clientId");

        ApiClient? existing = await _openApiRepo.GetClientAsync(clientId, ct).ConfigureAwait(false);
        if (existing is not null)
        {
            throw new PlatformConflictException($"API client '{clientId}' already exists.");
        }

        string tenantId = PlatformAuthorization.ResolveAuthorizedTenant(actor, request.TenantId);
        DateTimeOffset now = _timeProvider.GetUtcNow();
        ApiClient created = new(
            ClientId: clientId,
            Name: request.Name.Trim(),
            ContactEmail: string.IsNullOrWhiteSpace(request.ContactEmail) ? null : request.ContactEmail.Trim(),
            TenantId: tenantId,
            IsActive: true,
            Notes: string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim(),
            CreatedAtUtc: now,
            UpdatedAtUtc: now);

        await _openApiRepo.UpsertClientAsync(created, ct).ConfigureAwait(false);
        await PlatformAuthorization.WriteAuditAsync(
            _platformRepo, actor, tenantId, "openapi.client.create", "api_client", created.ClientId,
            new { created.Name, created.TenantId }, ct: ct).ConfigureAwait(false);
        return ToClientDto(created);
    }

    public async Task<IReadOnlyList<ApiApplicationDto>> ListAppsAsync(PlatformPrincipal actor, string? clientId = null, CancellationToken ct = default)
    {
        EnsureAdminPermission(actor);
        string? tenantFilter = actor.IsPlatformAdmin ? null : actor.TenantId;
        IReadOnlyList<ApiApplication> apps = await _openApiRepo.ListAppsAsync(clientId, tenantFilter, ct).ConfigureAwait(false);
        List<ApiApplicationDto> result = new(apps.Count);
        foreach (ApiApplication app in apps)
        {
            IReadOnlyList<ApiKey> keys = await _openApiRepo.ListKeysByAppAsync(app.AppId, ct).ConfigureAwait(false);
            IReadOnlyList<ApiGrant> grants = await _openApiRepo.ListGrantsByAppAsync(app.AppId, ct).ConfigureAwait(false);
            int activeKeys = keys.Count(static k => string.Equals(k.Status, "Active", StringComparison.OrdinalIgnoreCase));
            int enabledGrants = grants.Count(static g => g.Enabled);
            result.Add(ToAppDto(app, activeKeys, enabledGrants));
        }

        return result;
    }

    public async Task<ApiApplicationDto> GetAppAsync(PlatformPrincipal actor, string appId, CancellationToken ct = default)
    {
        EnsureAdminPermission(actor);
        ApiApplication app = await RequireAppForAdminAsync(actor, appId, ct).ConfigureAwait(false);
        IReadOnlyList<ApiKey> keys = await _openApiRepo.ListKeysByAppAsync(app.AppId, ct).ConfigureAwait(false);
        IReadOnlyList<ApiGrant> grants = await _openApiRepo.ListGrantsByAppAsync(app.AppId, ct).ConfigureAwait(false);
        return ToAppDto(
            app,
            keys.Count(static k => string.Equals(k.Status, "Active", StringComparison.OrdinalIgnoreCase)),
            grants.Count(static g => g.Enabled));
    }

    public async Task<ApiApplicationDto> CreateAppAsync(PlatformPrincipal actor, CreateApiAppRequest request, CancellationToken ct = default)
    {
        EnsureAdminPermission(actor);
        if (string.IsNullOrWhiteSpace(request.ClientId) || string.IsNullOrWhiteSpace(request.Name))
        {
            throw new PlatformValidationException("ClientId and application name are required.");
        }

        ApiClient client = await _openApiRepo.GetClientAsync(request.ClientId.Trim(), ct).ConfigureAwait(false)
            ?? throw new PlatformNotFoundException($"API client '{request.ClientId}' was not found.");
        string tenantId = PlatformAuthorization.ResolveAuthorizedTenant(actor, request.TenantId ?? client.TenantId);
        string appId = string.IsNullOrWhiteSpace(request.AppId)
            ? $"app_{Guid.NewGuid():N}"[..16]
            : NormalizeIdentifier(request.AppId, "appId");

        ApiApplication? existing = await _openApiRepo.GetAppAsync(appId, ct).ConfigureAwait(false);
        if (existing is not null)
        {
            throw new PlatformConflictException($"API application '{appId}' already exists.");
        }

        string runtimeId = string.IsNullOrWhiteSpace(request.RuntimeId)
            ? PlatformRuntimeContext.CurrentRuntimeId
            : request.RuntimeId.Trim();
        DateTimeOffset now = _timeProvider.GetUtcNow();
        ApiApplication app = new(
            AppId: appId,
            ClientId: client.ClientId,
            Name: request.Name.Trim(),
            Description: string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(),
            TenantId: tenantId,
            RuntimeId: runtimeId,
            IsActive: true,
            CreatedAtUtc: now,
            UpdatedAtUtc: now);

        await _openApiRepo.UpsertAppAsync(app, ct).ConfigureAwait(false);
        await PlatformAuthorization.WriteAuditAsync(
            _platformRepo, actor, tenantId, "openapi.app.create", "api_app", app.AppId,
            new { app.ClientId, app.Name, app.TenantId, app.RuntimeId }, ct: ct).ConfigureAwait(false);
        return ToAppDto(app, 0, 0);
    }

    public async Task<IReadOnlyList<ApiKeyDto>> ListKeysAsync(PlatformPrincipal actor, string appId, CancellationToken ct = default)
    {
        EnsureAdminPermission(actor);
        ApiApplication app = await RequireAppForAdminAsync(actor, appId, ct).ConfigureAwait(false);
        IReadOnlyList<ApiKey> keys = await _openApiRepo.ListKeysByAppAsync(app.AppId, ct).ConfigureAwait(false);
        return keys.Select(ToKeyDto).ToArray();
    }

    public async Task<CreatedApiKeyResultDto> CreateKeyAsync(
        PlatformPrincipal actor,
        string appId,
        CreateApiKeyRequest request,
        CancellationToken ct = default)
    {
        EnsureAdminPermission(actor);
        ApiApplication app = await RequireAppForAdminAsync(actor, appId, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(request.Label))
        {
            throw new PlatformValidationException("Key label is required.");
        }

        DateTimeOffset now = _timeProvider.GetUtcNow();
        if (request.ExpiresAtUtc.HasValue && request.ExpiresAtUtc.Value <= now)
        {
            throw new PlatformValidationException("ExpiresAtUtc must be in the future.");
        }

        Span<byte> prefixBytes = stackalloc byte[6];
        Span<byte> secretBytes = stackalloc byte[32];
        RandomNumberGenerator.Fill(prefixBytes);
        RandomNumberGenerator.Fill(secretBytes);

        string publicPrefix = $"{KeyPrefixHeader}{Convert.ToHexStringLower(prefixBytes)}";
        string plainSecretOnce = $"{publicPrefix}_{Convert.ToHexStringLower(secretBytes)}";
        string secretSha256 = ComputeSha256Hex(plainSecretOnce);

        ApiKey key = new(
            KeyId: $"key_{Guid.NewGuid():N}"[..16],
            AppId: app.AppId,
            Label: request.Label.Trim(),
            KeyPrefix: publicPrefix,
            SecretSha256: secretSha256,
            Status: "Active",
            CreatedAtUtc: now,
            ExpiresAtUtc: request.ExpiresAtUtc,
            RevokedAtUtc: null,
            LastUsedAtUtc: null);

        await _openApiRepo.InsertKeyAsync(key, ct).ConfigureAwait(false);
        await PlatformAuthorization.WriteAuditAsync(
            _platformRepo, actor, app.TenantId, "openapi.key.create", "api_key", key.KeyId,
            new { app.AppId, key.Label, key.KeyPrefix, key.ExpiresAtUtc }, ct: ct).ConfigureAwait(false);

        return new CreatedApiKeyResultDto(
            Key: ToKeyDto(key),
            PlainSecretOnce: plainSecretOnce,
            Warning: "Store this API key securely now. Plaintext is shown only once and is never stored or retrievable again.");
    }

    public async Task<ApiKeyDto> RevokeKeyAsync(
        PlatformPrincipal actor,
        string appId,
        string keyId,
        CancellationToken ct = default)
    {
        EnsureAdminPermission(actor);
        ApiApplication app = await RequireAppForAdminAsync(actor, appId, ct).ConfigureAwait(false);
        ApiKey key = await _openApiRepo.GetKeyByIdAsync(keyId.Trim(), ct).ConfigureAwait(false)
            ?? throw new PlatformNotFoundException($"API key '{keyId}' was not found.");
        if (!string.Equals(key.AppId, app.AppId, StringComparison.Ordinal))
        {
            throw new PlatformForbiddenException($"API key '{keyId}' does not belong to app '{app.AppId}'.");
        }

        DateTimeOffset now = _timeProvider.GetUtcNow();
        await _openApiRepo.UpdateKeyStatusAsync(key.KeyId, "Revoked", now, ct).ConfigureAwait(false);
        await PlatformAuthorization.WriteAuditAsync(
            _platformRepo, actor, app.TenantId, "openapi.key.revoke", "api_key", key.KeyId,
            new { app.AppId, key.KeyPrefix }, ct: ct).ConfigureAwait(false);

        return ToKeyDto(key with { Status = "Revoked", RevokedAtUtc = now });
    }

    public async Task<IReadOnlyList<ApiGrantDto>> GetAppGrantsAsync(PlatformPrincipal actor, string appId, CancellationToken ct = default)
    {
        EnsureAdminPermission(actor);
        ApiApplication app = await RequireAppForAdminAsync(actor, appId, ct).ConfigureAwait(false);
        IReadOnlyList<ApiGrant> grants = await _openApiRepo.ListGrantsByAppAsync(app.AppId, ct).ConfigureAwait(false);
        return grants.Select(ToGrantDto).ToArray();
    }

    public async Task<IReadOnlyList<ApiGrantDto>> PutAppGrantsAsync(
        PlatformPrincipal actor,
        string appId,
        PutApiGrantsRequest request,
        CancellationToken ct = default)
    {
        EnsureAdminPermission(actor);
        ApiApplication app = await RequireAppForAdminAsync(actor, appId, ct).ConfigureAwait(false);
        DateTimeOffset now = _timeProvider.GetUtcNow();
        List<ApiGrant> normalized = [];

        foreach (ApiGrantDto g in request.Grants ?? [])
        {
            string epId = g.EndpointId?.Trim() ?? string.Empty;
            string ver = string.IsNullOrWhiteSpace(g.Version) ? OpenApiEndpointCatalog.VersionV1 : g.Version.Trim();
            if (OpenApiEndpointCatalog.Find(epId, ver) is null)
            {
                throw new PlatformValidationException($"Unknown Open API endpoint '{epId}' version '{ver}'.");
            }

            if (g.RateLimitPerMinute is < 0 || g.DailyQuota is < 0 || g.MonthlyQuota is < 0)
            {
                throw new PlatformValidationException("Rate limits and quotas cannot be negative.");
            }

            string tzId = string.IsNullOrWhiteSpace(g.TimeZoneId) ? "UTC" : g.TimeZoneId.Trim();
            _ = ResolveTimeZoneOrThrow(tzId);

            string[] cleanedTenants = g.AllowedTenants is { Count: > 0 }
                ? g.AllowedTenants.Where(static t => !string.IsNullOrWhiteSpace(t)).Select(static t => t.Trim()).Distinct(StringComparer.Ordinal).ToArray()
                : [];
            string[] allowedTenants = cleanedTenants.Length > 0 ? cleanedTenants : [app.TenantId];

            normalized.Add(new ApiGrant(
                GrantKey: ApiGrant.BuildKey(app.AppId, epId, ver),
                AppId: app.AppId,
                EndpointId: epId,
                Version: ver,
                Enabled: g.Enabled,
                RateLimitPerMinute: g.RateLimitPerMinute,
                DailyQuota: g.DailyQuota,
                MonthlyQuota: g.MonthlyQuota,
                AllowedTenants: allowedTenants,
                TimeZoneId: tzId,
                BillOnFailure: g.BillOnFailure,
                UpdatedAtUtc: now));
        }

        await _openApiRepo.ReplaceAppGrantsAsync(app.AppId, normalized, ct).ConfigureAwait(false);
        await PlatformAuthorization.WriteAuditAsync(
            _platformRepo, actor, app.TenantId, "openapi.grants.replace", "api_app", app.AppId,
            new { GrantCount = normalized.Count, EnabledCount = normalized.Count(static x => x.Enabled) }, ct: ct).ConfigureAwait(false);

        return normalized.Select(ToGrantDto).ToArray();
    }

    public async Task<ApiCallsCursorPageDto> QueryCallsAsync(
        PlatformPrincipal actor,
        string? clientId = null,
        string? appId = null,
        string? endpointId = null,
        int? httpStatus = null,
        DateTimeOffset? fromUtc = null,
        DateTimeOffset? toUtc = null,
        string? cursor = null,
        int limit = 50,
        CancellationToken ct = default,
        string? tenantId = null)
    {
        EnsureAdminPermission(actor);
        string? tenantFilter = PlatformAuthorization.ResolveAuthorizedTenantFilter(actor, tenantId);
        var (items, nextCursor, hasMore) = await _openApiRepo.QueryCallLogsAsync(
            clientId, appId, endpointId, httpStatus, fromUtc, toUtc, cursor, Math.Clamp(limit, 1, 200), ct, tenantFilter).ConfigureAwait(false);
        return new ApiCallsCursorPageDto(
            Items: items.Select(ToCallLogDto).ToArray(),
            NextCursor: nextCursor,
            HasMore: hasMore,
            Coverage: "complete",
            AsOfUtc: _timeProvider.GetUtcNow());
    }

    public async Task<ApiCallSummaryResponseDto> GetCallsSummaryAsync(
        PlatformPrincipal actor,
        string? clientId = null,
        string? appId = null,
        string? endpointId = null,
        DateTimeOffset? fromUtc = null,
        DateTimeOffset? toUtc = null,
        CancellationToken ct = default,
        string? tenantId = null)
    {
        EnsureAdminPermission(actor);
        string? tenantFilter = PlatformAuthorization.ResolveAuthorizedTenantFilter(actor, tenantId);
        DateTimeOffset now = _timeProvider.GetUtcNow();
        DateTimeOffset end = toUtc ?? now.AddMinutes(1);
        DateTimeOffset start = fromUtc ?? now.AddHours(-24);
        if (end < start)
        {
            throw new PlatformValidationException("toUtc must be greater than or equal to fromUtc.");
        }

        IReadOnlyList<ApiCallLog> logs = await _openApiRepo.ListCallLogsInWindowAsync(start, end, clientId, appId, endpointId, ct, tenantFilter).ConfigureAwait(false);
        long accepted202 = logs.Count(static l => l.HttpStatus == 202);
        long completed = logs.Count(static l =>
            (l.HttpStatus is >= 200 and < 300 && l.HttpStatus != 202 && !string.Equals(l.BusinessStatus, "StatusPoll", StringComparison.Ordinal)) ||
            (l.IsAcceptedAsync && l.CompletedAtUtc.HasValue));
        long rate429 = logs.Count(static l => l.HttpStatus == 429);
        long err4xx = logs.Count(static l => l.HttpStatus is >= 400 and < 500 && l.HttpStatus != 429);
        long err5xx = logs.Count(static l => l.HttpStatus >= 500);

        List<ApiCallSummaryBucketDto> buckets = [];
        foreach (IGrouping<DateTimeOffset, ApiCallLog> g in logs
                     .GroupBy(static l => MetricBucketSamplerService.FloorToMinuteUtc(l.OccurredAtUtc))
                     .OrderBy(static g => g.Key))
        {
            int[] durations = g.Select(static l => l.DurationMs).OrderBy(static d => d).ToArray();
            double? avg = durations.Length > 0 ? durations.Average() : null;
            double? p95 = durations.Length > 0 ? durations[(int)Math.Ceiling(durations.Length * 0.95) - 1] : null;
            buckets.Add(new ApiCallSummaryBucketDto(
                BucketUtc: g.Key,
                TotalCalls: g.Count(),
                Status2xx: g.Count(static l => l.HttpStatus is >= 200 and < 300 && l.HttpStatus != 202),
                Status202: g.Count(static l => l.HttpStatus == 202),
                Status4xx: g.Count(static l => l.HttpStatus is >= 400 and < 500 && l.HttpStatus != 429),
                Status429: g.Count(static l => l.HttpStatus == 429),
                Status5xx: g.Count(static l => l.HttpStatus >= 500),
                AvgLatencyMs: avg,
                P95LatencyMs: p95));
        }

        return new ApiCallSummaryResponseDto(
            FromUtc: start,
            ToUtc: end,
            TotalCalls: logs.Count,
            Accepted202Count: accepted202,
            CompletedCount: completed,
            Error4xxCount: err4xx,
            RateLimited429Count: rate429,
            Error5xxCount: err5xx,
            Buckets: buckets,
            AsOfUtc: now);
    }

    // ── Customer OpenAPI Document (/openapi/customer-data-v1.json) ─────────────

    public Task<string> BuildCustomerOpenApiDocumentJsonAsync(
        string? appId = null,
        string? rawApiKey = null,
        CancellationToken ct = default) =>
        BuildCustomerOpenApiDocumentJsonAsync(appId, rawApiKey, platformActor: null, ct);

    public async Task<string> BuildCustomerOpenApiDocumentJsonAsync(
        string? appId,
        string? rawApiKey,
        PlatformPrincipal? platformActor,
        CancellationToken ct = default)
    {
        string? requestedAppId = string.IsNullOrWhiteSpace(appId) ? null : appId.Trim();

        if (!string.IsNullOrWhiteSpace(rawApiKey))
        {
            CustomerAuthContext caller = await AuthenticateCustomerKeyAsync(rawApiKey, ct).ConfigureAwait(false);
            if (requestedAppId is not null &&
                !string.Equals(requestedAppId, caller.App.AppId, StringComparison.Ordinal))
            {
                throw new PlatformForbiddenException(
                    $"Customer API key does not grant access to OpenAPI specification for application '{requestedAppId}'.");
            }

            IReadOnlyList<ApiGrant> grants = await _openApiRepo.ListGrantsByAppAsync(caller.App.AppId, ct).ConfigureAwait(false);
            return OpenApiEndpointCatalog.BuildCustomerOpenApiJson(grants, caller.App.Name);
        }

        if (platformActor is not null)
        {
            if (requestedAppId is null)
            {
                return OpenApiEndpointCatalog.BuildCustomerOpenApiJson(null, null);
            }

            // Match all P11 management routes (UsersManage) BEFORE DB lookup to prevent both RBAC bypass and 403-vs-404 enumeration oracle!
            PlatformAuthorization.EnsurePermission(platformActor, PlatformPermission.UsersManage);

            ApiApplication app = await _openApiRepo.GetAppAsync(requestedAppId, ct).ConfigureAwait(false)
                ?? throw new PlatformNotFoundException($"API application '{requestedAppId}' was not found.");
            PlatformAuthorization.ResolveAuthorizedTenant(platformActor, app.TenantId);

            IReadOnlyList<ApiGrant> grants = await _openApiRepo.ListGrantsByAppAsync(app.AppId, ct).ConfigureAwait(false);
            return OpenApiEndpointCatalog.BuildCustomerOpenApiJson(grants, app.Name);
        }

        if (requestedAppId is not null)
        {
            throw new PlatformUnauthorizedException(
                "Authentication is required to inspect an application-scoped OpenAPI specification. Supply X-Maguire-Data-Key or an authorized Platform Bearer token.");
        }

        return OpenApiEndpointCatalog.BuildCustomerOpenApiJson(null, null);
    }

    // ── Customer Data API Authentication & Execution (/api/data/v1/*) ──────────

    public async Task<CustomerAuthContext> AuthenticateCustomerKeyAsync(string? rawPlainKey, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(rawPlainKey))
        {
            throw new PlatformUnauthorizedException("A valid customer API key is required in X-Maguire-Data-Key or Authorization: Bearer.");
        }

        string trimmed = rawPlainKey.Trim();
        int sepIdx = trimmed.LastIndexOf('_');
        if (!trimmed.StartsWith(KeyPrefixHeader, StringComparison.Ordinal) || sepIdx <= KeyPrefixHeader.Length)
        {
            throw new PlatformUnauthorizedException("Malformed customer API key.");
        }

        string prefix = trimmed[..sepIdx];
        // Query live DB state on every request — zero local auth cache!
        ApiKey? key = await _openApiRepo.GetKeyByPrefixAsync(prefix, ct).ConfigureAwait(false);
        if (key is null)
        {
            throw new PlatformUnauthorizedException("Invalid customer API key.");
        }

        byte[] expectedBytes = Encoding.ASCII.GetBytes(key.SecretSha256);
        byte[] providedBytes = Encoding.ASCII.GetBytes(ComputeSha256Hex(trimmed));
        if (expectedBytes.Length != providedBytes.Length ||
            !CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes))
        {
            throw new PlatformUnauthorizedException("Invalid customer API key.");
        }

        if (!string.Equals(key.Status, "Active", StringComparison.OrdinalIgnoreCase))
        {
            throw new PlatformUnauthorizedException("Customer API key has been revoked.");
        }

        DateTimeOffset now = _timeProvider.GetUtcNow();
        if (key.ExpiresAtUtc.HasValue && key.ExpiresAtUtc.Value <= now)
        {
            throw new PlatformUnauthorizedException("Customer API key has expired.");
        }

        ApiApplication? app = await _openApiRepo.GetAppAsync(key.AppId, ct).ConfigureAwait(false);
        if (app is null || !app.IsActive)
        {
            throw new PlatformForbiddenException("Customer API application is disabled.");
        }

        ApiClient? client = await _openApiRepo.GetClientAsync(app.ClientId, ct).ConfigureAwait(false);
        if (client is null || !client.IsActive)
        {
            throw new PlatformForbiddenException("Customer API client account is disabled.");
        }

        await _openApiRepo.TouchKeyLastUsedAsync(key.KeyId, now, ct).ConfigureAwait(false);
        return new CustomerAuthContext(client, app, key);
    }

    public async Task<DataCatalogQueryResponseDto> ExecuteStoredCatalogQueryAsync(
        CustomerAuthContext caller,
        string? spiderId,
        int limit,
        CancellationToken ct = default)
    {
        string requestId = NewRequestId();
        Stopwatch sw = Stopwatch.StartNew();
        DateTimeOffset now = _timeProvider.GetUtcNow();
        const string endpointId = OpenApiEndpointCatalog.CatalogItemsEndpointId;
        const string version = OpenApiEndpointCatalog.VersionV1;

        ApiGrant grant = await RequireGrantAndRateLimitAsync(caller, endpointId, version, requestId, sw, now, ct).ConfigureAwait(false);
        QuotaReservationResult quota = await ReserveQuotaOrThrowAsync(caller, grant, requestId, sw, now, ct).ConfigureAwait(false);

        try
        {
            // StoredQuery strictly reads platform-stored artifacts scoped to server-bound tenant without launching any Run!
            IReadOnlyList<SpiderArtifactRegistration> artifacts = await _platformRepo
                .ListSpiderArtifactsForRuntimeAsync(caller.App.RuntimeId, caller.App.TenantId, ct)
                .ConfigureAwait(false);

            List<DataCatalogItemDto> items = [];
            foreach (SpiderArtifactRegistration a in artifacts)
            {
                IReadOnlyList<string> ids = a.SpiderIds is { Count: > 0 } ? a.SpiderIds : [a.SpiderId];
                foreach (string sid in ids)
                {
                    if (!string.IsNullOrWhiteSpace(spiderId) && !string.Equals(sid, spiderId.Trim(), StringComparison.Ordinal))
                    {
                        continue;
                    }

                    items.Add(new DataCatalogItemDto(
                        ItemId: $"{a.PackageId}:{sid}:{a.Version}",
                        Kind: "SpiderCatalogEntry",
                        Name: sid,
                        Version: a.Version,
                        State: a.LifecycleState,
                        PackageId: a.PackageId,
                        UpdatedAtUtc: a.UpdatedAtUtc));
                }
            }

            int bounded = Math.Clamp(limit, 1, 100);
            DataCatalogItemDto[] slice = items.Take(bounded).ToArray();
            DataCatalogQueryResponseDto response = new(
                RequestId: requestId,
                Dataset: "stored-catalog",
                ReturnedCount: slice.Length,
                Items: slice,
                AsOfUtc: _timeProvider.GetUtcNow());

            await WriteCallLogAsync(caller, requestId, endpointId, version, 200, "Succeeded", (int)sw.ElapsedMilliseconds, now, runId: null, completedAtUtc: _timeProvider.GetUtcNow(), ct: ct).ConfigureAwait(false);
            return response;
        }
        catch (Exception ex)
        {
            if (!grant.BillOnFailure)
            {
                await _openApiRepo.RefundQuotaAsync(quota.ReservedUsageKeys, _timeProvider.GetUtcNow(), ct).ConfigureAwait(false);
            }

            (int errStatus, string errCode) = MapExceptionToHttpStatus(ex);
            await WriteCallLogAsync(caller, requestId, endpointId, version, errStatus, errCode, (int)sw.ElapsedMilliseconds, now, ct: ct).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<RealtimeExtractResponseDto> ExecuteRealtimeExtractAsync(
        CustomerAuthContext caller,
        byte[] rawPayloadBytes,
        string? idempotencyKey,
        CancellationToken ct = default)
    {
        string requestId = NewRequestId();
        Stopwatch sw = Stopwatch.StartNew();
        DateTimeOffset now = _timeProvider.GetUtcNow();
        const string endpointId = OpenApiEndpointCatalog.RealtimeExtractEndpointId;
        const string version = OpenApiEndpointCatalog.VersionV1;

        ApiGrant grant = await RequireGrantAndRateLimitAsync(caller, endpointId, version, requestId, sw, now, ct).ConfigureAwait(false);

        RealtimeExtractRequest req;
        try
        {
            req = ParseAndValidateStrictCustomerJson<RealtimeExtractRequest>(rawPayloadBytes);
        }
        catch (PlatformDomainException ex)
        {
            (int errStatus, string errCode) = MapExceptionToHttpStatus(ex);
            await WriteCallLogAsync(caller, requestId, endpointId, version, errStatus, errCode, (int)sw.ElapsedMilliseconds, now, ct: ct).ConfigureAwait(false);
            throw;
        }

        if (string.IsNullOrWhiteSpace(req.Query))
        {
            await WriteCallLogAsync(caller, requestId, endpointId, version, 400, "ValidationError", (int)sw.ElapsedMilliseconds, now, ct: ct).ConfigureAwait(false);
            throw new PlatformValidationException("Field 'query' is required.");
        }

        // Atomic pending-row idempotency claim BEFORE reserving quota or invoking spider — prevents concurrent duplicate invocations & double-billing!
        string? normalizedIdem = string.IsNullOrWhiteSpace(idempotencyKey) ? null : idempotencyKey.Trim();
        string requestSha256 = Convert.ToHexStringLower(SHA256.HashData(rawPayloadBytes));
        string? idemKey = null;
        bool idemPendingClaimed = false;

        if (normalizedIdem is not null)
        {
            idemKey = ApiIdempotencyRecord.BuildKey(caller.App.AppId, endpointId, normalizedIdem);
            bool claimed = await _openApiRepo.TryInsertIdempotencyAsync(new ApiIdempotencyRecord(
                IdemKey: idemKey,
                AppId: caller.App.AppId,
                EndpointId: endpointId,
                IdempotencyKey: normalizedIdem,
                RequestSha256: requestSha256,
                RequestId: requestId,
                HttpStatus: 0,
                ResponseJson: string.Empty,
                CreatedAtUtc: now), ct).ConfigureAwait(false);

            if (!claimed)
            {
                ApiIdempotencyRecord? existing = await WaitForIdempotencyRecordAsync(idemKey, requestSha256, ct).ConfigureAwait(false);
                if (existing is not null)
                {
                    if (!FixedTimeEqualsHex(existing.RequestSha256, requestSha256))
                    {
                        await WriteCallLogAsync(caller, requestId, endpointId, version, 409, "IdempotencyConflict", (int)sw.ElapsedMilliseconds, now, ct: ct).ConfigureAwait(false);
                        throw new PlatformConflictException("Idempotency-Key was already used with a different request payload.");
                    }

                    if (existing.HttpStatus > 0 && !string.IsNullOrWhiteSpace(existing.ResponseJson))
                    {
                        RealtimeExtractResponseDto cached = JsonSerializer.Deserialize<RealtimeExtractResponseDto>(
                            existing.ResponseJson,
                            new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
                        await WriteCallLogAsync(
                            caller, requestId, endpointId, version, existing.HttpStatus, "IdempotentReplay",
                            (int)sw.ElapsedMilliseconds, now, invocationId: cached.InvocationId, completedAtUtc: _timeProvider.GetUtcNow(), ct: ct).ConfigureAwait(false);
                        return cached;
                    }

                    await WriteCallLogAsync(caller, requestId, endpointId, version, 409, "IdempotencyInProgress", (int)sw.ElapsedMilliseconds, now, ct: ct).ConfigureAwait(false);
                    throw new PlatformConflictException("A request with this Idempotency-Key is currently in progress. Retry shortly.");
                }

                claimed = await _openApiRepo.TryInsertIdempotencyAsync(new ApiIdempotencyRecord(
                    IdemKey: idemKey,
                    AppId: caller.App.AppId,
                    EndpointId: endpointId,
                    IdempotencyKey: normalizedIdem,
                    RequestSha256: requestSha256,
                    RequestId: requestId,
                    HttpStatus: 0,
                    ResponseJson: string.Empty,
                    CreatedAtUtc: _timeProvider.GetUtcNow()), ct).ConfigureAwait(false);
                if (!claimed)
                {
                    await WriteCallLogAsync(caller, requestId, endpointId, version, 409, "IdempotencyInProgress", (int)sw.ElapsedMilliseconds, now, ct: ct).ConfigureAwait(false);
                    throw new PlatformConflictException("A request with this Idempotency-Key is currently in progress. Retry shortly.");
                }
            }

            idemPendingClaimed = true;
        }

        QuotaReservationResult quota;
        try
        {
            quota = await ReserveQuotaOrThrowAsync(caller, grant, requestId, sw, now, ct).ConfigureAwait(false);
        }
        catch
        {
            if (idemPendingClaimed && idemKey is not null)
            {
                await _openApiRepo.DeletePendingIdempotencyAsync(idemKey, requestId, ct).ConfigureAwait(false);
            }

            throw;
        }

        bool invocationSucceeded = false;
        try
        {
            RealtimeSpiderInvocationOutcome outcome = await _realtimeInvoker.InvokeAsync(caller, req, ct).ConfigureAwait(false);
            if (outcome.Steps.Count == 0)
            {
                throw new PlatformServiceUnavailableException("Realtime spider invocation produced no completed steps.");
            }

            // Strict success allowlist: ONLY Succeeded or Completed counts as success!
            RealtimeSpiderStepResultDto? failedStep = outcome.Steps.FirstOrDefault(static s =>
                !string.Equals(s.Status, "Succeeded", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(s.Status, "Completed", StringComparison.OrdinalIgnoreCase));
            if (failedStep is not null)
            {
                string detail = outcome.Warnings.Count > 0
                    ? string.Join("; ", outcome.Warnings)
                    : $"Realtime spider step '{failedStep.StepName}' ended with non-success status '{failedStep.Status}'.";
                throw new PlatformServiceUnavailableException(detail);
            }

            invocationSucceeded = true;
            DateTimeOffset completedAt = _timeProvider.GetUtcNow();
            RealtimeExtractResponseDto response = new(
                RequestId: requestId,
                InvocationId: outcome.InvocationId,
                SpiderInvocationsCount: outcome.Steps.Count,
                Status: "Completed",
                Results: outcome.Steps,
                Warnings: outcome.Warnings,
                OccurredAtUtc: completedAt);

            if (idemPendingClaimed && idemKey is not null)
            {
                string responseJson = JsonSerializer.Serialize(response, new JsonSerializerOptions(JsonSerializerDefaults.Web));
                await _openApiRepo.UpdateIdempotencyResponseAsync(idemKey, requestId, 200, responseJson, ct).ConfigureAwait(false);
                idemPendingClaimed = false;
            }

            await WriteCallLogAsync(
                caller, requestId, endpointId, version, 200, "Succeeded", (int)sw.ElapsedMilliseconds, now,
                runId: outcome.SpiderRunIds.FirstOrDefault(),
                secondaryRunIds: outcome.SpiderRunIds.Count > 1 ? outcome.SpiderRunIds.Skip(1).ToArray() : null,
                invocationId: outcome.InvocationId,
                completedAtUtc: completedAt,
                ct: ct).ConfigureAwait(false);

            return response;
        }
        catch (Exception ex)
        {
            if (!invocationSucceeded && idemPendingClaimed && idemKey is not null)
            {
                await _openApiRepo.DeletePendingIdempotencyAsync(idemKey, requestId, ct).ConfigureAwait(false);
            }

            if (!invocationSucceeded && !grant.BillOnFailure)
            {
                await _openApiRepo.RefundQuotaAsync(quota.ReservedUsageKeys, _timeProvider.GetUtcNow(), ct).ConfigureAwait(false);
            }

            (int errStatus, string errCode) = MapExceptionToHttpStatus(ex);
            await WriteCallLogAsync(caller, requestId, endpointId, version, errStatus, errCode, (int)sw.ElapsedMilliseconds, now, ct: ct).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<AsyncJobAcceptedResponseDto> SubmitAsyncJobAsync(
        CustomerAuthContext caller,
        byte[] rawPayloadBytes,
        string? idempotencyKey,
        CancellationToken ct = default)
    {
        string requestId = NewRequestId();
        Stopwatch sw = Stopwatch.StartNew();
        DateTimeOffset now = _timeProvider.GetUtcNow();
        const string endpointId = OpenApiEndpointCatalog.AsyncJobsEndpointId;
        const string version = OpenApiEndpointCatalog.VersionV1;

        ApiGrant grant = await RequireGrantAndRateLimitAsync(caller, endpointId, version, requestId, sw, now, ct).ConfigureAwait(false);

        AsyncJobSubmitRequest req;
        try
        {
            req = rawPayloadBytes.Length == 0
                ? new AsyncJobSubmitRequest()
                : ParseAndValidateStrictCustomerJson<AsyncJobSubmitRequest>(rawPayloadBytes);
        }
        catch (PlatformDomainException ex)
        {
            (int errStatus, string errCode) = MapExceptionToHttpStatus(ex);
            await WriteCallLogAsync(caller, requestId, endpointId, version, errStatus, errCode, (int)sw.ElapsedMilliseconds, now, ct: ct).ConfigureAwait(false);
            throw;
        }

        string? normalizedIdem = string.IsNullOrWhiteSpace(idempotencyKey) ? null : idempotencyKey.Trim();
        string requestSha256 = Convert.ToHexStringLower(SHA256.HashData(rawPayloadBytes));
        string? idemKey = null;
        bool idemPendingClaimed = false;

        if (normalizedIdem is not null)
        {
            idemKey = ApiIdempotencyRecord.BuildKey(caller.App.AppId, endpointId, normalizedIdem);
            bool claimed = await _openApiRepo.TryInsertIdempotencyAsync(new ApiIdempotencyRecord(
                IdemKey: idemKey,
                AppId: caller.App.AppId,
                EndpointId: endpointId,
                IdempotencyKey: normalizedIdem,
                RequestSha256: requestSha256,
                RequestId: requestId,
                HttpStatus: 0,
                ResponseJson: string.Empty,
                CreatedAtUtc: now), ct).ConfigureAwait(false);

            if (!claimed)
            {
                ApiIdempotencyRecord? existing = await WaitForIdempotencyRecordAsync(idemKey, requestSha256, ct).ConfigureAwait(false);
                if (existing is not null)
                {
                    if (!FixedTimeEqualsHex(existing.RequestSha256, requestSha256))
                    {
                        await WriteCallLogAsync(caller, requestId, endpointId, version, 409, "IdempotencyConflict", (int)sw.ElapsedMilliseconds, now, ct: ct).ConfigureAwait(false);
                        throw new PlatformConflictException("Idempotency-Key was already used with a different request payload.");
                    }

                    if (existing.HttpStatus > 0 && !string.IsNullOrWhiteSpace(existing.ResponseJson))
                    {
                        AsyncJobAcceptedResponseDto cached = JsonSerializer.Deserialize<AsyncJobAcceptedResponseDto>(
                            existing.ResponseJson, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
                        await WriteCallLogAsync(caller, requestId, endpointId, version, existing.HttpStatus, "IdempotentReplay", (int)sw.ElapsedMilliseconds, now, ct: ct).ConfigureAwait(false);
                        return cached;
                    }

                    await WriteCallLogAsync(caller, requestId, endpointId, version, 409, "IdempotencyInProgress", (int)sw.ElapsedMilliseconds, now, ct: ct).ConfigureAwait(false);
                    throw new PlatformConflictException("A request with this Idempotency-Key is currently in progress. Retry shortly.");
                }

                claimed = await _openApiRepo.TryInsertIdempotencyAsync(new ApiIdempotencyRecord(
                    IdemKey: idemKey,
                    AppId: caller.App.AppId,
                    EndpointId: endpointId,
                    IdempotencyKey: normalizedIdem,
                    RequestSha256: requestSha256,
                    RequestId: requestId,
                    HttpStatus: 0,
                    ResponseJson: string.Empty,
                    CreatedAtUtc: _timeProvider.GetUtcNow()), ct).ConfigureAwait(false);
                if (!claimed)
                {
                    await WriteCallLogAsync(caller, requestId, endpointId, version, 409, "IdempotencyInProgress", (int)sw.ElapsedMilliseconds, now, ct: ct).ConfigureAwait(false);
                    throw new PlatformConflictException("A request with this Idempotency-Key is currently in progress. Retry shortly.");
                }
            }

            idemPendingClaimed = true;
        }

        QuotaReservationResult quota;
        try
        {
            quota = await ReserveQuotaOrThrowAsync(caller, grant, requestId, sw, now, ct).ConfigureAwait(false);
        }
        catch
        {
            if (idemPendingClaimed && idemKey is not null)
            {
                await _openApiRepo.DeletePendingIdempotencyAsync(idemKey, requestId, ct).ConfigureAwait(false);
            }

            throw;
        }

        bool runCreated = false;
        try
        {
            // Resolve spider, version, operation & datasource strictly on the server for caller.App.TenantId!
            IReadOnlyList<SpiderArtifactRegistration> artifacts = await _platformRepo
                .ListSpiderArtifactsForRuntimeAsync(caller.App.RuntimeId, caller.App.TenantId, ct)
                .ConfigureAwait(false);
            SpiderArtifactRegistration? targetArtifact = artifacts
                .OrderByDescending(static a => a.IsDefaultActive)
                .ThenByDescending(static a => a.UpdatedAtUtc)
                .FirstOrDefault();

            string spiderId = _asyncJobOptions.DefaultSpiderId ?? targetArtifact?.SpiderId
                ?? throw new PlatformValidationException("No server-configured spider is available for async jobs in this tenant.");
            string? spiderVersion = _asyncJobOptions.DefaultSpiderVersion ?? targetArtifact?.Version;
            string solutionId = _asyncJobOptions.DefaultSolutionId ?? "general";

            IRuntimeControlGateway gw = await _gatewayProvider.GetGatewayAsync(caller.App.RuntimeId, ct).ConfigureAwait(false);
            string targetOp = _asyncJobOptions.DefaultOperation ?? req.Operation ?? "catalog.list";
            if (string.IsNullOrWhiteSpace(_asyncJobOptions.DefaultOperation) && string.IsNullOrWhiteSpace(req.Operation))
            {
                try
                {
                    RuntimeSpiderOperationsDto ops = await gw.GetSpiderOperationsAsync(spiderId, spiderVersion, ct).ConfigureAwait(false);
                    if (ops.Operations.Count > 0)
                    {
                        targetOp = ops.Operations[0].OperationId;
                    }
                }
                catch (Exception) when (!ct.IsCancellationRequested)
                {
                }
            }

            IReadOnlyList<AuthorizedDataSource> dataSources = await _platformRepo
                .ListDataSourcesAsync(caller.App.TenantId, ct)
                .ConfigureAwait(false);
            AuthorizedDataSource? activeDs = !string.IsNullOrWhiteSpace(_asyncJobOptions.DefaultDataSourceId)
                ? dataSources.FirstOrDefault(d => string.Equals(d.DataSourceId, _asyncJobOptions.DefaultDataSourceId, StringComparison.Ordinal))
                : dataSources.FirstOrDefault(static d => d.IsActive);
            string? dataSourceId = _asyncJobOptions.DefaultDataSourceId ?? activeDs?.DataSourceId;
            string? defaultBaseUri = DefaultRealtimeSpiderInvoker.ResolveDefaultBaseUri(activeDs);

            JsonElement taskInput;
            if (_asyncJobOptions.DefaultInputBuilder is not null)
            {
                taskInput = _asyncJobOptions.DefaultInputBuilder(caller, req);
            }
            else if (req.Parameters.HasValue && req.Parameters.Value.ValueKind == JsonValueKind.Object)
            {
                taskInput = req.Parameters.Value;
            }
            else if (!string.IsNullOrWhiteSpace(defaultBaseUri))
            {
                taskInput = JsonSerializer.SerializeToElement(new
                {
                    baseUri = defaultBaseUri,
                    topic = req.Dataset ?? "default",
                    dataset = req.Dataset ?? "default",
                    referenceCode = req.ReferenceCode,
                });
            }
            else
            {
                taskInput = JsonSerializer.SerializeToElement(new { dataset = req.Dataset ?? "default", referenceCode = req.ReferenceCode });
            }

            RejectPlaintextSigningSecretIfPresent(taskInput);

            if (activeDs is { HasSigningSecret: true })
            {
                (AuthorizedDataSource ds, string? encryptedSecret)? dsWithSecret = await _platformRepo
                    .GetDataSourceWithSecretAsync(activeDs.DataSourceId, ct)
                    .ConfigureAwait(false);
                AuthorizedDataSource dsRecord = dsWithSecret?.ds ?? activeDs;
                string canonicalSecretRef = string.IsNullOrWhiteSpace(dsRecord.SecretRef)
                    ? PlatformAuthorization.BuildDefaultDataSourceSecretRef(dsRecord.TenantId, dsRecord.DataSourceId)
                    : PlatformAuthorization.ValidateAndNormalizeSecretRef(dsRecord.SecretRef);

                if (_secretService is not null)
                {
                    string? resolvedSecret;
                    try
                    {
                        resolvedSecret = _secretService.ResolveSecret(dsRecord, dsWithSecret?.encryptedSecret);
                    }
                    catch (Exception ex) when (ex is CryptographicException or FormatException or InvalidOperationException)
                    {
                        throw new PlatformValidationException(
                            $"DataSource '{dsRecord.DataSourceId}' secret for secretRef '{canonicalSecretRef}' failed decryption: {ex.Message}");
                    }

                    if (string.IsNullOrWhiteSpace(resolvedSecret))
                    {
                        throw new PlatformValidationException(
                            $"DataSource '{dsRecord.DataSourceId}' secret for secretRef '{canonicalSecretRef}' could not be resolved or decrypted.");
                    }

                    await gw.PutTenantSecretAsync(dsRecord.TenantId, canonicalSecretRef, resolvedSecret, ct).ConfigureAwait(false);
                }

                taskInput = AttachCanonicalSecretRef(taskInput, canonicalSecretRef);
            }

            RuntimeTaskSubmissionDto[] tasks =
            [
                new(
                    Kind: "Operation",
                    TargetName: targetOp,
                    Input: taskInput,
                    BusinessKey: string.IsNullOrWhiteSpace(req.ReferenceCode) ? requestId : req.ReferenceCode.Trim(),
                    SourceId: dataSourceId),
            ];

            RuntimeRunDto createdRun = await gw.CreateRunWithSourceAsync(
                tenantId: caller.App.TenantId,
                solutionId: solutionId,
                spiderId: spiderId,
                spiderVersion: spiderVersion,
                sealInput: true,
                idempotencyKey: $"openapi-{requestId}",
                tasks: tasks,
                sourceKind: "CustomerApi",
                planId: null,
                ct: ct).ConfigureAwait(false);
            runCreated = true;

            AsyncJobAcceptedResponseDto response = new(
                RequestId: requestId,
                Status: "Accepted",
                StatusUrl: $"/api/data/v1/jobs/{requestId}",
                OccurredAtUtc: _timeProvider.GetUtcNow());

            await _platformRepo.UpsertRunBindingAsync(new ManagedRunBinding(
                RunId: createdRun.RunId,
                TenantId: caller.App.TenantId,
                SolutionId: createdRun.SolutionId,
                SpiderId: createdRun.SpiderId,
                SpiderVersion: createdRun.SpiderVersion,
                DataSourceId: dataSourceId,
                State: createdRun.State,
                IsInputSealed: createdRun.IsInputSealed,
                CreatedBy: $"api-app:{caller.App.AppId}",
                CreatedAtUtc: createdRun.CreatedAtUtc,
                UpdatedAtUtc: createdRun.UpdatedAtUtc,
                RuntimeId: caller.App.RuntimeId,
                SourceKind: "CustomerApi",
                PlanId: null), ct).ConfigureAwait(false);

            if (idemPendingClaimed && idemKey is not null)
            {
                string responseJson = JsonSerializer.Serialize(response, new JsonSerializerOptions(JsonSerializerDefaults.Web));
                await _openApiRepo.UpdateIdempotencyResponseAsync(idemKey, requestId, 202, responseJson, ct).ConfigureAwait(false);
                idemPendingClaimed = false;
            }

            await WriteCallLogAsync(
                caller, requestId, endpointId, version, 202, "Accepted", (int)sw.ElapsedMilliseconds, now,
                runId: createdRun.RunId,
                isAcceptedAsync: true,
                completedAtUtc: null,
                ct: ct).ConfigureAwait(false);

            return response;
        }
        catch (Exception ex)
        {
            // Never delete idempotency fence or refund quota once a live Run has already been created on the Host!
            if (!runCreated && idemPendingClaimed && idemKey is not null)
            {
                await _openApiRepo.DeletePendingIdempotencyAsync(idemKey, requestId, ct).ConfigureAwait(false);
            }

            if (!runCreated && !grant.BillOnFailure)
            {
                await _openApiRepo.RefundQuotaAsync(quota.ReservedUsageKeys, _timeProvider.GetUtcNow(), ct).ConfigureAwait(false);
            }

            (int errStatus, string errCode) = MapExceptionToHttpStatus(ex);
            await WriteCallLogAsync(caller, requestId, endpointId, version, errStatus, errCode, (int)sw.ElapsedMilliseconds, now, ct: ct).ConfigureAwait(false);
            throw;
        }
    }

    private async Task<ApiIdempotencyRecord?> WaitForIdempotencyRecordAsync(string idemKey, string requestSha256, CancellationToken ct)
    {
        for (int attempt = 0; attempt < 60; attempt++)
        {
            ApiIdempotencyRecord? rec = await _openApiRepo.GetIdempotencyAsync(idemKey, ct).ConfigureAwait(false);
            if (rec is null)
            {
                return null;
            }

            if (!FixedTimeEqualsHex(rec.RequestSha256, requestSha256) || rec.HttpStatus > 0)
            {
                return rec;
            }

            await Task.Delay(50, ct).ConfigureAwait(false);
        }

        return await _openApiRepo.GetIdempotencyAsync(idemKey, ct).ConfigureAwait(false);
    }

    private static (int HttpStatus, string BusinessStatus) MapExceptionToHttpStatus(Exception ex) => ex switch
    {
        PlatformValidationException => (400, "ValidationError"),
        PlatformUnauthorizedException => (401, "Unauthorized"),
        PlatformForbiddenException => (403, "Forbidden"),
        PlatformNotFoundException => (404, "NotFound"),
        PlatformConflictException => (409, "Conflict"),
        PlatformRateLimitedException => (429, "RateLimited"),
        PlatformPayloadTooLargeException => (413, "PayloadTooLarge"),
        PlatformServiceUnavailableException => (503, "DegradedFailure"),
        _ => (500, "ServerError"),
    };

    public async Task<AsyncJobStatusResponseDto> GetAsyncJobStatusAsync(
        CustomerAuthContext caller,
        string jobRequestId,
        CancellationToken ct = default)
    {
        Stopwatch sw = Stopwatch.StartNew();
        DateTimeOffset now = _timeProvider.GetUtcNow();
        await RequireGrantOnlyAsync(caller, OpenApiEndpointCatalog.AsyncJobsEndpointId, OpenApiEndpointCatalog.VersionV1, ct).ConfigureAwait(false);

        ApiCallLog jobLog = await RequireOwnedJobLogAsync(caller, jobRequestId, ct).ConfigureAwait(false);
        IRuntimeControlGateway gw = await _gatewayProvider.GetGatewayAsync(jobLog.RuntimeId, ct).ConfigureAwait(false);

        RuntimeRunDto? run = await gw.GetRunAsync(jobLog.RunId!, ct).ConfigureAwait(false);
        RuntimeRunProgressDto? progress = await gw.GetRunProgressAsync(jobLog.RunId!, ct).ConfigureAwait(false);

        string status = run?.State ?? jobLog.BusinessStatus;
        bool isTerminal = status is "Succeeded" or "Failed" or "CompletedWithErrors" or "Cancelled";
        DateTimeOffset? completedAt = jobLog.CompletedAtUtc;
        if (isTerminal && !completedAt.HasValue)
        {
            completedAt = run?.TerminalAtUtc ?? now;
            await _openApiRepo.UpdateCallLogCompletionAsync(jobLog.RequestId, status, completedAt.Value, ct).ConfigureAwait(false);
        }

        JsonElement? resultsJson = null;
        try
        {
            resultsJson = await gw.GetRunResultsAsync(jobLog.RunId!, null, 50, null, ct).ConfigureAwait(false);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
        }

        List<AsyncJobAssetSummaryDto> assetSummaries = [];
        try
        {
            RuntimeRunAssetsPageDto assetsPage = await gw.GetRunAssetsAsync(jobLog.RunId!, null, 50, ct).ConfigureAwait(false);
            foreach (RuntimeRunAssetReferenceDto a in assetsPage.Items)
            {
                assetSummaries.Add(new AsyncJobAssetSummaryDto(
                    a.ReferenceId,
                    a.SafeFileName,
                    a.ContentType,
                    a.LengthBytes,
                    a.Sha256Digest,
                    $"/api/data/v1/jobs/{jobLog.RequestId}/assets/{a.ReferenceId}/content"));
            }
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
        }

        await WriteCallLogAsync(
            caller, NewRequestId(), OpenApiEndpointCatalog.AsyncJobsEndpointId, OpenApiEndpointCatalog.VersionV1,
            200, "StatusPoll", (int)sw.ElapsedMilliseconds, now, runId: jobLog.RunId, completedAtUtc: _timeProvider.GetUtcNow(), ct: ct).ConfigureAwait(false);

        return new AsyncJobStatusResponseDto(
            RequestId: jobLog.RequestId,
            Status: status,
            IsCompleted: isTerminal,
            SubmittedAtUtc: jobLog.OccurredAtUtc,
            CompletedAtUtc: completedAt,
            Progress: progress is null ? null : JsonSerializer.SerializeToElement(progress, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
            Results: resultsJson,
            Assets: assetSummaries,
            AsOfUtc: _timeProvider.GetUtcNow());
    }

    public async Task<RuntimeAssetContentHandle?> OpenAsyncJobAssetContentAsync(
        CustomerAuthContext caller,
        string jobRequestId,
        long referenceId,
        CancellationToken ct = default)
    {
        await RequireGrantOnlyAsync(caller, OpenApiEndpointCatalog.AsyncJobsEndpointId, OpenApiEndpointCatalog.VersionV1, ct).ConfigureAwait(false);
        ApiCallLog jobLog = await RequireOwnedJobLogAsync(caller, jobRequestId, ct).ConfigureAwait(false);
        IRuntimeControlGateway gw = await _gatewayProvider.GetGatewayAsync(jobLog.RuntimeId, ct).ConfigureAwait(false);
        return await gw.OpenRunAssetContentAsync(jobLog.RunId!, referenceId, ct).ConfigureAwait(false);
    }

    private async Task<ApiCallLog> RequireOwnedJobLogAsync(CustomerAuthContext caller, string jobRequestId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(jobRequestId))
        {
            throw new PlatformValidationException("Job requestId is required.");
        }

        ApiCallLog? jobLog = await _openApiRepo.GetCallLogByRequestIdAsync(jobRequestId.Trim(), ct).ConfigureAwait(false);
        if (jobLog is null || !jobLog.IsAcceptedAsync || string.IsNullOrWhiteSpace(jobLog.RunId))
        {
            throw new PlatformNotFoundException($"Job '{jobRequestId}' was not found.");
        }

        // Strict cross-customer ownership isolation!
        if (!string.Equals(jobLog.AppId, caller.App.AppId, StringComparison.Ordinal) ||
            !string.Equals(jobLog.ClientId, caller.Client.ClientId, StringComparison.Ordinal))
        {
            throw new PlatformForbiddenException($"Job '{jobRequestId}' does not belong to the caller application.");
        }

        return jobLog;
    }

    private static bool IsTenantAllowed(ApiGrant grant, string tenantId) =>
        grant.AllowedTenants is not { Count: > 0 } ||
        grant.AllowedTenants.Any(t => string.Equals(t, tenantId, StringComparison.Ordinal));

    private async Task<ApiGrant> RequireGrantOnlyAsync(
        CustomerAuthContext caller,
        string endpointId,
        string version,
        CancellationToken ct)
    {
        IReadOnlyList<ApiGrant> grants = await _openApiRepo.ListGrantsByAppAsync(caller.App.AppId, ct).ConfigureAwait(false);
        ApiGrant? grant = grants.FirstOrDefault(g =>
            string.Equals(g.EndpointId, endpointId, StringComparison.Ordinal) &&
            string.Equals(g.Version, version, StringComparison.OrdinalIgnoreCase) &&
            g.Enabled);
        if (grant is null)
        {
            throw new PlatformForbiddenException(
                $"Application '{caller.App.AppId}' is not granted access to endpoint '{endpointId}' ({version}).");
        }

        if (!IsTenantAllowed(grant, caller.App.TenantId))
        {
            throw new PlatformForbiddenException(
                $"Grant for endpoint '{endpointId}' ({version}) does not permit tenant '{caller.App.TenantId}'.");
        }

        return grant;
    }

    private async Task<ApiGrant> RequireGrantAndRateLimitAsync(
        CustomerAuthContext caller,
        string endpointId,
        string version,
        string requestId,
        Stopwatch sw,
        DateTimeOffset now,
        CancellationToken ct)
    {
        IReadOnlyList<ApiGrant> grants = await _openApiRepo.ListGrantsByAppAsync(caller.App.AppId, ct).ConfigureAwait(false);
        ApiGrant? grant = grants.FirstOrDefault(g =>
            string.Equals(g.EndpointId, endpointId, StringComparison.Ordinal) &&
            string.Equals(g.Version, version, StringComparison.OrdinalIgnoreCase) &&
            g.Enabled);

        if (grant is null)
        {
            await WriteCallLogAsync(caller, requestId, endpointId, version, 403, "NotGranted", (int)sw.ElapsedMilliseconds, now, ct: ct).ConfigureAwait(false);
            throw new PlatformForbiddenException($"Application '{caller.App.AppId}' is not granted access to endpoint '{endpointId}' ({version}).");
        }

        if (!IsTenantAllowed(grant, caller.App.TenantId))
        {
            await WriteCallLogAsync(caller, requestId, endpointId, version, 403, "TenantNotAllowed", (int)sw.ElapsedMilliseconds, now, ct: ct).ConfigureAwait(false);
            throw new PlatformForbiddenException($"Grant for endpoint '{endpointId}' ({version}) does not permit tenant '{caller.App.TenantId}'.");
        }

        if (grant.RateLimitPerMinute is > 0 &&
            !_rateLimiter.TryAcquire(caller.App.AppId, endpointId, grant.RateLimitPerMinute.Value))
        {
            await WriteCallLogAsync(caller, requestId, endpointId, version, 429, "RateLimited", (int)sw.ElapsedMilliseconds, now, ct: ct).ConfigureAwait(false);
            throw new PlatformRateLimitedException($"Per-minute rate limit ({grant.RateLimitPerMinute.Value}/min) exceeded for '{endpointId}'.");
        }

        return grant;
    }

    private async Task<QuotaReservationResult> ReserveQuotaOrThrowAsync(
        CustomerAuthContext caller,
        ApiGrant grant,
        string requestId,
        Stopwatch sw,
        DateTimeOffset now,
        CancellationToken ct)
    {
        QuotaReservationResult res = await _openApiRepo.TryReserveQuotaAsync(
            caller.App.AppId,
            grant.EndpointId,
            grant.DailyQuota,
            grant.MonthlyQuota,
            grant.TimeZoneId,
            now,
            ct).ConfigureAwait(false);

        if (!res.Allowed)
        {
            string reason = res.DeniedReason ?? "QuotaExceeded";
            await WriteCallLogAsync(caller, requestId, grant.EndpointId, grant.Version, 429, reason, (int)sw.ElapsedMilliseconds, now, ct: ct).ConfigureAwait(false);
            throw new PlatformRateLimitedException($"{reason} exceeded for application '{caller.App.AppId}' on endpoint '{grant.EndpointId}'.");
        }

        return res;
    }

    private Task WriteCallLogAsync(
        CustomerAuthContext caller,
        string requestId,
        string endpointId,
        string version,
        int httpStatus,
        string businessStatus,
        int durationMs,
        DateTimeOffset occurredAtUtc,
        string? runId = null,
        IReadOnlyList<string>? secondaryRunIds = null,
        string? invocationId = null,
        bool isAcceptedAsync = false,
        DateTimeOffset? completedAtUtc = null,
        CancellationToken ct = default) =>
        _openApiRepo.InsertCallLogAsync(new ApiCallLog(
            CallLogId: $"log_{Guid.NewGuid():N}",
            RequestId: requestId,
            ClientId: caller.Client.ClientId,
            AppId: caller.App.AppId,
            KeyId: caller.Key.KeyId,
            RuntimeId: caller.App.RuntimeId,
            TenantId: caller.App.TenantId,
            EndpointId: endpointId,
            EndpointVersion: version,
            HttpStatus: httpStatus,
            BusinessStatus: businessStatus,
            DurationMs: Math.Max(0, durationMs),
            OccurredAtUtc: occurredAtUtc,
            RunId: runId,
            SecondaryRunIds: secondaryRunIds,
            InvocationId: invocationId,
            IsAcceptedAsync: isAcceptedAsync,
            CompletedAtUtc: completedAtUtc), ct);

    private static T ParseAndValidateStrictCustomerJson<T>(byte[] rawBytes)
    {
        if (rawBytes.Length == 0)
        {
            throw new PlatformValidationException("Request JSON body is required.");
        }

        using JsonDocument doc = JsonDocument.Parse(rawBytes);
        StrictJsonValidator.EnsureNoDuplicatePropertiesCaseInsensitive(doc.RootElement);
        RejectPlaintextSigningSecretIfPresent(doc.RootElement);
        EnsureNoForbiddenCustomerOverrides(doc.RootElement);
        return doc.RootElement.Deserialize<T>(new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new PlatformValidationException("Request JSON body deserialized to null.");
    }

    private static void RejectPlaintextSigningSecretIfPresent(JsonElement element)
    {
        if (ContainsJsonPropertyRecursive(element, "signingSecret"))
        {
            throw new PlatformValidationException(
                "Plaintext 'signingSecret' is forbidden in customer API inputs; configure an AuthorizedDataSource vault secret instead.");
        }
    }

    private static bool ContainsJsonPropertyRecursive(JsonElement element, string propertyName)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (JsonProperty prop in element.EnumerateObject())
                {
                    if (string.Equals(prop.Name, propertyName, StringComparison.OrdinalIgnoreCase) ||
                        ContainsJsonPropertyRecursive(prop.Value, propertyName))
                    {
                        return true;
                    }
                }

                return false;
            case JsonValueKind.Array:
                foreach (JsonElement item in element.EnumerateArray())
                {
                    if (ContainsJsonPropertyRecursive(item, propertyName))
                    {
                        return true;
                    }
                }

                return false;
            default:
                return false;
        }
    }

    private static JsonElement AttachCanonicalSecretRef(JsonElement input, string canonicalSecretRef)
    {
        if (input.ValueKind != JsonValueKind.Object)
        {
            return input;
        }

        JsonObject? mutable = JsonNode.Parse(input.GetRawText()) as JsonObject;
        if (mutable is null)
        {
            return input;
        }

        string[] existingSecretKeys = mutable
            .Select(static kvp => kvp.Key)
            .Where(static k =>
                string.Equals(k, "secretRef", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(k, "signingSecret", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        foreach (string key in existingSecretKeys)
        {
            mutable.Remove(key);
        }

        mutable["secretRef"] = canonicalSecretRef;
        return JsonSerializer.SerializeToElement(mutable);
    }

    private static void EnsureNoForbiddenCustomerOverrides(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty p in element.EnumerateObject())
            {
                if (ForbiddenCustomerFields.Contains(p.Name))
                {
                    throw new PlatformForbiddenException(
                        $"Field '{p.Name}' is server-controlled and cannot be supplied by customer API callers.");
                }

                EnsureNoForbiddenCustomerOverrides(p.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in element.EnumerateArray())
            {
                EnsureNoForbiddenCustomerOverrides(item);
            }
        }
    }

    private async Task<ApiApplication> RequireAppForAdminAsync(PlatformPrincipal actor, string appId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(appId))
        {
            throw new PlatformValidationException("AppId is required.");
        }

        ApiApplication app = await _openApiRepo.GetAppAsync(appId.Trim(), ct).ConfigureAwait(false)
            ?? throw new PlatformNotFoundException($"API application '{appId}' was not found.");
        PlatformAuthorization.ResolveAuthorizedTenant(actor, app.TenantId);
        return app;
    }

    private static void EnsureAdminPermission(PlatformPrincipal actor) =>
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.UsersManage);

    public static TimeZoneInfo ResolveTimeZoneOrThrow(string timeZoneId)
    {
        if (string.Equals(timeZoneId, "UTC", StringComparison.OrdinalIgnoreCase))
        {
            return TimeZoneInfo.Utc;
        }

        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            throw new PlatformValidationException($"Invalid timeZoneId '{timeZoneId}'.");
        }
    }

    private static string NormalizeIdentifier(string raw, string fieldName)
    {
        string trimmed = raw.Trim();
        if (trimmed.Length is < 2 or > 64 || !trimmed.All(static c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'))
        {
            throw new PlatformValidationException($"Invalid {fieldName} '{raw}'. Use 2..64 ASCII alphanumeric, '-', '_', or '.' characters.");
        }

        return trimmed;
    }

    private static string NewRequestId() => $"req_{Guid.NewGuid():N}";

    private static string ComputeSha256Hex(string plaintext) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(plaintext)));

    private static bool FixedTimeEqualsHex(string left, string right)
    {
        byte[] a = Encoding.ASCII.GetBytes(left);
        byte[] b = Encoding.ASCII.GetBytes(right);
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }

    private static ApiClientDto ToClientDto(ApiClient c) =>
        new(c.ClientId, c.Name, c.ContactEmail, c.TenantId, c.IsActive, c.Notes, c.CreatedAtUtc);

    private static ApiApplicationDto ToAppDto(ApiApplication a, int activeKeys, int grantCount) =>
        new(a.AppId, a.ClientId, a.Name, a.Description, a.TenantId, a.RuntimeId, a.IsActive, activeKeys, grantCount, a.CreatedAtUtc);

    private static ApiKeyDto ToKeyDto(ApiKey k) =>
        new(k.KeyId, k.AppId, k.Label, k.KeyPrefix, k.Status, k.CreatedAtUtc, k.ExpiresAtUtc, k.RevokedAtUtc, k.LastUsedAtUtc);

    private static ApiGrantDto ToGrantDto(ApiGrant g) =>
        new(g.EndpointId, g.Version, g.Enabled, g.RateLimitPerMinute, g.DailyQuota, g.MonthlyQuota, g.AllowedTenants, g.TimeZoneId, g.BillOnFailure);

    private static ApiCallLogEntryDto ToCallLogDto(ApiCallLog l) =>
        new(l.RequestId, l.ClientId, l.AppId, l.KeyId, l.EndpointId, l.EndpointVersion, l.HttpStatus, l.BusinessStatus, l.DurationMs, l.OccurredAtUtc, l.RunId, l.InvocationId, l.IsAcceptedAsync, l.CompletedAtUtc, l.SecondaryRunIds);

    public void Dispose()
    {
        if (_rateLimiter is IDisposable disposable)
        {
            disposable.Dispose();
        }
    }
}
