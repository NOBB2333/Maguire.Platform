using Maguire.Platform.Application.Contracts;
using Maguire.Platform.Application.Ports;
using Maguire.Platform.Domain.Entities;
using Maguire.Platform.Domain.Exceptions;
using Maguire.Platform.Domain.Security;

namespace Maguire.Platform.Application.Services;

public sealed class InMemoryMonitoringSettingsProvider(
    IPlatformShortCache? shortCache = null,
    bool initialSamplingEnabled = true,
    int initialIntervalSeconds = 60,
    int initialRetentionDays = 14,
    int initialCacheTtlSeconds = 5,
    TimeProvider? timeProvider = null) : IMonitoringSettingsProvider
{
    private readonly Lock _gate = new();
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private bool _metricSamplingEnabled = initialSamplingEnabled;
    private int _samplingIntervalSeconds = Math.Clamp(initialIntervalSeconds, 10, 3600);
    private int _metricRetentionDays = Math.Clamp(initialRetentionDays, 1, 365);
    private int _shortCacheTtlSeconds = Math.Clamp(initialCacheTtlSeconds, 1, 10);
    private DateTimeOffset _updatedAtUtc = (timeProvider ?? TimeProvider.System).GetUtcNow();

    public bool MetricSamplingEnabled
    {
        get
        {
            lock (_gate)
            {
                return _metricSamplingEnabled;
            }
        }
    }

    public int SamplingIntervalSeconds
    {
        get
        {
            lock (_gate)
            {
                return _samplingIntervalSeconds;
            }
        }
    }

    public int MetricRetentionDays
    {
        get
        {
            lock (_gate)
            {
                return _metricRetentionDays;
            }
        }
    }

    public int ShortCacheTtlSeconds
    {
        get
        {
            lock (_gate)
            {
                return _shortCacheTtlSeconds;
            }
        }
    }

    public MonitoringSettingsDto GetSettings(string runtimeId, HostCapabilitiesDto? capabilities = null)
    {
        List<MonitoringSettingFlagDto> hostFlags = [];
        if (capabilities is not null)
        {
            hostFlags.Add(new("host.storageProvider", capabilities.StorageProvider, "Maguire.Host (Read-Only)", ReadOnly: true, "Host authoritative persistence engine."));
            hostFlags.Add(new("host.schemaVersion", capabilities.SchemaVersion.ToString(System.Globalization.CultureInfo.InvariantCulture), "Maguire.Host (Read-Only)", ReadOnly: true, "Host database schema version."));
            hostFlags.Add(new("host.role", capabilities.Role, "Maguire.Host (Read-Only)", ReadOnly: true, "Connected Host server role."));
            hostFlags.Add(new("host.packageUploads", capabilities.SupportsPackageUpload ? "enabled" : "disabled", "Maguire.Host (Read-Only)", ReadOnly: true, "Controlled by Host EnablePackageUploads startup option."));
            hostFlags.Add(new("host.runsCatalog", capabilities.SupportsRunCatalog ? "supported" : "unavailable", "Maguire.Host (Read-Only)", ReadOnly: true, "F01 global Run catalog endpoint support."));
            hostFlags.Add(new("host.resourcesSnapshot", capabilities.SupportsResourcesSnapshot ? "supported" : "unavailable", "Maguire.Host (Read-Only)", ReadOnly: true, "F03 read-only resource snapshot support."));
            hostFlags.Add(new("host.workerActivity", capabilities.SupportsWorkerActivity ? "supported" : "unavailable", "Maguire.Host (Read-Only)", ReadOnly: true, "F04 worker activity telemetry support."));
            hostFlags.Add(new("host.runAssets", capabilities.SupportsRunAssets ? "supported" : "unavailable", "Maguire.Host (Read-Only)", ReadOnly: true, "F05 run asset reference streaming support."));
        }

        lock (_gate)
        {
            return new MonitoringSettingsDto(
                RuntimeId: runtimeId,
                MetricSamplingEnabled: _metricSamplingEnabled,
                SamplingIntervalSeconds: _samplingIntervalSeconds,
                MetricRetentionDays: _metricRetentionDays,
                ShortCacheTtlSeconds: _shortCacheTtlSeconds,
                HostReadOnlyFlags: hostFlags,
                UpdatedAtUtc: _updatedAtUtc);
        }
    }

    public MonitoringSettingsDto UpdateSettings(PatchMonitoringSettingsRequest request)
    {
        lock (_gate)
        {
            if (request.MetricSamplingEnabled.HasValue)
            {
                _metricSamplingEnabled = request.MetricSamplingEnabled.Value;
            }

            int? effectiveInterval = request.SamplingIntervalSeconds ?? request.PlatformSamplingIntervalSeconds;
            if (effectiveInterval.HasValue)
            {
                if (effectiveInterval.Value is < 10 or > 3600)
                {
                    throw new PlatformValidationException("SamplingIntervalSeconds must be between 10 and 3600.");
                }

                _samplingIntervalSeconds = effectiveInterval.Value;
            }

            int? effectiveRetention = request.MetricRetentionDays ?? request.PlatformRetentionDays;
            if (effectiveRetention.HasValue)
            {
                if (effectiveRetention.Value is < 1 or > 365)
                {
                    throw new PlatformValidationException("MetricRetentionDays must be between 1 and 365.");
                }

                _metricRetentionDays = effectiveRetention.Value;
            }

            int? effectiveCacheTtl = request.ShortCacheTtlSeconds ?? request.PlatformCacheTtlSeconds;
            if (effectiveCacheTtl.HasValue)
            {
                if (effectiveCacheTtl.Value is < 1 or > 10)
                {
                    throw new PlatformValidationException("ShortCacheTtlSeconds must be between 1 and 10.");
                }

                _shortCacheTtlSeconds = effectiveCacheTtl.Value;
                if (shortCache is not null)
                {
                    shortCache.CurrentTtlSeconds = _shortCacheTtlSeconds;
                }
            }

            _updatedAtUtc = _timeProvider.GetUtcNow();
            return new MonitoringSettingsDto(
                PlatformRuntimeContext.CurrentRuntimeId,
                _metricSamplingEnabled,
                _samplingIntervalSeconds,
                _metricRetentionDays,
                _shortCacheTtlSeconds,
                [],
                _updatedAtUtc);
        }
    }

    public void ApplyPersistedSettings(MonitoringSettingsRecord record)
    {
        lock (_gate)
        {
            _metricSamplingEnabled = record.MetricSamplingEnabled;
            _samplingIntervalSeconds = Math.Clamp(record.SamplingIntervalSeconds, 10, 3600);
            _metricRetentionDays = Math.Clamp(record.MetricRetentionDays, 1, 365);
            _shortCacheTtlSeconds = Math.Clamp(record.ShortCacheTtlSeconds, 1, 10);
            _updatedAtUtc = record.UpdatedAtUtc;
            if (shortCache is not null)
            {
                shortCache.CurrentTtlSeconds = _shortCacheTtlSeconds;
            }
        }
    }
}

