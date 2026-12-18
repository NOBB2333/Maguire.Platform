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
    IDataSourceSecretService? secretService = null)
{
    public async Task<ManagedRunSummaryDto> LaunchRunAsync(
        PlatformPrincipal actor,
        LaunchRunRequest request,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.RunsControl);
        string tenantId = PlatformAuthorization.ResolveAuthorizedTenant(actor, request.TenantId);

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

        string solutionId = string.IsNullOrWhiteSpace(request.SolutionId) ? "ecommerce" : request.SolutionId.Trim();
        RuntimeRunDto run = await runtimeGateway.CreateRunAsync(
            tenantId,
            solutionId,
            request.SpiderId.Trim(),
            request.SpiderVersion,
            request.SealInput,
            request.IdempotencyKey,
            preparedTasks,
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
            UpdatedAtUtc: run.UpdatedAtUtc);

        await repository.UpsertRunBindingAsync(binding, ct).ConfigureAwait(false);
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
                TaskCount = request.Tasks?.Count ?? 0,
            },
            ct: ct).ConfigureAwait(false);

        RuntimeRunProgressDto? progress = await runtimeGateway.GetRunProgressAsync(run.RunId, ct).ConfigureAwait(false);
        return new ManagedRunSummaryDto(binding, run, progress);
    }

    public async Task<IReadOnlyList<ManagedRunSummaryDto>> ListManagedRunsAsync(
        PlatformPrincipal actor,
        string? tenantId = null,
        int limit = 50,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.RunsRead);
        string? filterTenant = PlatformAuthorization.ResolveAuthorizedTenantFilter(actor, tenantId);

        IReadOnlyList<ManagedRunBinding> bindings = await repository.ListRunBindingsAsync(filterTenant, limit, ct).ConfigureAwait(false);
        List<ManagedRunSummaryDto> summaries = new(bindings.Count);
        foreach (ManagedRunBinding binding in bindings)
        {
            RuntimeRunDto? liveRun = await runtimeGateway.GetRunAsync(binding.RunId, ct).ConfigureAwait(false);
            RuntimeRunProgressDto? progress = liveRun is not null
                ? await runtimeGateway.GetRunProgressAsync(binding.RunId, ct).ConfigureAwait(false)
                : null;
            ManagedRunBinding updated = liveRun is not null &&
                                        (!string.Equals(liveRun.State, binding.State, StringComparison.Ordinal) ||
                                         liveRun.IsInputSealed != binding.IsInputSealed)
                ? binding with
                {
                    State = liveRun.State,
                    IsInputSealed = liveRun.IsInputSealed,
                    UpdatedAtUtc = liveRun.UpdatedAtUtc,
                }
                : binding;

            if (updated != binding)
            {
                await repository.UpsertRunBindingAsync(updated, ct).ConfigureAwait(false);
            }

            summaries.Add(new ManagedRunSummaryDto(updated, liveRun, progress));
        }

        return summaries;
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

        JsonElement result = await runtimeGateway.SubmitRunTasksAsync(runId, preparedTasks, request.Seal, ct).ConfigureAwait(false);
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

        JsonElement result = await runtimeGateway.ControlRunAsync(
            runId,
            action,
            request?.Mode,
            request?.ExpectedRevision,
            request?.IdempotencyKey,
            ct).ConfigureAwait(false);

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
        await AuthorizeRunAccessAsync(actor, runId, ct).ConfigureAwait(false);
        return await runtimeGateway.GetRunProgressAsync(runId, ct).ConfigureAwait(false)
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
        await AuthorizeRunAccessAsync(actor, runId, ct).ConfigureAwait(false);
        return await runtimeGateway.GetRunTasksAsync(runId, cursor, limit, state, businessKey, ct).ConfigureAwait(false);
    }

    public async Task<JsonElement> GetRunResultsAsync(
        PlatformPrincipal actor,
        string runId,
        string? cursor,
        int limit,
        string? businessKey,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.RunsRead);
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.ResultsRead);
        await AuthorizeRunAccessAsync(actor, runId, ct).ConfigureAwait(false);
        return await runtimeGateway.GetRunResultsAsync(runId, cursor, limit, businessKey, ct).ConfigureAwait(false);
    }

    public async Task AuthorizeRunReadAsync(
        PlatformPrincipal actor,
        string runId,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.RunsRead);
        await AuthorizeRunAccessAsync(actor, runId, ct).ConfigureAwait(false);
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
        await AuthorizeRunAccessAsync(actor, runId, ct).ConfigureAwait(false);
        await foreach (RuntimeSseEventDto ev in runtimeGateway.StreamRunEventsAsync(runId, lastEventId, once, ct).ConfigureAwait(false))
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
        IReadOnlyList<RuntimeTaskAttemptDto> attempts = await runtimeGateway.GetTaskAttemptsAsync(taskId, ct).ConfigureAwait(false);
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

        IReadOnlyList<RuntimeTaskAttemptDto> attempts = await runtimeGateway.GetTaskAttemptsAsync(taskId, ct).ConfigureAwait(false);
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

        RuntimeTaskReplayDto result = await runtimeGateway.ReplayTaskAsync(taskId, request?.Reason, ct).ConfigureAwait(false);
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

        ManagedPlanBinding? existingPlan = await repository.GetPlanBindingAsync(planId, ct).ConfigureAwait(false);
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

        if (pendingSecret is { } secretToPush)
        {
            await runtimeGateway.PutTenantSecretAsync(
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

        JsonElement created = await runtimeGateway.CreatePlanAsync(scoped, ct).ConfigureAwait(false);

        DateTimeOffset now = DateTimeOffset.UtcNow;
        ManagedPlanBinding planBinding = new(
            PlanId: planId,
            TenantId: tenantId,
            SpiderId: spiderId,
            DataSourceId: effectiveDataSourceId,
            TargetOperation: request.TargetOperation?.Trim(),
            CreatedBy: existingPlan?.CreatedBy ?? actor.Username,
            CreatedAtUtc: existingPlan?.CreatedAtUtc ?? now,
            UpdatedAtUtc: now);
        await repository.UpsertPlanBindingAsync(planBinding, ct).ConfigureAwait(false);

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

        JsonElement updated = await runtimeGateway.PatchPlanAsync(planId, request, ct).ConfigureAwait(false);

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
        return await runtimeGateway.GetPlanAsync(planId, ct).ConfigureAwait(false);
    }

    private async Task<ManagedPlanBinding> AuthorizePlanAccessAsync(PlatformPrincipal actor, string planId, CancellationToken ct)
    {
        ManagedPlanBinding? binding = await repository.GetPlanBindingAsync(planId, ct).ConfigureAwait(false)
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

        foreach (KeyValuePair<(string TenantId, string SecretRef), string> kvp in pendingSecrets)
        {
            await runtimeGateway.PutTenantSecretAsync(kvp.Key.TenantId, kvp.Key.SecretRef, kvp.Value, ct).ConfigureAwait(false);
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

        IReadOnlyList<ManagedRunBinding> candidateRuns = await repository.ListRunBindingsAsync(null, 200, ct).ConfigureAwait(false);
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
        string? cursor = null;
        for (int page = 0; page < 10; page++)
        {
            JsonElement tasksDoc = await runtimeGateway.GetRunTasksAsync(runId, cursor, 200, null, null, ct).ConfigureAwait(false);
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

    private async Task<ManagedRunBinding> AuthorizeRunAccessAsync(PlatformPrincipal actor, string runId, CancellationToken ct)
    {
        ManagedRunBinding? binding = await repository.GetRunBindingAsync(runId, ct).ConfigureAwait(false);
        if (binding is not null)
        {
            PlatformAuthorization.ResolveAuthorizedTenant(actor, binding.TenantId);
            return binding;
        }

        RuntimeRunDto? liveRun = await runtimeGateway.GetRunAsync(runId, ct).ConfigureAwait(false)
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
            liveRun.UpdatedAtUtc);
        await repository.UpsertRunBindingAsync(discovered, ct).ConfigureAwait(false);
        return discovered;
    }
}
