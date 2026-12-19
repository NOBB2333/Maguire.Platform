using System.Text.Json;
using System.Text.Json.Nodes;
using Maguire.Platform.Application.Contracts;
using Maguire.Platform.Application.Ports;
using Maguire.Platform.Domain.Entities;
using Maguire.Platform.Domain.Exceptions;
using Maguire.Platform.Domain.Security;

namespace Maguire.Platform.Application.Services;

public sealed class RunAndPlanManagementService(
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

    public async Task<ManagedRunSummaryDto> LaunchRunAsync(
        PlatformPrincipal actor,
        LaunchRunRequest request,
        CancellationToken ct = default)
    {
        return await LaunchRunCoreAsync(actor, request, sourceKind: "PlatformManual", planId: null, ct).ConfigureAwait(false);
    }

    private async Task<ManagedRunSummaryDto> LaunchRunCoreAsync(
        PlatformPrincipal actor,
        LaunchRunRequest request,
        string? sourceKind,
        string? planId,
        CancellationToken ct)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.RunsControl);
        string tenantId = PlatformAuthorization.ResolveAuthorizedTenant(actor, request.TenantId);
        string runtimeId = PlatformRuntimeContext.CurrentRuntimeId;

        if (string.IsNullOrWhiteSpace(request.SpiderId))
        {
            throw new PlatformValidationException("SpiderId is required.");
        }

        string? dataSourceId = string.IsNullOrWhiteSpace(request.DataSourceId) ? null : request.DataSourceId.Trim();
        if (dataSourceId is null)
        {
            throw new PlatformValidationException("An authorized DataSourceId is required for external target execution.");
        }

        (AuthorizedDataSource DataSource, string? EncryptedSigningSecret) boundDs =
            await RequireAuthorizedDataSourceAsync(tenantId, dataSourceId, ct).ConfigureAwait(false);

        IReadOnlyList<RuntimeTaskSubmissionDto>? preparedTasks = await PrepareAndValidateTasksAsync(
            boundDs,
            request.Tasks,
            ct).ConfigureAwait(false);

        string solutionId = string.IsNullOrWhiteSpace(request.SolutionId) ? "general" : request.SolutionId.Trim();
        IRuntimeControlGateway gw = await GetActiveGatewayAsync(ct).ConfigureAwait(false);
        RuntimeRunDto run = await gw.CreateRunWithSourceAsync(
            tenantId,
            solutionId,
            request.SpiderId.Trim(),
            request.SpiderVersion,
            request.SealInput,
            request.IdempotencyKey,
            preparedTasks,
            sourceKind,
            planId,
            ct).ConfigureAwait(false);

        ManagedRunBinding binding = new(
            RunId: run.RunId,
            TenantId: tenantId,
            SolutionId: run.SolutionId,
            SpiderId: run.SpiderId,
            SpiderVersion: run.SpiderVersion,
            DataSourceId: dataSourceId,
            State: run.State,
            IsInputSealed: run.IsInputSealed,
            CreatedBy: actor.Username,
            CreatedAtUtc: run.CreatedAtUtc,
            UpdatedAtUtc: run.UpdatedAtUtc,
            RuntimeId: runtimeId,
            SourceKind: sourceKind ?? run.SourceKind,
            PlanId: planId ?? run.PlanId);

        await repository.UpsertRunBindingAsync(binding, ct).ConfigureAwait(false);
        shortCache?.Invalidate(runtimeId, tenantId);
        await PlatformAuthorization.WriteAuditAsync(
            repository,
            actor,
            tenantId,
            action: "run.launch",
            resourceType: "platform_run_registry",
            resourceId: run.RunId,
            detail: new
            {
                run.SpiderId,
                run.SpiderVersion,
                binding.DataSourceId,
                run.IsInputSealed,
                SourceKind = binding.SourceKind,
                binding.PlanId,
                TaskCount = request.Tasks?.Count ?? 0,
            },
            ct: ct).ConfigureAwait(false);

        RuntimeRunProgressDto? progress = await gw.GetRunProgressAsync(run.RunId, ct).ConfigureAwait(false);
        return new ManagedRunSummaryDto(binding, run, progress);
    }

    public async Task<RunsCatalogResponseDto> QueryManagedRunsAsync(
        PlatformPrincipal actor,
        string? tenantId = null,
        string? spiderId = null,
        string? spiderVersion = null,
        string? state = null,
        string? sourceKind = null,
        string? planId = null,
        DateTimeOffset? createdFromUtc = null,
        DateTimeOffset? createdToUtc = null,
        string? cursor = null,
        int limit = 50,
        CancellationToken ct = default,
        string? timeField = null)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.RunsRead);
        string runtimeId = PlatformRuntimeContext.CurrentRuntimeId;
        string? filterTenant = PlatformAuthorization.ResolveAuthorizedTenantFilter(actor, tenantId);
        int boundedLimit = Math.Clamp(limit, 1, 200);
        string[]? states = string.IsNullOrWhiteSpace(state)
            ? null
            : state.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string? normalizedTimeField = string.IsNullOrWhiteSpace(timeField) ? null : timeField.Trim();

        string cacheKey = $"runs:list:{spiderId ?? ""}:{spiderVersion ?? ""}:{state ?? ""}:{sourceKind ?? ""}:{planId ?? ""}:{normalizedTimeField ?? ""}:{createdFromUtc?.ToUnixTimeSeconds()}:{createdToUtc?.ToUnixTimeSeconds()}:{cursor ?? ""}:{boundedLimit}";
        string principalKey = ClusterObservabilityService.BuildPrincipalScopeKey(actor);

        Task<RunsCatalogResponseDto> LoadAsync(CancellationToken token) =>
            QueryManagedRunsUncachedAsync(actor, runtimeId, filterTenant, spiderId, spiderVersion, states, sourceKind, planId, createdFromUtc, createdToUtc, normalizedTimeField, cursor, boundedLimit, token);

        return shortCache is not null
            ? await shortCache.GetOrCreateAsync(runtimeId, principalKey, filterTenant, cacheKey, LoadAsync, ct: ct).ConfigureAwait(false)
            : await LoadAsync(ct).ConfigureAwait(false);
    }

    private async Task<RunsCatalogResponseDto> QueryManagedRunsUncachedAsync(
        PlatformPrincipal actor,
        string runtimeId,
        string? filterTenant,
        string? spiderId,
        string? spiderVersion,
        IReadOnlyList<string>? states,
        string? sourceKind,
        string? planId,
        DateTimeOffset? fromUtc,
        DateTimeOffset? toUtc,
        string? timeField,
        string? cursor,
        int limit,
        CancellationToken ct)
    {
        IRuntimeControlGateway gw = await GetActiveGatewayAsync(ct).ConfigureAwait(false);
        bool supportsCatalog = false;
        try
        {
            HostCapabilitiesDto caps = await gw.GetCapabilitiesAsync(ct).ConfigureAwait(false);
            supportsCatalog = caps.SupportsRunCatalog;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
        }

        bool filterByStarted = string.Equals(timeField, "startedAtUtc", StringComparison.OrdinalIgnoreCase);
        bool filterByTerminal = string.Equals(timeField, "terminalAtUtc", StringComparison.OrdinalIgnoreCase);
        DateTimeOffset? hostCreatedFrom = (filterByStarted || filterByTerminal) ? null : fromUtc;
        DateTimeOffset? hostCreatedTo = toUtc;

        if (supportsCatalog)
        {
            // Strictly 1 Host call per page, ZERO N+1 GetRunProgressAsync, ZERO DB write-back on read!
            RuntimeRunsCatalogPageDto page = await gw.QueryRunsAsync(
                tenantId: filterTenant,
                spiderId: spiderId,
                spiderVersion: spiderVersion,
                states: states,
                sourceKind: sourceKind,
                planId: planId,
                createdFromUtc: hostCreatedFrom,
                createdToUtc: hostCreatedTo,
                cursor: cursor,
                limit: limit,
                ct: ct).ConfigureAwait(false);

            string[] runIds = page.Items.Select(static i => i.Run.RunId).ToArray();
            Dictionary<string, ManagedRunBinding> bindingsById = (await repository
                .GetRunBindingsByIdsAsync(runtimeId, runIds, ct)
                .ConfigureAwait(false))
                .ToDictionary(static b => b.RunId, StringComparer.Ordinal);

            List<RunListItemDto> items = new(page.Items.Count);
            foreach (RuntimeRunCatalogEntryDto entry in page.Items)
            {
                if (!actor.IsPlatformAdmin && !string.Equals(entry.Run.TenantId, actor.TenantId, StringComparison.Ordinal))
                {
                    continue;
                }

                if (!MatchesRunTimeWindow(entry.Run.CreatedAtUtc, entry.Run.StartedAtUtc, entry.Run.TerminalAtUtc, fromUtc, toUtc, filterByStarted, filterByTerminal))
                {
                    continue;
                }

                bindingsById.TryGetValue(entry.Run.RunId, out ManagedRunBinding? binding);
                bool isExternal = binding is null;
                items.Add(new RunListItemDto(
                    Binding: binding,
                    LiveRun: entry.Run,
                    Run: entry.Run,
                    LiveProgress: null,
                    TaskCounts: entry.TaskCounts,
                    RuntimeId: runtimeId,
                    IsExternal: isExternal,
                    CreatedBy: isExternal ? null : binding!.CreatedBy,
                    IsReadOnly: binding?.DataSourceId is null,
                    SourceKind: entry.Run.SourceKind ?? binding?.SourceKind,
                    PlanId: entry.Run.PlanId ?? binding?.PlanId));
            }

            return new RunsCatalogResponseDto(runtimeId, items, page.NextCursor, page.HasMore, page.AsOfUtc, page.Coverage);
        }

        // Legacy Host fallback: only query known local bindings for this runtime (explicitly marked legacy-id-only).
        IReadOnlyList<ManagedRunBinding> localBindings = await repository.ListRunBindingsAsync(runtimeId, filterTenant, limit, ct).ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(spiderId))
        {
            localBindings = localBindings.Where(b => string.Equals(b.SpiderId, spiderId.Trim(), StringComparison.Ordinal)).ToArray();
        }

        if (!string.IsNullOrWhiteSpace(spiderVersion))
        {
            localBindings = localBindings.Where(b => string.Equals(b.SpiderVersion, spiderVersion.Trim(), StringComparison.Ordinal)).ToArray();
        }

        if (states is { Count: > 0 })
        {
            HashSet<string> stateSet = new(states, StringComparer.OrdinalIgnoreCase);
            localBindings = localBindings.Where(b => stateSet.Contains(b.State)).ToArray();
        }

        List<RunListItemDto> fallbackItems = new(localBindings.Count);
        foreach (ManagedRunBinding binding in localBindings)
        {
            RuntimeRunDto? liveRun = await gw.GetRunAsync(binding.RunId, ct).ConfigureAwait(false);
            if (!MatchesRunTimeWindow(
                    liveRun?.CreatedAtUtc ?? binding.CreatedAtUtc,
                    liveRun?.StartedAtUtc,
                    liveRun?.TerminalAtUtc,
                    fromUtc,
                    toUtc,
                    filterByStarted,
                    filterByTerminal))
            {
                continue;
            }

            fallbackItems.Add(new RunListItemDto(
                Binding: binding,
                LiveRun: liveRun,
                Run: liveRun,
                LiveProgress: null,
                TaskCounts: null,
                RuntimeId: runtimeId,
                IsExternal: false,
                CreatedBy: binding.CreatedBy,
                IsReadOnly: binding.DataSourceId is null,
                SourceKind: liveRun?.SourceKind ?? binding.SourceKind,
                PlanId: liveRun?.PlanId ?? binding.PlanId));
        }

        return new RunsCatalogResponseDto(runtimeId, fallbackItems, null, false, DateTimeOffset.UtcNow, "legacy-id-only");
    }

    private static bool MatchesRunTimeWindow(
        DateTimeOffset createdAtUtc,
        DateTimeOffset? startedAtUtc,
        DateTimeOffset? terminalAtUtc,
        DateTimeOffset? fromUtc,
        DateTimeOffset? toUtc,
        bool filterByStarted,
        bool filterByTerminal)
    {
        if (!fromUtc.HasValue && !toUtc.HasValue)
        {
            return true;
        }

        DateTimeOffset? target = filterByStarted
            ? startedAtUtc
            : (filterByTerminal ? terminalAtUtc : createdAtUtc);

        if (!target.HasValue)
        {
            return false;
        }

        if (fromUtc.HasValue && target.Value < fromUtc.Value)
        {
            return false;
        }

        if (toUtc.HasValue && target.Value >= toUtc.Value)
        {
            return false;
        }

        return true;
    }

    public async Task<IReadOnlyList<ManagedRunSummaryDto>> ListManagedRunsAsync(
        PlatformPrincipal actor,
        string? tenantId = null,
        int limit = 50,
        CancellationToken ct = default)
    {
        RunsCatalogResponseDto catalog = await QueryManagedRunsAsync(actor, tenantId: tenantId, limit: limit, ct: ct).ConfigureAwait(false);
        return catalog.Items
            .Where(static i => i.Binding is not null)
            .Select(static i => new ManagedRunSummaryDto(i.Binding!, i.LiveRun, i.LiveProgress))
            .ToArray();
    }

    public async Task<RunDetailDto> GetRunDetailAsync(
        PlatformPrincipal actor,
        string runId,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.RunsRead);
        string runtimeId = PlatformRuntimeContext.CurrentRuntimeId;
        (ManagedRunBinding? binding, RuntimeRunDto liveRun) = await AuthorizeRunReadWithoutWriteAsync(actor, runId, ct).ConfigureAwait(false);
        IRuntimeControlGateway gw = await GetActiveGatewayAsync(ct).ConfigureAwait(false);
        RuntimeRunProgressDto? progress = await gw.GetRunProgressAsync(runId, ct).ConfigureAwait(false);
        bool isExternal = binding is null;

        return new RunDetailDto(
            RuntimeId: runtimeId,
            Binding: binding,
            Run: liveRun,
            Progress: progress,
            IsExternal: isExternal,
            CreatedBy: isExternal ? null : binding!.CreatedBy,
            IsReadOnly: binding?.DataSourceId is null,
            SourceKind: liveRun.SourceKind ?? binding?.SourceKind,
            PlanId: liveRun.PlanId ?? binding?.PlanId,
            AsOfUtc: DateTimeOffset.UtcNow);
    }

    public async Task<ManagedRunSummaryDto> RerunRunAsync(
        PlatformPrincipal actor,
        string runId,
        RerunRunRequest? request,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.RunsControl);
        (ManagedRunBinding? binding, RuntimeRunDto sourceRun) = await AuthorizeRunReadWithoutWriteAsync(actor, runId, ct).ConfigureAwait(false);

        string? dataSourceId = !string.IsNullOrWhiteSpace(request?.DataSourceId)
            ? request.DataSourceId.Trim()
            : binding?.DataSourceId;
        if (string.IsNullOrWhiteSpace(dataSourceId))
        {
            throw new PlatformValidationException(
                $"Run '{runId}' does not have an authorized DataSourceId binding; provide 'dataSourceId' to rerun.");
        }

        // Pull tasks from source Run and scrub any secret/token/signing fields before launching new Run.
        List<RuntimeTaskSubmissionDto> clonedTasks = [];
        string? cursor = null;
        IRuntimeControlGateway gw = await GetActiveGatewayAsync(ct).ConfigureAwait(false);
        for (int page = 0; page < 10; page++)
        {
            JsonElement tasksDoc = await gw.GetRunTasksAsync(runId, cursor, 100, null, null, ct).ConfigureAwait(false);
            if (tasksDoc.TryGetProperty("items", out JsonElement items) && items.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in items.EnumerateArray())
                {
                    if (item.TryGetProperty("parentTaskId", out JsonElement parentProp) &&
                        parentProp.ValueKind != JsonValueKind.Null &&
                        !string.IsNullOrWhiteSpace(parentProp.ToString()))
                    {
                        continue; // Only clone root/seed tasks
                    }

                    string? kind = TryGetJsonString(item, "kind") ?? "Operation";
                    string? targetName = TryGetJsonString(item, "targetName");
                    string? method = TryGetJsonString(item, "method");
                    string? uri = TryGetJsonString(item, "uri");
                    string? businessKey = TryGetJsonString(item, "businessKey");
                    string? schemaId = TryGetJsonString(item, "schemaId");
                    JsonElement? input = item.TryGetProperty("input", out JsonElement inp) && inp.ValueKind != JsonValueKind.Null
                        ? ScrubSecrets(inp)
                        : null;

                    clonedTasks.Add(new RuntimeTaskSubmissionDto(
                        Kind: kind,
                        TargetName: targetName,
                        Method: method,
                        Uri: uri,
                        Input: input,
                        BusinessKey: businessKey,
                        SourceId: dataSourceId,
                        SchemaId: schemaId));
                }
            }

            if (tasksDoc.TryGetProperty("nextCursor", out JsonElement nextProp) &&
                nextProp.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(nextProp.GetString()))
            {
                cursor = nextProp.GetString();
            }
            else
            {
                break;
            }
        }

        LaunchRunRequest launchReq = new(
            SpiderId: sourceRun.SpiderId,
            TenantId: sourceRun.TenantId,
            SolutionId: sourceRun.SolutionId,
            SpiderVersion: sourceRun.SpiderVersion,
            DataSourceId: dataSourceId,
            SealInput: request?.SealInput ?? true,
            IdempotencyKey: request?.IdempotencyKey,
            Tasks: clonedTasks);

        return await LaunchRunCoreAsync(actor, launchReq, sourceKind: "Rerun", planId: null, ct).ConfigureAwait(false);
    }

    public async Task<JsonElement> SubmitTasksAsync(
        PlatformPrincipal actor,
        string runId,
        SubmitTasksRequest request,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.RunsControl);
        ManagedRunBinding binding = await AuthorizeRunAccessAsync(actor, runId, ct).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(binding.DataSourceId))
        {
            throw new PlatformValidationException($"Run '{runId}' does not have an authorized DataSourceId binding.");
        }

        (AuthorizedDataSource DataSource, string? EncryptedSigningSecret) boundDs =
            await RequireAuthorizedDataSourceAsync(binding.TenantId, binding.DataSourceId, ct).ConfigureAwait(false);

        IReadOnlyList<RuntimeTaskSubmissionDto> preparedTasks = await PrepareAndValidateTasksAsync(
            boundDs,
            request.Tasks,
            ct).ConfigureAwait(false) ?? [];

        IRuntimeControlGateway gw = await GetActiveGatewayAsync(ct).ConfigureAwait(false);
        JsonElement result = await gw.SubmitRunTasksAsync(runId, preparedTasks, request.Seal, ct).ConfigureAwait(false);
        shortCache?.Invalidate(PlatformRuntimeContext.CurrentRuntimeId, binding.TenantId);
        await PlatformAuthorization.WriteAuditAsync(
            repository,
            actor,
            binding.TenantId,
            action: "run.submit_tasks",
            resourceType: "platform_run_registry",
            resourceId: runId,
            detail: new { TaskCount = preparedTasks.Count, request.Seal },
            ct: ct).ConfigureAwait(false);

        return result;
    }

    public async Task<JsonElement> ControlRunAsync(
        PlatformPrincipal actor,
        string runId,
        string action,
        ControlRunRequest? request,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.RunsControl);
        ManagedRunBinding binding = await AuthorizeRunAccessAsync(actor, runId, ct).ConfigureAwait(false);

        IRuntimeControlGateway gw = await GetActiveGatewayAsync(ct).ConfigureAwait(false);
        JsonElement result = await gw.ControlRunAsync(
            runId,
            action,
            request?.Mode,
            request?.ExpectedRevision,
            request?.IdempotencyKey,
            ct).ConfigureAwait(false);
        shortCache?.Invalidate(PlatformRuntimeContext.CurrentRuntimeId, binding.TenantId);

        await PlatformAuthorization.WriteAuditAsync(
            repository,
            actor,
            binding.TenantId,
            action: $"run.{action}",
            resourceType: "platform_run_registry",
            resourceId: runId,
            detail: new { request?.Mode, request?.ExpectedRevision },
            ct: ct).ConfigureAwait(false);

        return result;
    }

    public async Task<RuntimeRunProgressDto> GetRunProgressAsync(
        PlatformPrincipal actor,
        string runId,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.RunsRead);
        await AuthorizeRunReadWithoutWriteAsync(actor, runId, ct).ConfigureAwait(false);
        IRuntimeControlGateway gw = await GetActiveGatewayAsync(ct).ConfigureAwait(false);
        return await gw.GetRunProgressAsync(runId, ct).ConfigureAwait(false)
            ?? throw new PlatformNotFoundException($"Run '{runId}' progress was not found.");
    }

    public async Task<JsonElement> GetRunTasksAsync(
        PlatformPrincipal actor,
        string runId,
        string? cursor,
        int limit,
        string? state,
        string? businessKey,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.RunsRead);
        await AuthorizeRunReadWithoutWriteAsync(actor, runId, ct).ConfigureAwait(false);
        IRuntimeControlGateway gw = await GetActiveGatewayAsync(ct).ConfigureAwait(false);
        return await gw.GetRunTasksAsync(runId, cursor, limit, state, businessKey, ct).ConfigureAwait(false);
    }

    public async Task<JsonElement> GetRunResultsAsync(
        PlatformPrincipal actor,
        string runId,
        string? cursor,
        int limit,
        string? businessKey,
        CancellationToken ct = default)
    {
        // P10: ResultsRead alone grants result inspection (BusinessAnalyst does NOT need RunsRead or RunsControl!).
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.ResultsRead);
        await AuthorizeRunReadWithoutWriteAsync(actor, runId, ct).ConfigureAwait(false);
        IRuntimeControlGateway gw = await GetActiveGatewayAsync(ct).ConfigureAwait(false);
        return await gw.GetRunResultsAsync(runId, cursor, limit, businessKey, ct).ConfigureAwait(false);
    }

    public async Task<RuntimeRunAssetsPageDto> GetRunAssetsAsync(
        PlatformPrincipal actor,
        string runId,
        string? cursor,
        int limit,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.ResultsRead);
        await AuthorizeRunReadWithoutWriteAsync(actor, runId, ct).ConfigureAwait(false);
        IRuntimeControlGateway gw = await GetActiveGatewayAsync(ct).ConfigureAwait(false);
        return await gw.GetRunAssetsAsync(runId, cursor, Math.Clamp(limit, 1, 200), ct).ConfigureAwait(false);
    }

    public async Task<RuntimeAssetContentHandle?> OpenRunAssetContentAsync(
        PlatformPrincipal actor,
        string runId,
        long referenceId,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.ResultsRead);
        await AuthorizeRunReadWithoutWriteAsync(actor, runId, ct).ConfigureAwait(false);
        IRuntimeControlGateway gw = await GetActiveGatewayAsync(ct).ConfigureAwait(false);
        return await gw.OpenRunAssetContentAsync(runId, referenceId, ct).ConfigureAwait(false);
    }

    public async Task<RuntimeFailuresCatalogPageDto> QueryFailuresAsync(
        PlatformPrincipal actor,
        string mode = "current",
        string? tenantId = null,
        string? runId = null,
        string? spiderId = null,
        string? businessKey = null,
        string? eventKind = null,
        DateTimeOffset? fromUtc = null,
        DateTimeOffset? toUtc = null,
        string? cursor = null,
        int limit = 50,
        bool includeSummary = true,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.RunsRead);
        string? filterTenant = PlatformAuthorization.ResolveAuthorizedTenantFilter(actor, tenantId);
        string normalizedMode = string.Equals(mode, "history", StringComparison.OrdinalIgnoreCase) ? "history" : "current";

        if (!string.IsNullOrWhiteSpace(runId))
        {
            await AuthorizeRunReadWithoutWriteAsync(actor, runId.Trim(), ct).ConfigureAwait(false);
        }

        IRuntimeControlGateway gw = await GetActiveGatewayAsync(ct).ConfigureAwait(false);
        return await gw.QueryFailuresAsync(
            normalizedMode,
            filterTenant,
            string.IsNullOrWhiteSpace(runId) ? null : runId.Trim(),
            string.IsNullOrWhiteSpace(spiderId) ? null : spiderId.Trim(),
            string.IsNullOrWhiteSpace(businessKey) ? null : businessKey.Trim(),
            string.IsNullOrWhiteSpace(eventKind) ? null : eventKind.Trim(),
            fromUtc,
            toUtc,
            cursor,
            Math.Clamp(limit, 1, 200),
            includeSummary,
            ct).ConfigureAwait(false);
    }

    public async Task<BatchReplayResponseDto> BatchReplayFailuresAsync(
        PlatformPrincipal actor,
        BatchReplayRequest request,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.TasksReplay);
        if (request.TaskIds is null || request.TaskIds.Count == 0)
        {
            throw new PlatformValidationException("At least one taskId is required for batch replay.");
        }

        string[] distinctTaskIds = request.TaskIds
            .Where(static id => !string.IsNullOrWhiteSpace(id))
            .Select(static id => id.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        if (distinctTaskIds.Length == 0)
        {
            throw new PlatformValidationException("At least one valid taskId is required for batch replay.");
        }

        if (distinctTaskIds.Length > 200)
        {
            throw new PlatformValidationException("Batch replay supports at most 200 distinct tasks per request.");
        }

        IRuntimeControlGateway gw = await GetActiveGatewayAsync(ct).ConfigureAwait(false);
        using SemaphoreSlim concurrencyGate = new(4, 4);
        BatchReplayItemResultDto[] results = new BatchReplayItemResultDto[distinctTaskIds.Length];

        Task[] workers = Enumerable.Range(0, distinctTaskIds.Length).Select(async idx =>
        {
            string taskId = distinctTaskIds[idx];
            await concurrencyGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                results[idx] = await EvaluateOrReplaySingleTaskAsync(actor, gw, taskId, request.PreviewOnly, request.Reason, ct).ConfigureAwait(false);
            }
            finally
            {
                concurrencyGate.Release();
            }
        }).ToArray();

        await Task.WhenAll(workers).ConfigureAwait(false);

        int succeeded = results.Count(r => string.Equals(r.Status, request.PreviewOnly ? "Eligible" : "Succeeded", StringComparison.Ordinal));
        int skipped = results.Count(static r => string.Equals(r.Status, "Skipped", StringComparison.Ordinal));
        int conflicts = results.Count(static r => string.Equals(r.Status, "Conflict", StringComparison.Ordinal));
        int failed = results.Count(static r => string.Equals(r.Status, "Failed", StringComparison.Ordinal));

        if (!request.PreviewOnly)
        {
            shortCache?.Invalidate(PlatformRuntimeContext.CurrentRuntimeId, actor.IsPlatformAdmin ? null : actor.TenantId);
            await PlatformAuthorization.WriteAuditAsync(
                repository,
                actor,
                actor.TenantId,
                action: "task.batch_replay",
                resourceType: "runtime_task",
                resourceId: $"batch:{distinctTaskIds.Length}",
                detail: new { Count = distinctTaskIds.Length, succeeded, skipped, conflicts, failed, request.Reason },
                ct: ct).ConfigureAwait(false);
        }

        return new BatchReplayResponseDto(request.PreviewOnly, succeeded, skipped, conflicts, failed, results);
    }

    private async Task<BatchReplayItemResultDto> EvaluateOrReplaySingleTaskAsync(
        PlatformPrincipal actor,
        IRuntimeControlGateway gw,
        string taskId,
        bool previewOnly,
        string? reason,
        CancellationToken ct)
    {
        try
        {
            IReadOnlyList<RuntimeTaskAttemptDto> attempts = await gw.GetTaskAttemptsAsync(taskId, ct).ConfigureAwait(false);
            string? runId = attempts.FirstOrDefault()?.RunId;
            if (string.IsNullOrWhiteSpace(runId))
            {
                return new BatchReplayItemResultDto(taskId, null, null, null, null, "Skipped", false, false, "Task has no recorded attempts or could not be resolved.");
            }

            (ManagedRunBinding? binding, RuntimeRunDto liveRun) = await AuthorizeRunReadWithoutWriteAsync(actor, runId, ct).ConfigureAwait(false);
            _ = binding;

            // Inspect current task state inside parent Run across all Dead task pages (not limited to first 200!)
            string? currentTaskState = null;
            string? deadCursor = null;
            for (int page = 0; page < 50 && currentTaskState is null; page++)
            {
                JsonElement tasksDoc = await gw.GetRunTasksAsync(runId, deadCursor, 200, "Dead", null, ct).ConfigureAwait(false);
                if (tasksDoc.TryGetProperty("items", out JsonElement items) && items.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement item in items.EnumerateArray())
                    {
                        if (string.Equals(TryGetJsonString(item, "taskId"), taskId, StringComparison.Ordinal))
                        {
                            currentTaskState = TryGetJsonString(item, "state") ?? "Dead";
                            break;
                        }
                    }
                }

                if (currentTaskState is null &&
                    tasksDoc.TryGetProperty("nextCursor", out JsonElement nextProp) &&
                    nextProp.ValueKind == JsonValueKind.String &&
                    !string.IsNullOrWhiteSpace(nextProp.GetString()))
                {
                    deadCursor = nextProp.GetString();
                }
                else
                {
                    break;
                }
            }

            if (currentTaskState is null || !string.Equals(currentTaskState, "Dead", StringComparison.OrdinalIgnoreCase))
            {
                return new BatchReplayItemResultDto(taskId, runId, liveRun.SpiderId, liveRun.SpiderVersion, liveRun.State, "Skipped", false, false, "Task is no longer in Dead state.");
            }

            // P06 safety rule: forbid silent reopen when parent Run is Cancelled!
            if (string.Equals(liveRun.State, "Cancelled", StringComparison.OrdinalIgnoreCase))
            {
                return new BatchReplayItemResultDto(
                    TaskId: taskId,
                    RunId: runId,
                    SpiderId: liveRun.SpiderId,
                    SpiderVersion: liveRun.SpiderVersion,
                    ParentRunState: liveRun.State,
                    Status: "Conflict",
                    RequiresNewRun: true,
                    RequiresResume: false,
                    Reason: "Parent Run is Cancelled; silent reopen is forbidden. Launch a new Run instead.");
            }

            bool requiresResume = string.Equals(liveRun.State, "Paused", StringComparison.OrdinalIgnoreCase) ||
                                  string.Equals(liveRun.State, "Pausing", StringComparison.OrdinalIgnoreCase);

            if (previewOnly)
            {
                return new BatchReplayItemResultDto(
                    TaskId: taskId,
                    RunId: runId,
                    SpiderId: liveRun.SpiderId,
                    SpiderVersion: liveRun.SpiderVersion,
                    ParentRunState: liveRun.State,
                    Status: "Eligible",
                    RequiresNewRun: false,
                    RequiresResume: requiresResume,
                    Reason: requiresResume ? "Eligible for replay; parent Run is Paused and must be resumed to execute." : "Eligible for replay.");
            }

            RuntimeTaskReplayDto receipt = await gw.ReplayTaskAsync(taskId, reason, ct).ConfigureAwait(false);
            return new BatchReplayItemResultDto(
                TaskId: taskId,
                RunId: receipt.RunId,
                SpiderId: liveRun.SpiderId,
                SpiderVersion: liveRun.SpiderVersion,
                ParentRunState: liveRun.State,
                Status: "Succeeded",
                RequiresNewRun: false,
                RequiresResume: requiresResume,
                Reason: requiresResume ? "Replayed; parent Run remains Paused and requires Resume." : "Replayed successfully.",
                Receipt: receipt);
        }
        catch (PlatformForbiddenException ex)
        {
            return new BatchReplayItemResultDto(taskId, null, null, null, null, "Conflict", false, false, ex.Message);
        }
        catch (PlatformNotFoundException ex)
        {
            return new BatchReplayItemResultDto(taskId, null, null, null, null, "Skipped", false, false, ex.Message);
        }
        catch (PlatformConflictException ex)
        {
            return new BatchReplayItemResultDto(taskId, null, null, null, null, "Conflict", false, false, ex.Message);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new BatchReplayItemResultDto(taskId, null, null, null, null, "Failed", false, false, ex.Message);
        }
    }

    public async Task<PlansCatalogResponseDto> QueryPlansAsync(
        PlatformPrincipal actor,
        string? tenantId = null,
        string? spiderId = null,
        bool? enabled = null,
        string? cursor = null,
        int limit = 50,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.RunsRead);
        string runtimeId = PlatformRuntimeContext.CurrentRuntimeId;
        string? filterTenant = PlatformAuthorization.ResolveAuthorizedTenantFilter(actor, tenantId);
        IRuntimeControlGateway gw = await GetActiveGatewayAsync(ct).ConfigureAwait(false);

        IReadOnlyList<ManagedPlanBinding> localBindings = await repository
            .ListPlanBindingsAsync(runtimeId, filterTenant, ct)
            .ConfigureAwait(false);
        Dictionary<string, ManagedPlanBinding> bindingMap = localBindings.ToDictionary(static b => b.PlanId, StringComparer.Ordinal);

        bool supportsPlansCatalog = false;
        try
        {
            HostCapabilitiesDto caps = await gw.GetCapabilitiesAsync(ct).ConfigureAwait(false);
            supportsPlansCatalog = caps.SupportsPlansCatalog;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
        }

        if (supportsPlansCatalog)
        {
            RuntimePlansCatalogPageDto page = await gw.QueryPlansAsync(
                filterTenant,
                spiderId,
                enabled,
                cursor,
                Math.Clamp(limit, 1, 200),
                ct).ConfigureAwait(false);

            List<PlanListItemDto> items = [];
            foreach (RuntimePlanCatalogItemDto plan in page.Items)
            {
                if (!actor.IsPlatformAdmin && !string.Equals(plan.TenantId, actor.TenantId, StringComparison.Ordinal))
                {
                    continue;
                }

                bindingMap.TryGetValue(plan.PlanId, out ManagedPlanBinding? binding);
                items.Add(new PlanListItemDto(
                    RuntimeId: runtimeId,
                    Plan: plan,
                    Binding: binding,
                    IsExternal: binding is null,
                    IsReadOnly: binding?.DataSourceId is null));
            }

            return new PlansCatalogResponseDto(runtimeId, items, page.NextCursor, page.HasMore, page.AsOfUtc, "complete");
        }

        // Legacy fallback: known local plan IDs
        List<PlanListItemDto> fallback = [];
        foreach (ManagedPlanBinding b in localBindings)
        {
            if (!string.IsNullOrWhiteSpace(spiderId) && !string.Equals(b.SpiderId, spiderId.Trim(), StringComparison.Ordinal))
            {
                continue;
            }

            JsonElement? raw = await gw.GetPlanAsync(b.PlanId, ct).ConfigureAwait(false);
            if (raw is not { ValueKind: JsonValueKind.Object } el)
            {
                continue;
            }

            bool isEnabled = el.TryGetProperty("enabled", out JsonElement en) && en.ValueKind == JsonValueKind.True;
            if (enabled.HasValue && isEnabled != enabled.Value)
            {
                continue;
            }

            RuntimePlanCatalogItemDto dto = new(
                PlanId: b.PlanId,
                TenantId: b.TenantId,
                SolutionId: TryGetJsonString(el, "solutionId") ?? "general",
                SpiderId: b.SpiderId,
                SpiderVersion: TryGetJsonString(el, "spiderVersion"),
                CronExpression: TryGetJsonString(el, "cronExpression"),
                IntervalMs: el.TryGetProperty("intervalMs", out JsonElement im) && im.ValueKind == JsonValueKind.Number ? im.GetInt64() : null,
                OneShotAtUtc: el.TryGetProperty("oneShotAtUtc", out JsonElement os) && os.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(os.GetString(), out DateTimeOffset parsedOs) ? parsedOs : null,
                TimeZoneId: TryGetJsonString(el, "timeZoneId") ?? "UTC",
                Enabled: isEnabled,
                MisfirePolicy: TryGetJsonString(el, "misfirePolicy") ?? "Skip",
                OverlapPolicy: TryGetJsonString(el, "overlapPolicy") ?? "Skip",
                ScheduleRevision: el.TryGetProperty("scheduleRevision", out JsonElement sr) && sr.ValueKind == JsonValueKind.Number ? sr.GetInt64() : 0,
                NextFireAtUtc: el.TryGetProperty("nextFireAtUtc", out JsonElement nf) && nf.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(nf.GetString(), out DateTimeOffset parsedNf) ? parsedNf : null,
                LastFireAtUtc: null,
                ActiveRunId: TryGetJsonString(el, "activeRunId"),
                UpdatedAtUtc: b.UpdatedAtUtc,
                LastStatus: null,
                LastReason: null,
                LastRunId: null,
                LastOccurrenceFiredAtUtc: null);
            fallback.Add(new PlanListItemDto(runtimeId, dto, b, false, b.DataSourceId is null));
        }

        return new PlansCatalogResponseDto(runtimeId, fallback, null, false, DateTimeOffset.UtcNow, "legacy-id-only");
    }

    public async Task<RuntimePlanExecutionsPageDto> GetPlanExecutionsAsync(
        PlatformPrincipal actor,
        string planId,
        DateTimeOffset? fromUtc = null,
        DateTimeOffset? toUtc = null,
        string? cursor = null,
        int limit = 50,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.RunsRead);
        string runtimeId = PlatformRuntimeContext.CurrentRuntimeId;
        IRuntimeControlGateway gw = await GetActiveGatewayAsync(ct).ConfigureAwait(false);
        ManagedPlanBinding? binding = await repository.GetPlanBindingAsync(runtimeId, planId, ct).ConfigureAwait(false);
        if (binding is not null)
        {
            PlatformAuthorization.ResolveAuthorizedTenant(actor, binding.TenantId);
        }
        else if (!actor.IsPlatformAdmin)
        {
            JsonElement? hostPlan = await gw.GetPlanAsync(planId, ct).ConfigureAwait(false)
                ?? throw new PlatformNotFoundException($"Plan '{planId}' was not found.");
            string? planTenant = TryGetJsonString(hostPlan.Value, "tenantId");
            if (string.IsNullOrWhiteSpace(planTenant))
            {
                throw new PlatformForbiddenException($"Plan '{planId}' ownership could not be verified.");
            }

            PlatformAuthorization.ResolveAuthorizedTenant(actor, planTenant);
        }

        return await gw.GetPlanExecutionsAsync(planId, fromUtc, toUtc, cursor, Math.Clamp(limit, 1, 200), ct).ConfigureAwait(false);
    }

    public async Task<ManagedRunSummaryDto> TriggerPlanNowAsync(
        PlatformPrincipal actor,
        string planId,
        TriggerPlanRequest? request,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.RunsControl);
        ManagedPlanBinding binding = await AuthorizePlanAccessAsync(actor, planId, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(binding.DataSourceId))
        {
            throw new PlatformValidationException($"Plan '{planId}' does not have an authorized DataSourceId binding.");
        }

        IRuntimeControlGateway gw = await GetActiveGatewayAsync(ct).ConfigureAwait(false);
        JsonElement planDoc = await gw.GetPlanAsync(planId, ct).ConfigureAwait(false)
            ?? throw new PlatformNotFoundException($"Plan '{planId}' was not found on the connected Host.");

        string? spiderVersion = TryGetJsonString(planDoc, "spiderVersion");
        string? solutionId = TryGetJsonString(planDoc, "solutionId");
        string? targetOp = binding.TargetOperation ?? TryGetJsonString(planDoc, "targetOperation");
        bool sealInput = !planDoc.TryGetProperty("sealInput", out JsonElement sealEl) || sealEl.ValueKind != JsonValueKind.False;
        JsonElement? input = planDoc.TryGetProperty("input", out JsonElement inpEl) && inpEl.ValueKind != JsonValueKind.Null
            ? inpEl.Clone()
            : null;

        List<RuntimeTaskSubmissionDto> tasks = [];
        if (!string.IsNullOrWhiteSpace(targetOp))
        {
            tasks.Add(new RuntimeTaskSubmissionDto(
                Kind: "Operation",
                TargetName: targetOp,
                Input: input,
                SourceId: binding.DataSourceId,
                BusinessKey: $"manual-plan:{planId}:{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}"));
        }

        // Uses explicit sourceKind = "ManualPlan" & planId without modifying the plan's Cron schedule cursor!
        LaunchRunRequest launchReq = new(
            SpiderId: binding.SpiderId,
            TenantId: binding.TenantId,
            SolutionId: string.IsNullOrWhiteSpace(solutionId) ? "general" : solutionId,
            SpiderVersion: spiderVersion,
            DataSourceId: binding.DataSourceId,
            SealInput: sealInput,
            IdempotencyKey: request?.IdempotencyKey ?? $"manual-plan-{planId}-{Guid.NewGuid():N}",
            Tasks: tasks);

        ManagedRunSummaryDto created = await LaunchRunCoreAsync(actor, launchReq, sourceKind: "ManualPlan", planId: planId, ct).ConfigureAwait(false);
        await PlatformAuthorization.WriteAuditAsync(
            repository,
            actor,
            binding.TenantId,
            action: "plan.trigger_manual",
            resourceType: "platform_plan_registry",
            resourceId: planId,
            detail: new { created.Binding.RunId, SourceKind = "ManualPlan" },
            ct: ct).ConfigureAwait(false);

        return created;
    }

    public async Task AuthorizeRunReadAsync(
        PlatformPrincipal actor,
        string runId,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.RunsRead);
        await AuthorizeRunReadWithoutWriteAsync(actor, runId, ct).ConfigureAwait(false);
    }

    public IAsyncEnumerable<RuntimeSseEventDto> StreamRunEventsAsync(
        PlatformPrincipal actor,
        string runId,
        long? lastEventId,
        bool once,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.RunsRead);
        return StreamRunEventsCoreAsync(actor, runId, lastEventId, once, ct);
    }

    private async IAsyncEnumerable<RuntimeSseEventDto> StreamRunEventsCoreAsync(
        PlatformPrincipal actor,
        string runId,
        long? lastEventId,
        bool once,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        await AuthorizeRunReadWithoutWriteAsync(actor, runId, ct).ConfigureAwait(false);
        IRuntimeControlGateway gw = await GetActiveGatewayAsync(ct).ConfigureAwait(false);
        await foreach (RuntimeSseEventDto ev in gw.StreamRunEventsAsync(runId, lastEventId, once, ct).ConfigureAwait(false))
        {
            yield return ev;
        }
    }

    public async Task<IReadOnlyList<RuntimeTaskAttemptDto>> GetTaskAttemptsAsync(
        PlatformPrincipal actor,
        string taskId,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.RunsRead);
        IRuntimeControlGateway gw = await GetActiveGatewayAsync(ct).ConfigureAwait(false);
        IReadOnlyList<RuntimeTaskAttemptDto> attempts = await gw.GetTaskAttemptsAsync(taskId, ct).ConfigureAwait(false);
        if (attempts.Count > 0)
        {
            await AuthorizeRunAccessAsync(actor, attempts[0].RunId, ct).ConfigureAwait(false);
            return attempts;
        }

        string resolvedRunId = await ResolveAndAuthorizeTaskRunIdAsync(actor, taskId, explicitRunId: null, ct).ConfigureAwait(false);
        _ = resolvedRunId;
        return attempts;
    }

    public async Task<RuntimeTaskReplayDto> ReplayTaskAsync(
        PlatformPrincipal actor,
        string taskId,
        ReplayTaskRequest? request,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.TasksReplay);

        IRuntimeControlGateway gw = await GetActiveGatewayAsync(ct).ConfigureAwait(false);
        IReadOnlyList<RuntimeTaskAttemptDto> attempts = await gw.GetTaskAttemptsAsync(taskId, ct).ConfigureAwait(false);
        string runId;
        if (attempts.Count > 0)
        {
            runId = attempts[0].RunId;
            if (!string.IsNullOrWhiteSpace(request?.RunId) &&
                !string.Equals(request.RunId.Trim(), runId, StringComparison.Ordinal))
            {
                throw new PlatformValidationException($"Provided RunId '{request.RunId}' does not match task '{taskId}' owner Run '{runId}'.");
            }
        }
        else
        {
            runId = await ResolveAndAuthorizeTaskRunIdAsync(actor, taskId, request?.RunId, ct).ConfigureAwait(false);
        }

        ManagedRunBinding binding = await AuthorizeRunAccessAsync(actor, runId, ct).ConfigureAwait(false);

        RuntimeTaskReplayDto result = await gw.ReplayTaskAsync(taskId, request?.Reason, ct).ConfigureAwait(false);
        shortCache?.Invalidate(PlatformRuntimeContext.CurrentRuntimeId, binding.TenantId);
        await PlatformAuthorization.WriteAuditAsync(
            repository,
            actor,
            binding.TenantId,
            action: "task.replay",
            resourceType: "runtime_task",
            resourceId: taskId,
            detail: new { result.RunId, result.PreviousState, result.CurrentState, result.CurrentEpoch, request?.Reason },
            ct: ct).ConfigureAwait(false);

        return result;
    }

    public async Task<JsonElement> CreatePlanAsync(
        PlatformPrincipal actor,
        CreateRuntimePlanRequest request,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.RunsControl);
        string tenantId = PlatformAuthorization.ResolveAuthorizedTenant(actor, request.TenantId);

        if (string.IsNullOrWhiteSpace(request.PlanId) || string.IsNullOrWhiteSpace(request.SpiderId))
        {
            throw new PlatformValidationException("PlanId and SpiderId are required.");
        }

        string planId = request.PlanId.Trim();
        string spiderId = request.SpiderId.Trim();
        string runtimeId = PlatformRuntimeContext.CurrentRuntimeId;

        ManagedPlanBinding? existingPlan = await repository.GetPlanBindingAsync(runtimeId, planId, ct).ConfigureAwait(false);
        if (existingPlan is not null && !string.Equals(existingPlan.TenantId, tenantId, StringComparison.Ordinal))
        {
            throw new PlatformForbiddenException($"Plan '{planId}' belongs to another tenant.");
        }

        RejectPlaintextSigningSecretIfPresent(request.Input);

        string? explicitDataSourceId = string.IsNullOrWhiteSpace(request.DataSourceId) ? null : request.DataSourceId.Trim();
        string? explicitSourceId = string.IsNullOrWhiteSpace(request.SourceId) ? null : request.SourceId.Trim();
        if (explicitDataSourceId is not null &&
            explicitSourceId is not null &&
            !string.Equals(explicitDataSourceId, explicitSourceId, StringComparison.Ordinal))
        {
            throw new PlatformValidationException(
                $"Plan source '{explicitSourceId}' conflicts with Plan's bound DataSourceId '{explicitDataSourceId}'.");
        }

        string? effectiveDataSourceId = explicitDataSourceId ?? explicitSourceId;
        if (effectiveDataSourceId is null)
        {
            throw new PlatformValidationException("An authorized DataSourceId is required for external target execution.");
        }

        (AuthorizedDataSource DataSource, string? EncryptedSigningSecret) dsRecord =
            await RequireAuthorizedDataSourceAsync(tenantId, effectiveDataSourceId, ct).ConfigureAwait(false);

        (JsonElement? preparedInput, SecretPushSpec? pendingSecret) = PrepareAndValidateBoundTaskInput(
            dsRecord.DataSource,
            dsRecord.EncryptedSigningSecret,
            explicitTaskUri: null,
            request.Input);

        string effectiveAuthScope = ValidateAndNormalizeAuthorizationScope(tenantId, request.AuthorizationScope);

        IRuntimeControlGateway gw = await GetActiveGatewayAsync(ct).ConfigureAwait(false);
        if (pendingSecret is { } secretToPush)
        {
            await gw.PutTenantSecretAsync(
                secretToPush.TenantId,
                secretToPush.SecretRef,
                secretToPush.SecretValue,
                ct).ConfigureAwait(false);
        }

        CreateRuntimePlanRequest scoped = request with
        {
            PlanId = planId,
            SpiderId = spiderId,
            TenantId = tenantId,
            SourceId = effectiveDataSourceId ?? request.SourceId,
            AuthorizationScope = effectiveAuthScope,
            Input = preparedInput,
            DataSourceId = null,
        };

        JsonElement created = await gw.CreatePlanAsync(scoped, ct).ConfigureAwait(false);

        DateTimeOffset now = DateTimeOffset.UtcNow;
        ManagedPlanBinding planBinding = new(
            PlanId: planId,
            TenantId: tenantId,
            SpiderId: spiderId,
            DataSourceId: effectiveDataSourceId,
            TargetOperation: request.TargetOperation?.Trim(),
            CreatedBy: existingPlan?.CreatedBy ?? actor.Username,
            CreatedAtUtc: existingPlan?.CreatedAtUtc ?? now,
            UpdatedAtUtc: now,
            RuntimeId: PlatformRuntimeContext.CurrentRuntimeId);
        await repository.UpsertPlanBindingAsync(planBinding, ct).ConfigureAwait(false);
        shortCache?.Invalidate(PlatformRuntimeContext.CurrentRuntimeId, tenantId);

        await PlatformAuthorization.WriteAuditAsync(
            repository,
            actor,
            tenantId,
            action: "plan.create",
            resourceType: "platform_plan_registry",
            resourceId: planId,
            detail: new { spiderId, effectiveDataSourceId, request.CronExpression, request.IntervalMs, request.TargetOperation },
            ct: ct).ConfigureAwait(false);

        return created;
    }

    public async Task<JsonElement> PatchPlanAsync(
        PlatformPrincipal actor,
        string planId,
        PatchRuntimePlanRequest request,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.RunsControl);
        ManagedPlanBinding binding = await AuthorizePlanAccessAsync(actor, planId, ct).ConfigureAwait(false);

        IRuntimeControlGateway gw = await GetActiveGatewayAsync(ct).ConfigureAwait(false);
        JsonElement updated = await gw.PatchPlanAsync(planId, request, ct).ConfigureAwait(false);
        shortCache?.Invalidate(PlatformRuntimeContext.CurrentRuntimeId, binding.TenantId);

        await repository.UpsertPlanBindingAsync(
            binding with { UpdatedAtUtc = DateTimeOffset.UtcNow },
            ct).ConfigureAwait(false);

        await PlatformAuthorization.WriteAuditAsync(
            repository,
            actor,
            binding.TenantId,
            action: "plan.patch",
            resourceType: "platform_plan_registry",
            resourceId: planId,
            detail: request,
            ct: ct).ConfigureAwait(false);

        return updated;
    }

    public async Task<JsonElement?> GetPlanAsync(PlatformPrincipal actor, string planId, CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.RunsRead);
        await AuthorizePlanAccessAsync(actor, planId, ct).ConfigureAwait(false);
        IRuntimeControlGateway gw = await GetActiveGatewayAsync(ct).ConfigureAwait(false);
        return await gw.GetPlanAsync(planId, ct).ConfigureAwait(false);
    }

    private async Task<ManagedPlanBinding> AuthorizePlanAccessAsync(PlatformPrincipal actor, string planId, CancellationToken ct)
    {
        string runtimeId = PlatformRuntimeContext.CurrentRuntimeId;
        ManagedPlanBinding? binding = await repository.GetPlanBindingAsync(runtimeId, planId, ct).ConfigureAwait(false)
            ?? throw new PlatformNotFoundException($"Plan '{planId}' was not found.");
        PlatformAuthorization.ResolveAuthorizedTenant(actor, binding.TenantId);
        return binding;
    }

    private async Task<(AuthorizedDataSource DataSource, string? EncryptedSigningSecret)> RequireAuthorizedDataSourceAsync(
        string tenantId,
        string dataSourceId,
        CancellationToken ct)
    {
        var dsRecord = await repository.GetDataSourceWithSecretAsync(dataSourceId, ct).ConfigureAwait(false)
            ?? throw new PlatformNotFoundException($"Authorized data source '{dataSourceId}' not found.");
        if (!string.Equals(dsRecord.DataSource.TenantId, tenantId, StringComparison.Ordinal))
        {
            throw new PlatformForbiddenException($"DataSource '{dsRecord.DataSource.DataSourceId}' does not belong to tenant '{tenantId}'.");
        }

        if (!dsRecord.DataSource.IsActive)
        {
            throw new PlatformForbiddenException($"DataSource '{dsRecord.DataSource.DataSourceId}' is inactive.");
        }

        return dsRecord;
    }

    private async Task<IReadOnlyList<RuntimeTaskSubmissionDto>?> PrepareAndValidateTasksAsync(
        (AuthorizedDataSource DataSource, string? EncryptedSigningSecret) boundDs,
        IReadOnlyList<RuntimeTaskSubmissionDto>? tasks,
        CancellationToken ct)
    {
        if (tasks is null)
        {
            return null;
        }

        string boundDataSourceId = boundDs.DataSource.DataSourceId;
        List<RuntimeTaskSubmissionDto> prepared = new(tasks.Count);
        Dictionary<(string TenantId, string SecretRef), string> pendingSecrets = new();

        foreach (RuntimeTaskSubmissionDto task in tasks)
        {
            RejectPlaintextSigningSecretIfPresent(task.Input);

            if (!string.IsNullOrWhiteSpace(task.SourceId))
            {
                string taskSourceId = task.SourceId.Trim();
                if (!string.Equals(taskSourceId, boundDataSourceId, StringComparison.Ordinal))
                {
                    throw new PlatformValidationException(
                        $"Task source '{taskSourceId}' conflicts with Run's bound DataSourceId '{boundDataSourceId}'.");
                }
            }

            (JsonElement? enrichedInput, SecretPushSpec? pendingSecret) = PrepareAndValidateBoundTaskInput(
                boundDs.DataSource,
                boundDs.EncryptedSigningSecret,
                task.Uri,
                task.Input);

            string effectiveAuthScope = ValidateAndNormalizeAuthorizationScope(
                boundDs.DataSource.TenantId,
                task.AuthorizationScope);

            if (pendingSecret is { } s)
            {
                pendingSecrets[(s.TenantId, s.SecretRef)] = s.SecretValue;
            }

            prepared.Add(task with
            {
                SourceId = boundDataSourceId,
                AuthorizationScope = effectiveAuthScope,
                Input = enrichedInput,
            });
        }

        if (pendingSecrets.Count > 0)
        {
            IRuntimeControlGateway gw = await GetActiveGatewayAsync(ct).ConfigureAwait(false);
            foreach (KeyValuePair<(string TenantId, string SecretRef), string> kvp in pendingSecrets)
            {
                await gw.PutTenantSecretAsync(kvp.Key.TenantId, kvp.Key.SecretRef, kvp.Value, ct).ConfigureAwait(false);
            }
        }

        return prepared;
    }

    private static string ValidateAndNormalizeAuthorizationScope(string tenantId, string? requestedScope)
    {
        string canonicalScope = $"tenant:{tenantId}";
        if (string.IsNullOrWhiteSpace(requestedScope))
        {
            return canonicalScope;
        }

        string trimmed = requestedScope.Trim();
        if (!string.Equals(trimmed, canonicalScope, StringComparison.Ordinal) &&
            !trimmed.StartsWith($"{canonicalScope}:", StringComparison.Ordinal))
        {
            throw new PlatformForbiddenException(
                $"AuthorizationScope '{trimmed}' is not authorized for tenant '{tenantId}'.");
        }

        return trimmed;
    }

    private readonly record struct SecretPushSpec(string TenantId, string SecretRef, string SecretValue);

    private (JsonElement? Input, SecretPushSpec? SecretToPush) PrepareAndValidateBoundTaskInput(
        AuthorizedDataSource ds,
        string? encryptedSecret,
        string? explicitTaskUri,
        JsonElement? input)
    {
        if (!ds.IsActive)
        {
            throw new PlatformForbiddenException($"DataSource '{ds.DataSourceId}' is inactive.");
        }

        if (!string.IsNullOrWhiteSpace(explicitTaskUri))
        {
            EnsureUriAllowedByDataSource(ds, explicitTaskUri);
        }

        RejectPlaintextSigningSecretIfPresent(input);
        RejectAmbiguousDuplicateKeysIfPresent(input);

        string? boundSecretRef = !string.IsNullOrWhiteSpace(ds.SecretRef)
            ? PlatformAuthorization.ValidateAndNormalizeSecretRef(ds.SecretRef)
            : null;

        string? callerSecretRef = null;
        bool hasNonEmptyCallerSecretRef = false;
        JsonElement? objectInput = null;

        if (input is { ValueKind: JsonValueKind.Object } objElement)
        {
            objectInput = objElement;
            ValidateInputBoundDataSourceId(objElement, ds.DataSourceId, "dataSourceId");
            ValidateInputBoundDataSourceId(objElement, ds.DataSourceId, "sourceId");

            if (TryGetJsonStringProperty(objElement, "baseUri", out string? baseUri) &&
                !string.IsNullOrWhiteSpace(baseUri))
            {
                EnsureUriAllowedByDataSource(ds, baseUri);
            }

            if (TryGetPropertyIgnoreCase(objElement, "secretRef", out JsonElement secretRefElement))
            {
                if (secretRefElement.ValueKind == JsonValueKind.String)
                {
                    callerSecretRef = secretRefElement.GetString();
                    if (!string.IsNullOrWhiteSpace(callerSecretRef))
                    {
                        hasNonEmptyCallerSecretRef = true;
                        string normalizedCallerRef = PlatformAuthorization.ValidateAndNormalizeSecretRef(callerSecretRef);
                        if (!ds.HasSigningSecret ||
                            string.IsNullOrWhiteSpace(boundSecretRef) ||
                            !string.Equals(normalizedCallerRef, boundSecretRef, StringComparison.Ordinal))
                        {
                            throw new PlatformValidationException(
                                $"Input secretRef '{callerSecretRef}' does not match bound DataSource '{ds.DataSourceId}' secretRef '{boundSecretRef ?? "<none>"}'.");
                        }
                    }
                }
                else if (secretRefElement.ValueKind != JsonValueKind.Null)
                {
                    throw new PlatformValidationException("Input 'secretRef' must be a string.");
                }
            }
        }

        SecretPushSpec? secretToPush = null;
        string? canonicalSecretRef = boundSecretRef;

        if (ds.HasSigningSecret)
        {
            canonicalSecretRef ??= PlatformAuthorization.BuildDefaultDataSourceSecretRef(ds.TenantId, ds.DataSourceId);
            string? resolvedSecret;
            try
            {
                resolvedSecret = secretService?.ResolveSecret(ds, encryptedSecret);
            }
            catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or FormatException or InvalidOperationException)
            {
                throw new PlatformValidationException(
                    $"DataSource '{ds.DataSourceId}' secret for secretRef '{canonicalSecretRef}' failed decryption: {ex.Message}");
            }

            if (string.IsNullOrWhiteSpace(resolvedSecret))
            {
                throw new PlatformValidationException(
                    $"DataSource '{ds.DataSourceId}' secret for secretRef '{canonicalSecretRef}' could not be resolved or decrypted.");
            }

            secretToPush = new SecretPushSpec(ds.TenantId, canonicalSecretRef, resolvedSecret);
        }
        else if (hasNonEmptyCallerSecretRef)
        {
            throw new PlatformValidationException(
                $"Input secretRef '{callerSecretRef}' does not match bound DataSource '{ds.DataSourceId}' secretRef '<none>'.");
        }

        if (objectInput is not { } obj || string.IsNullOrWhiteSpace(canonicalSecretRef))
        {
            return (input, secretToPush);
        }

        JsonObject? mutable = JsonNode.Parse(obj.GetRawText()) as JsonObject;
        if (mutable is null)
        {
            return (input, secretToPush);
        }

        string[] existingSecretRefKeys = mutable
            .Select(static kvp => kvp.Key)
            .Where(static k => string.Equals(k, "secretRef", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        foreach (string key in existingSecretRefKeys)
        {
            mutable.Remove(key);
        }

        mutable["secretRef"] = canonicalSecretRef;
        return (JsonSerializer.SerializeToElement(mutable), secretToPush);
    }

    private static void RejectPlaintextSigningSecretIfPresent(JsonElement? element)
    {
        if (element is not { } root)
        {
            return;
        }

        RejectAmbiguousDuplicateKeysIfPresent(root);

        if (ContainsJsonPropertyRecursive(root, "signingSecret"))
        {
            throw new PlatformValidationException(
                "Plaintext 'signingSecret' is forbidden in persisted task/plan inputs; bind an AuthorizedDataSource and use 'secretRef'.");
        }
    }

    private static void RejectAmbiguousDuplicateKeysIfPresent(JsonElement? element)
    {
        if (element is { } root)
        {
            StrictJsonValidator.EnsureNoDuplicatePropertiesCaseInsensitive(root);
        }
    }

    private static bool ContainsJsonPropertyRecursive(JsonElement element, string propertyName)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (JsonProperty prop in element.EnumerateObject())
                {
                    if (string.Equals(prop.Name, propertyName, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }

                    if (ContainsJsonPropertyRecursive(prop.Value, propertyName))
                    {
                        return true;
                    }
                }
                break;

            case JsonValueKind.Array:
                foreach (JsonElement item in element.EnumerateArray())
                {
                    if (ContainsJsonPropertyRecursive(item, propertyName))
                    {
                        return true;
                    }
                }
                break;
        }

        return false;
    }

    private static void ValidateInputBoundDataSourceId(JsonElement element, string boundDataSourceId, string propertyName)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (JsonProperty p in element.EnumerateObject())
                {
                    if (string.Equals(p.Name, propertyName, StringComparison.OrdinalIgnoreCase))
                    {
                        if (p.Value.ValueKind != JsonValueKind.Null)
                        {
                            if (p.Value.ValueKind != JsonValueKind.String)
                            {
                                throw new PlatformValidationException($"Input '{propertyName}' must be a string.");
                            }

                            string? raw = p.Value.GetString();
                            if (!string.IsNullOrWhiteSpace(raw) &&
                                !string.Equals(raw.Trim(), boundDataSourceId, StringComparison.Ordinal))
                            {
                                throw new PlatformValidationException(
                                    $"Task source '{raw.Trim()}' conflicts with Run's bound DataSourceId '{boundDataSourceId}'.");
                            }
                        }
                    }

                    ValidateInputBoundDataSourceId(p.Value, boundDataSourceId, propertyName);
                }
                break;

            case JsonValueKind.Array:
                foreach (JsonElement item in element.EnumerateArray())
                {
                    ValidateInputBoundDataSourceId(item, boundDataSourceId, propertyName);
                }
                break;
        }
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement obj, string propertyName, out JsonElement value)
    {
        foreach (JsonProperty p in obj.EnumerateObject())
        {
            if (string.Equals(p.Name, propertyName, StringComparison.OrdinalIgnoreCase))
            {
                value = p.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static bool TryGetJsonStringProperty(JsonElement obj, string propertyName, out string? value)
    {
        foreach (JsonProperty p in obj.EnumerateObject())
        {
            if (string.Equals(p.Name, propertyName, StringComparison.OrdinalIgnoreCase))
            {
                if (p.Value.ValueKind == JsonValueKind.String)
                {
                    value = p.Value.GetString();
                    return true;
                }

                value = null;
                return false;
            }
        }

        value = null;
        return false;
    }

    private static void EnsureUriAllowedByDataSource(AuthorizedDataSource ds, string rawUri)
    {
        if (!Uri.TryCreate(rawUri.Trim(), UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new PlatformForbiddenException($"Target URI '{rawUri}' is invalid or uses an unauthorized scheme for DataSource '{ds.DataSourceId}'.");
        }

        foreach (string allowed in ds.AllowedDomains)
        {
            string pattern = allowed.Trim();
            if (pattern.Length == 0)
            {
                continue;
            }

            if (string.Equals(pattern, uri.Authority, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (!pattern.Contains(':', StringComparison.Ordinal) &&
                string.Equals(pattern, uri.Host, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (pattern.StartsWith("*.", StringComparison.Ordinal) &&
                uri.Host.EndsWith(pattern[1..], StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }

        throw new PlatformForbiddenException(
            $"Target URI '{rawUri}' is outside AuthorizedDataSource '{ds.DataSourceId}' allowed domains.");
    }

    private async Task<string> ResolveAndAuthorizeTaskRunIdAsync(
        PlatformPrincipal actor,
        string taskId,
        string? explicitRunId,
        CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(explicitRunId))
        {
            string trimmedRunId = explicitRunId.Trim();
            ManagedRunBinding binding = await AuthorizeRunAccessAsync(actor, trimmedRunId, ct).ConfigureAwait(false);
            if (await RunContainsTaskAsync(binding.RunId, taskId, ct).ConfigureAwait(false))
            {
                return binding.RunId;
            }

            throw new PlatformNotFoundException($"Task '{taskId}' was not found in Run '{trimmedRunId}'.");
        }

        string runtimeId = PlatformRuntimeContext.CurrentRuntimeId;
        string? tenantFilter = actor.IsPlatformAdmin ? null : actor.TenantId;
        IReadOnlyList<ManagedRunBinding> candidateRuns = await repository
            .ListRunBindingsAsync(runtimeId, tenantFilter, 200, ct)
            .ConfigureAwait(false);
        foreach (ManagedRunBinding candidate in candidateRuns)
        {
            if (await RunContainsTaskAsync(candidate.RunId, taskId, ct).ConfigureAwait(false))
            {
                await AuthorizeRunAccessAsync(actor, candidate.RunId, ct).ConfigureAwait(false);
                return candidate.RunId;
            }
        }

        throw new PlatformNotFoundException($"Task '{taskId}' could not be resolved to an authorized Run.");
    }

    private async Task<bool> RunContainsTaskAsync(string runId, string taskId, CancellationToken ct)
    {
        IRuntimeControlGateway gw = await GetActiveGatewayAsync(ct).ConfigureAwait(false);
        string? cursor = null;
        for (int page = 0; page < 10; page++)
        {
            JsonElement tasksDoc = await gw.GetRunTasksAsync(runId, cursor, 200, null, null, ct).ConfigureAwait(false);
            if (tasksDoc.TryGetProperty("items", out JsonElement items) && items.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in items.EnumerateArray())
                {
                    if (item.TryGetProperty("taskId", out JsonElement tidProp) &&
                        string.Equals(tidProp.GetString(), taskId, StringComparison.Ordinal))
                    {
                        return true;
                    }
                }
            }

            if (tasksDoc.TryGetProperty("nextCursor", out JsonElement nextProp) &&
                nextProp.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(nextProp.GetString()))
            {
                cursor = nextProp.GetString();
            }
            else
            {
                break;
            }
        }

        return false;
    }

    private async Task<(ManagedRunBinding? Binding, RuntimeRunDto LiveRun)> AuthorizeRunReadWithoutWriteAsync(
        PlatformPrincipal actor,
        string runId,
        CancellationToken ct)
    {
        string runtimeId = PlatformRuntimeContext.CurrentRuntimeId;
        IRuntimeControlGateway gw = await GetActiveGatewayAsync(ct).ConfigureAwait(false);
        ManagedRunBinding? binding = await repository.GetRunBindingAsync(runtimeId, runId, ct).ConfigureAwait(false);
        if (binding is not null)
        {
            PlatformAuthorization.ResolveAuthorizedTenant(actor, binding.TenantId);
            RuntimeRunDto? live = await gw.GetRunAsync(runId, ct).ConfigureAwait(false);
            if (live is not null)
            {
                return (binding, live);
            }

            return (binding, new RuntimeRunDto(
                binding.RunId, binding.TenantId, binding.SolutionId, binding.SpiderId, binding.SpiderId, binding.SpiderVersion,
                string.Empty, binding.State, null, 0, 0, binding.IsInputSealed, 0, 0, binding.CreatedAtUtc, binding.UpdatedAtUtc,
                null, null, binding.SourceKind, binding.PlanId));
        }

        RuntimeRunDto liveRun = await gw.GetRunAsync(runId, ct).ConfigureAwait(false)
            ?? throw new PlatformNotFoundException($"Run '{runId}' was not found.");
        PlatformAuthorization.ResolveAuthorizedTenant(actor, liveRun.TenantId);
        return (null, liveRun);
    }

    private async Task<ManagedRunBinding> AuthorizeRunAccessAsync(PlatformPrincipal actor, string runId, CancellationToken ct)
    {
        string runtimeId = PlatformRuntimeContext.CurrentRuntimeId;
        ManagedRunBinding? binding = await repository.GetRunBindingAsync(runtimeId, runId, ct).ConfigureAwait(false);
        if (binding is not null)
        {
            PlatformAuthorization.ResolveAuthorizedTenant(actor, binding.TenantId);
            return binding;
        }

        IRuntimeControlGateway gw = await GetActiveGatewayAsync(ct).ConfigureAwait(false);
        RuntimeRunDto? liveRun = await gw.GetRunAsync(runId, ct).ConfigureAwait(false)
            ?? throw new PlatformNotFoundException($"Run '{runId}' was not found.");
        PlatformAuthorization.ResolveAuthorizedTenant(actor, liveRun.TenantId);

        ManagedRunBinding discovered = new(
            liveRun.RunId,
            liveRun.TenantId,
            liveRun.SolutionId,
            liveRun.SpiderId,
            liveRun.SpiderVersion,
            null,
            liveRun.State,
            liveRun.IsInputSealed,
            actor.Username,
            liveRun.CreatedAtUtc,
            liveRun.UpdatedAtUtc,
            runtimeId,
            liveRun.SourceKind,
            liveRun.PlanId);
        await repository.UpsertRunBindingAsync(discovered, ct).ConfigureAwait(false);
        return discovered;
    }

    private static string? TryGetJsonString(JsonElement obj, string propertyName)
    {
        if (obj.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty p in obj.EnumerateObject())
            {
                if (string.Equals(p.Name, propertyName, StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == JsonValueKind.String)
                {
                    return p.Value.GetString();
                }
            }
        }

        return null;
    }

    private static readonly HashSet<string> SensitiveKeyFragments = new(StringComparer.OrdinalIgnoreCase)
    {
        "secret",
        "token",
        "password",
        "passwd",
        "apikey",
        "api_key",
        "authorization",
        "cookie",
        "credential",
        "privatekey",
        "signingsecret",
    };

    internal static JsonElement ScrubSecrets(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            JsonObject obj = new();
            foreach (JsonProperty prop in element.EnumerateObject())
            {
                if (IsSensitivePropertyName(prop.Name))
                {
                    continue;
                }

                obj[prop.Name] = JsonNode.Parse(ScrubSecrets(prop.Value).GetRawText());
            }

            return JsonSerializer.SerializeToElement(obj);
        }

        if (element.ValueKind == JsonValueKind.Array)
        {
            JsonArray arr = new();
            foreach (JsonElement item in element.EnumerateArray())
            {
                arr.Add(JsonNode.Parse(ScrubSecrets(item).GetRawText()));
            }

            return JsonSerializer.SerializeToElement(arr);
        }

        return element.Clone();
    }

    private static bool IsSensitivePropertyName(string name)
    {
        if (SensitiveKeyFragments.Contains(name))
        {
            return true;
        }

        string lower = name.ToLowerInvariant();
        return lower.Contains("secret", StringComparison.Ordinal) ||
               lower.Contains("password", StringComparison.Ordinal) ||
               lower.Contains("apikey", StringComparison.Ordinal) ||
               lower.Contains("api_key", StringComparison.Ordinal) ||
               lower.Contains("token", StringComparison.Ordinal) ||
               lower.Contains("authorization", StringComparison.Ordinal) ||
               lower.Contains("cookie", StringComparison.Ordinal);
    }
}