public sealed class PlatformSettingsService(
    IPlatformRepository repository,
    IPasswordHasher passwordHasher,
    IMonitoringSettingsProvider monitoringSettings,
    IRuntimeGatewayProvider? gatewayProvider = null,
    PlatformAuthService? authService = null)
{
    public async Task<IReadOnlyList<PlatformRoleRecord>> ListRolesAsync(
        PlatformPrincipal actor,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.UsersManage);
        return await repository.ListRolesAsync(ct).ConfigureAwait(false);
    }

    public async Task<PlatformUserSummary> UpdateUserAsync(
        PlatformPrincipal actor,
        string userId,
        UpdateUserRequest request,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.UsersManage);
        if (string.IsNullOrWhiteSpace(userId))
        {
            throw new PlatformValidationException("UserId is required.");
        }

        PlatformUser existing = await repository.GetUserByIdAsync(userId.Trim(), ct).ConfigureAwait(false)
            ?? throw new PlatformNotFoundException($"User '{userId}' was not found.");

        if (!actor.IsPlatformAdmin && !string.Equals(existing.TenantId, actor.TenantId, StringComparison.Ordinal))
        {
            throw new PlatformForbiddenException($"User '{userId}' belongs to another tenant.");
        }

        string nextTenantId = string.IsNullOrWhiteSpace(request.TenantId)
            ? existing.TenantId
            : PlatformAuthorization.ResolveAuthorizedTenant(actor, request.TenantId);

        (string hash, string salt) = !string.IsNullOrWhiteSpace(request.NewPassword)
            ? passwordHasher.HashPassword(request.NewPassword)
            : (existing.PasswordHash, existing.PasswordSalt);

        PlatformUser updated = existing with
        {
            DisplayName = string.IsNullOrWhiteSpace(request.DisplayName) ? existing.DisplayName : request.DisplayName.Trim(),
            Role = request.Role ?? existing.Role,
            TenantId = nextTenantId,
            IsActive = request.IsActive ?? existing.IsActive,
            PasswordHash = hash,
            PasswordSalt = salt,
        };

        await repository.UpsertUserAsync(updated, ct).ConfigureAwait(false);
        authService?.InvalidateUserCache(updated.UserId);
        await PlatformAuthorization.WriteAuditAsync(
            repository,
            actor,
            updated.TenantId,
            action: "user.update",
            resourceType: "platform_user",
            resourceId: updated.UserId,
            detail: new { updated.Username, updated.DisplayName, Role = updated.Role.ToString(), updated.TenantId, updated.IsActive, PasswordChanged = !string.IsNullOrWhiteSpace(request.NewPassword) },
            ct: ct).ConfigureAwait(false);

        return PlatformAuthService.ToSummary(updated);
    }

    public async Task<MonitoringSettingsDto> GetMonitoringSettingsAsync(
        PlatformPrincipal actor,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.ClusterObserve);
        MonitoringSettingsRecord? persisted = await repository.GetMonitoringSettingsAsync(ct).ConfigureAwait(false);
        if (persisted is not null)
        {
            monitoringSettings.ApplyPersistedSettings(persisted);
        }

        string runtimeId = PlatformRuntimeContext.CurrentRuntimeId;
        HostCapabilitiesDto? caps = null;
        if (gatewayProvider is not null)
        {
            try
            {
                IRuntimeControlGateway gw = await gatewayProvider.GetGatewayAsync(runtimeId, ct).ConfigureAwait(false);
                caps = await gw.GetCapabilitiesAsync(ct).ConfigureAwait(false);
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
            }
        }

        return monitoringSettings.GetSettings(runtimeId, caps);
    }

    public async Task<MonitoringSettingsDto> PatchMonitoringSettingsAsync(
        PlatformPrincipal actor,
        PatchMonitoringSettingsRequest request,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.ClusterObserve);
        if (!actor.IsPlatformAdmin)
        {
            throw new PlatformForbiddenException("Only PlatformAdmin may update monitoring settings.");
        }

        MonitoringSettingsRecord? persisted = await repository.GetMonitoringSettingsAsync(ct).ConfigureAwait(false);
        if (persisted is not null)
        {
            monitoringSettings.ApplyPersistedSettings(persisted);
        }

        MonitoringSettingsDto updated = monitoringSettings.UpdateSettings(request);
        await repository.UpsertMonitoringSettingsAsync(
            new MonitoringSettingsRecord(
                updated.MetricSamplingEnabled,
                updated.SamplingIntervalSeconds,
                updated.MetricRetentionDays,
                updated.ShortCacheTtlSeconds,
                updated.UpdatedAtUtc),
            ct).ConfigureAwait(false);

        string runtimeId = PlatformRuntimeContext.CurrentRuntimeId;
        await PlatformAuthorization.WriteAuditAsync(
            repository,
            actor,
            actor.TenantId,
            action: "monitoring.settings.update",
            resourceType: "monitoring_settings",
            resourceId: runtimeId,
            detail: request,
            ct: ct).ConfigureAwait(false);

        return await GetMonitoringSettingsAsync(actor, ct).ConfigureAwait(false);
    }
}
