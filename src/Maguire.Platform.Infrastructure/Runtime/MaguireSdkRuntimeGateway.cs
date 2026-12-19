using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Maguire.Abstractions.Identifiers;
using Maguire.Abstractions.Lifecycle;
using Maguire.Platform.Application.Contracts;
using Maguire.Platform.Application.Ports;
using Maguire.Platform.Domain.Exceptions;
using Maguire.Sdk.Client;

namespace Maguire.Platform.Infrastructure.Runtime;

public sealed class MaguireRuntimeConnectionOptions
{
    public required Uri BaseAddress { get; init; }
    public string? BearerToken { get; init; }
    public string? ApiKey { get; init; }
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(60);
}

/// <summary>
/// Adapter implementing <see cref="IRuntimeControlGateway"/> strictly over HTTP/SSE via
/// <see cref="RemoteMaguireClient"/> (<c>Maguire.Sdk</c>) with zero direct access to Framework tables.
/// </summary>
public sealed class MaguireSdkRuntimeGateway : IRuntimeControlGateway, IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly RemoteMaguireClient _sdkClient;
    private readonly MaguireRuntimeConnectionOptions _options;

    public MaguireSdkRuntimeGateway(MaguireRuntimeConnectionOptions options)
        : this(new HttpClient(), ownsHttp: true, options)
    {
    }

    public MaguireSdkRuntimeGateway(HttpClient httpClient, MaguireRuntimeConnectionOptions options)
        : this(httpClient, ownsHttp: false, options)
    {
    }

    private MaguireSdkRuntimeGateway(HttpClient httpClient, bool ownsHttp, MaguireRuntimeConnectionOptions options)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.BaseAddress);

        _http = httpClient;
        _ownsHttp = ownsHttp;
        _options = options;
        if (_http.BaseAddress is null)
        {
            _http.BaseAddress = options.BaseAddress;
        }

        if (_ownsHttp)
        {
            _http.Timeout = options.Timeout;
        }

        _sdkClient = new RemoteMaguireClient(
            _http,
            new RemoteMaguireClientOptions
            {
                BaseAddress = options.BaseAddress,
                BearerToken = options.BearerToken,
                ApiKey = options.ApiKey,
                Timeout = options.Timeout,
            });
    }

    public async Task<RuntimeResourcePolicyDto> UpsertResourcePolicyAsync(
        string scope,
        string scopeId,
        int maxConcurrency,
        double? maxRequestsPerSecond,
        long? maxBufferedBytes,
        long? expectedRevision,
        CancellationToken ct = default)
    {
        string path = $"/v1/resource-policies/{Uri.EscapeDataString(scope)}/{Uri.EscapeDataString(scopeId)}";
        object payload = new { maxConcurrency, maxRequestsPerSecond, maxBufferedBytes, expectedRevision };
        using HttpRequestMessage req = CreateJsonRequest(new HttpMethod("PATCH"), path, payload);
        using HttpResponseMessage resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(resp, ct).ConfigureAwait(false);
        return (await ReadJsonAsync<RuntimeResourcePolicyDto>(resp, ct).ConfigureAwait(false))!;
    }

    public async Task<RuntimeSpiderVersionDto> InstallSpiderAsync(
        string sourcePath,
        bool activate,
        string? activationMode,
        CancellationToken ct = default)
    {
        object payload = new { sourcePath, activate, activationMode };
        using HttpRequestMessage req = CreateJsonRequest(HttpMethod.Post, "/v1/spiders", payload);
        using HttpResponseMessage resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(resp, ct).ConfigureAwait(false);
        return (await ReadJsonAsync<RuntimeSpiderVersionDto>(resp, ct).ConfigureAwait(false))!;
    }

    public async Task<RuntimeSpiderInvocationResultDto> InvokeSpiderOperationAsync(
        string spiderId,
        string operationId,
        JsonElement input,
        string? businessKey = null,
        int? waitTimeoutMs = null,
        string? solutionId = null,
        string? tenantId = null,
        string? spiderVersion = null,
        string? sourceId = null,
        string? authorizationScope = null,
        string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(sourceId) &&
            string.IsNullOrWhiteSpace(authorizationScope) &&
            string.IsNullOrWhiteSpace(spiderVersion))
        {
            try
            {
                RemoteInvocationResponse sdkResp = await _sdkClient.InvokeAsync(
                    spiderId,
                    operationId,
                    input,
                    businessKey,
                    waitTimeoutMs,
                    idempotencyKey,
                    solutionId,
                    tenantId,
                    ct).ConfigureAwait(false);
                return new RuntimeSpiderInvocationResultDto(
                    sdkResp.InvocationId,
                    sdkResp.RunId,
                    sdkResp.RootTaskId,
                    sdkResp.SpiderId,
                    sdkResp.OperationId,
                    sdkResp.BusinessKey,
                    sdkResp.State,
                    sdkResp.StatusUrl,
                    sdkResp.Result,
                    sdkResp.ResultRef,
                    sdkResp.ErrorCategory,
                    sdkResp.ErrorMessage,
                    sdkResp.CreatedAtUtc);
            }
            catch (MaguireApiException ex)
            {
                throw TranslateApiException(ex);
            }
        }

        string path = $"/v1/spiders/{Uri.EscapeDataString(spiderId)}/operations/{Uri.EscapeDataString(operationId)}/invoke";
        object payload = new
        {
            input,
            businessKey,
            waitTimeoutMs,
            solutionId,
            tenantId,
            spiderVersion,
            sourceId,
            authorizationScope,
            idempotencyKey,
        };
        using HttpRequestMessage req = CreateJsonRequest(HttpMethod.Post, path, payload, idempotencyKey);
        using HttpResponseMessage resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(resp, ct).ConfigureAwait(false);
        return (await ReadJsonAsync<RuntimeSpiderInvocationResultDto>(resp, ct).ConfigureAwait(false))!;
    }

    public async Task<IReadOnlyList<RuntimeSpiderVersionDto>> ListSpidersAsync(string? packageId, CancellationToken ct = default)
    {
        try
        {
            JsonElement root = await _sdkClient.ListSpidersAsync(packageId, ct).ConfigureAwait(false);
            if (!root.TryGetProperty("items", out JsonElement itemsProp) || itemsProp.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            return JsonSerializer.Deserialize<RuntimeSpiderVersionDto[]>(itemsProp.GetRawText(), JsonOptions) ?? [];
        }
        catch (MaguireApiException ex)
        {
            throw TranslateApiException(ex);
        }
    }

    public async Task<RuntimeSpiderOperationsDto> GetSpiderOperationsAsync(string spiderId, string? version, CancellationToken ct = default)
    {
        try
        {
            RemoteSpiderOperationsResponse resp = await _sdkClient.GetSpiderOperationsAsync(spiderId, version, ct).ConfigureAwait(false);
            return new RuntimeSpiderOperationsDto(
                resp.SpiderId,
                resp.ActivePackageId,
                resp.ActiveVersion,
                resp.ContentHash,
                resp.Operations.Select(static o => new RuntimeSpiderOperationDto(
                    o.OperationId,
                    o.InputType,
                    o.OutputType,
                    o.HasTypedInput,
                    o.HasTypedOutput,
                    o.IsOpenApi,
                    o.IsRetryable,
                    o.Description)).ToArray(),
                resp.HandlerIds);
        }
        catch (MaguireApiException ex)
        {
            throw TranslateApiException(ex);
        }
    }

    public async Task<RuntimeSpiderVersionControlResultDto> ControlSpiderVersionAsync(
        string spiderId,
        string version,
        string action,
        string? activationMode,
        string? reason,
        CancellationToken ct = default)
    {
        string path = $"/v1/spiders/{Uri.EscapeDataString(spiderId)}/versions/{Uri.EscapeDataString(version)}/{Uri.EscapeDataString(action)}";
        using HttpRequestMessage req = CreateJsonRequest(HttpMethod.Post, path, new { activationMode, reason });
        using HttpResponseMessage resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(resp, ct).ConfigureAwait(false);
        return (await ReadJsonAsync<RuntimeSpiderVersionControlResultDto>(resp, ct).ConfigureAwait(false))!;
    }

    public Task<RuntimeRunDto> CreateRunAsync(
        string tenantId,
        string solutionId,
        string spiderId,
        string? spiderVersion,
        bool sealInput,
        string? idempotencyKey,
        IReadOnlyList<RuntimeTaskSubmissionDto>? tasks,
        CancellationToken ct = default) =>
        CreateRunWithSourceAsync(tenantId, solutionId, spiderId, spiderVersion, sealInput, idempotencyKey, tasks, null, null, ct);

    public async Task<RuntimeRunDto> CreateRunWithSourceAsync(
        string tenantId,
        string solutionId,
        string spiderId,
        string? spiderVersion,
        bool sealInput,
        string? idempotencyKey,
        IReadOnlyList<RuntimeTaskSubmissionDto>? tasks,
        string? sourceKind,
        string? planId,
        CancellationToken ct = default)
    {
        object payload = new
        {
            spiderId,
            solutionId,
            tenantId,
            spiderVersion,
            sealInput,
            idempotencyKey,
            tasks,
            sourceKind,
            planId,
        };
        using HttpRequestMessage req = CreateJsonRequest(HttpMethod.Post, "/v1/runs", payload, idempotencyKey);
        using HttpResponseMessage resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(resp, ct).ConfigureAwait(false);
        return (await ReadJsonAsync<RuntimeRunDto>(resp, ct).ConfigureAwait(false))!;
    }

    public async Task<JsonElement> SubmitRunTasksAsync(
        string runId,
        IReadOnlyList<RuntimeTaskSubmissionDto> tasks,
        bool seal,
        CancellationToken ct = default)
    {
        RunId parsedRunId = ParsePositiveRunId(runId);
        try
        {
            return await _sdkClient.SubmitTasksAsync(parsedRunId, tasks.Cast<object>().ToArray(), seal, ct).ConfigureAwait(false);
        }
        catch (MaguireApiException ex)
        {
            throw TranslateApiException(ex);
        }
    }

    public async Task<RuntimeRunDto?> GetRunAsync(string runId, CancellationToken ct = default)
    {
        RunId parsedRunId = ParsePositiveRunId(runId);
        try
        {
            RemoteRunRecord? r = await _sdkClient.GetRunAsync(parsedRunId, ct).ConfigureAwait(false);
            return r is null ? null : MapRunRecord(r);
        }
        catch (MaguireApiException ex)
        {
            throw TranslateApiException(ex);
        }
    }

    public async Task<RuntimeRunProgressDto?> GetRunProgressAsync(string runId, CancellationToken ct = default)
    {
        RunId parsedRunId = ParsePositiveRunId(runId);
        using HttpRequestMessage req = CreateRequest(HttpMethod.Get, $"/v1/runs/{parsedRunId.Value}/progress");
        using HttpResponseMessage resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        await EnsureSuccessAsync(resp, ct).ConfigureAwait(false);
        return await ReadJsonAsync<RuntimeRunProgressDto>(resp, ct).ConfigureAwait(false);
    }

    public async Task<JsonElement> GetRunTasksAsync(
        string runId,
        string? cursor,
        int limit,
        string? state,
        string? businessKey,
        CancellationToken ct = default)
    {
        RunId parsedRunId = ParsePositiveRunId(runId);
        List<string> q = [$"limit={limit}"];
        if (!string.IsNullOrWhiteSpace(cursor)) { q.Add($"cursor={Uri.EscapeDataString(cursor)}"); }
        if (!string.IsNullOrWhiteSpace(state)) { q.Add($"state={Uri.EscapeDataString(state)}"); }
        if (!string.IsNullOrWhiteSpace(businessKey)) { q.Add($"businessKey={Uri.EscapeDataString(businessKey)}"); }

        using HttpRequestMessage req = CreateRequest(HttpMethod.Get, $"/v1/runs/{parsedRunId.Value}/tasks?{string.Join('&', q)}");
        using HttpResponseMessage resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(resp, ct).ConfigureAwait(false);
        return await ReadRawJsonElementAsync(resp, ct).ConfigureAwait(false);
    }

    public async Task<JsonElement> GetRunResultsAsync(
        string runId,
        string? cursor,
        int limit,
        string? businessKey,
        CancellationToken ct = default)
    {
        RunId parsedRunId = ParsePositiveRunId(runId);
        List<string> q = [$"limit={limit}"];
        if (!string.IsNullOrWhiteSpace(cursor)) { q.Add($"cursor={Uri.EscapeDataString(cursor)}"); }
        if (!string.IsNullOrWhiteSpace(businessKey)) { q.Add($"businessKey={Uri.EscapeDataString(businessKey)}"); }

        using HttpRequestMessage req = CreateRequest(HttpMethod.Get, $"/v1/runs/{parsedRunId.Value}/results?{string.Join('&', q)}");
        using HttpResponseMessage resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(resp, ct).ConfigureAwait(false);
        return await ReadRawJsonElementAsync(resp, ct).ConfigureAwait(false);
    }

    public async Task<JsonElement> ControlRunAsync(
        string runId,
        string action,
        string? mode,
        long? expectedRevision,
        string? idempotencyKey,
        CancellationToken ct = default)
    {
        RunId parsedRunId = ParsePositiveRunId(runId);
        try
        {
            return action.ToLowerInvariant() switch
            {
                "pause" => await _sdkClient.PauseRunAsync(
                    parsedRunId,
                    string.Equals(mode, "HardPause", StringComparison.OrdinalIgnoreCase) ? PauseMode.HardPause : PauseMode.Drain,
                    expectedRevision,
                    idempotencyKey,
                    ct).ConfigureAwait(false),
                "resume" => await _sdkClient.ResumeRunAsync(parsedRunId, expectedRevision, idempotencyKey, ct).ConfigureAwait(false),
                "cancel" => await _sdkClient.CancelRunAsync(parsedRunId, expectedRevision, idempotencyKey, ct).ConfigureAwait(false),
                _ => throw new PlatformValidationException($"Unsupported run control action '{action}'."),
            };
        }
        catch (MaguireApiException ex)
        {
            throw TranslateApiException(ex);
        }
    }

    public async IAsyncEnumerable<RuntimeSseEventDto> StreamRunEventsAsync(
        string runId,
        long? lastEventId,
        bool once,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        RunId parsedRunId = ParsePositiveRunId(runId);
        IAsyncEnumerator<RemoteRunSseEvent> enumerator = _sdkClient
            .StreamRunEventsAsync(parsedRunId, lastEventId, once, ct)
            .GetAsyncEnumerator(ct);
        try
        {
            while (true)
            {
                bool hasNext;
                try
                {
                    hasNext = await enumerator.MoveNextAsync().ConfigureAwait(false);
                }
                catch (MaguireApiException ex)
                {
                    throw TranslateApiException(ex);
                }

                if (!hasNext)
                {
                    yield break;
                }

                RemoteRunSseEvent ev = enumerator.Current;
                yield return new RuntimeSseEventDto(ev.EventSeq, ev.EventType, ev.DataJson);
            }
        }
        finally
        {
            await enumerator.DisposeAsync().ConfigureAwait(false);
        }
    }

    public async Task<IReadOnlyList<RuntimeTaskAttemptDto>> GetTaskAttemptsAsync(string taskId, CancellationToken ct = default)
    {
        GlobalTaskId parsed = ParsePositiveTaskId(taskId);
        try
        {
            IReadOnlyList<RemoteTaskAttemptItem> items = await _sdkClient.GetTaskAttemptsAsync(parsed, ct).ConfigureAwait(false);
            return items.Select(static a => new RuntimeTaskAttemptDto(
                a.TaskId,
                a.AttemptEpoch,
                a.RunId,
                a.WorkerId,
                a.WorkerIncarnation,
                a.Outcome,
                a.ErrorCategory,
                a.ErrorMessage,
                a.ClaimedAtUtc,
                a.CompletedAtUtc)).ToArray();
        }
        catch (MaguireApiException ex)
        {
            throw TranslateApiException(ex);
        }
    }

    public async Task<RuntimeTaskReplayDto> ReplayTaskAsync(string taskId, string? reason, CancellationToken ct = default)
    {
        GlobalTaskId parsed = ParsePositiveTaskId(taskId);
        try
        {
            RemoteTaskReplayResult r = await _sdkClient.ReplayTaskAsync(parsed, reason, ct).ConfigureAwait(false);
            return new RuntimeTaskReplayDto(r.TaskId, r.RunId, r.PreviousState, r.CurrentState, r.CurrentEpoch, r.RunReopened);
        }
        catch (MaguireApiException ex)
        {
            throw TranslateApiException(ex);
        }
    }

    public async Task<JsonElement> CreatePlanAsync(CreateRuntimePlanRequest request, CancellationToken ct = default)
    {
        using HttpRequestMessage req = CreateJsonRequest(HttpMethod.Post, "/v1/plans", request);
        using HttpResponseMessage resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(resp, ct).ConfigureAwait(false);
        return await ReadRawJsonElementAsync(resp, ct).ConfigureAwait(false);
    }

    public async Task<JsonElement> PatchPlanAsync(string planId, PatchRuntimePlanRequest request, CancellationToken ct = default)
    {
        using HttpRequestMessage req = CreateJsonRequest(new HttpMethod("PATCH"), $"/v1/plans/{Uri.EscapeDataString(planId)}", request);
        using HttpResponseMessage resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(resp, ct).ConfigureAwait(false);
        return await ReadRawJsonElementAsync(resp, ct).ConfigureAwait(false);
    }

    public async Task<JsonElement?> GetPlanAsync(string planId, CancellationToken ct = default)
    {
        using HttpRequestMessage req = CreateRequest(HttpMethod.Get, $"/v1/plans/{Uri.EscapeDataString(planId)}");
        using HttpResponseMessage resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        await EnsureSuccessAsync(resp, ct).ConfigureAwait(false);
        return await ReadRawJsonElementAsync(resp, ct).ConfigureAwait(false);
    }

    public async Task<RuntimeMonitoringOverviewDto> GetMonitoringOverviewAsync(CancellationToken ct = default)
    {
        JsonElement caps;
        try
        {
            caps = await _sdkClient.GetCapabilitiesAsync(ct).ConfigureAwait(false);
        }
        catch (MaguireApiException ex)
        {
            throw TranslateApiException(ex);
        }

        using HttpRequestMessage wReq = CreateRequest(HttpMethod.Get, "/v1/workers");
        using HttpResponseMessage wResp = await _http.SendAsync(wReq, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(wResp, ct).ConfigureAwait(false);
        JsonElement workersDoc = await ReadRawJsonElementAsync(wResp, ct).ConfigureAwait(false);
        RuntimeWorkerSummaryDto[] workers =
            workersDoc.ValueKind == JsonValueKind.Object &&
            workersDoc.TryGetProperty("items", out JsonElement workerItems) &&
            workerItems.ValueKind == JsonValueKind.Array
                ? JsonSerializer.Deserialize<RuntimeWorkerSummaryDto[]>(workerItems.GetRawText(), JsonOptions) ?? []
                : [];

        using HttpRequestMessage pReq = CreateRequest(HttpMethod.Get, "/v1/partitions");
        using HttpResponseMessage pResp = await _http.SendAsync(pReq, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(pResp, ct).ConfigureAwait(false);
        JsonElement partsDoc = await ReadRawJsonElementAsync(pResp, ct).ConfigureAwait(false);
        RuntimePartitionSummaryDto[] partitions =
            partsDoc.ValueKind == JsonValueKind.Object &&
            partsDoc.TryGetProperty("items", out JsonElement partItems) &&
            partItems.ValueKind == JsonValueKind.Array
                ? JsonSerializer.Deserialize<RuntimePartitionSummaryDto[]>(partItems.GetRawText(), JsonOptions) ?? []
                : [];

        using HttpRequestMessage mReq = CreateRequest(HttpMethod.Get, "/metrics");
        using HttpResponseMessage mResp = await _http.SendAsync(mReq, ct).ConfigureAwait(false);
        string metricsText = mResp.IsSuccessStatusCode
            ? await mResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false)
            : string.Empty;

        return new RuntimeMonitoringOverviewDto(caps, workers, partitions, metricsText);
    }

    public async Task<JsonElement> DrainWorkerAsync(string workerId, CancellationToken ct = default)
    {
        using HttpRequestMessage req = CreateRequest(HttpMethod.Post, $"/v1/workers/{Uri.EscapeDataString(workerId)}/drain");
        using HttpResponseMessage resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(resp, ct).ConfigureAwait(false);
        return await ReadRawJsonElementAsync(resp, ct).ConfigureAwait(false);
    }

    public async Task<JsonElement> CreateSubscriptionAsync(
        string subscriptionId,
        string tenantId,
        string kind,
        string destination,
        string? secretRef,
        string? eventTypeFilter,
        bool isActive,
        CancellationToken ct = default)
    {
        object payload = new { subscriptionId, kind, destination, tenantId, secretRef, eventTypeFilter, isActive };
        using HttpRequestMessage req = CreateJsonRequest(HttpMethod.Post, "/v1/subscriptions", payload);
        using HttpResponseMessage resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(resp, ct).ConfigureAwait(false);
        return await ReadRawJsonElementAsync(resp, ct).ConfigureAwait(false);
    }

    public async Task PutTenantSecretAsync(
        string tenantId,
        string secretRef,
        string secretValue,
        CancellationToken ct = default)
    {
        try
        {
            await _sdkClient.PutSecretAsync(tenantId, secretRef, secretValue, ct).ConfigureAwait(false);
        }
        catch (MaguireApiException ex)
        {
            throw TranslateApiException(ex);
        }
    }

    public async Task<HostCapabilitiesDto> GetCapabilitiesAsync(CancellationToken ct = default)
    {
        try
        {
            JsonElement raw = await _sdkClient.GetCapabilitiesAsync(ct).ConfigureAwait(false);
            string product = TryGetString(raw, "product") ?? "Maguire.Host";
            string targetFramework = TryGetString(raw, "targetFramework") ?? "unknown";
            string storageProvider = TryGetString(raw, "storageProvider") ?? "unknown";
            int schemaVersion = raw.TryGetProperty("schemaVersion", out JsonElement sv) && sv.ValueKind == JsonValueKind.Number ? sv.GetInt32() : 0;
            string role = TryGetString(raw, "role") ?? "unknown";
            string[] protocols = ReadStringArray(raw, "protocols");
            string[] features = ReadStringArray(raw, "features");
            HashSet<string> featureSet = new(features, StringComparer.OrdinalIgnoreCase);

            return new HostCapabilitiesDto(
                Product: product,
                TargetFramework: targetFramework,
                StorageProvider: storageProvider,
                SchemaVersion: schemaVersion,
                Role: role,
                Protocols: protocols,
                Features: features,
                SupportsRunCatalog: featureSet.Contains("runs-catalog"),
                SupportsRunSummary: featureSet.Contains("runs-summary"),
                SupportsFailuresCatalog: featureSet.Contains("failures-catalog"),
                SupportsPlansCatalog: featureSet.Contains("plans-catalog"),
                SupportsPlanExecutions: featureSet.Contains("plan-executions"),
                SupportsResourcesSnapshot: featureSet.Contains("resources-snapshot"),
                SupportsWorkerActivity: featureSet.Contains("worker-activity"),
                SupportsRunWorkers: featureSet.Contains("run-workers"),
                SupportsRunAssets: featureSet.Contains("run-assets"),
                SupportsPackageUpload: featureSet.Contains("package-uploads"),
                RawJson: raw);
        }
        catch (MaguireApiException ex)
        {
            throw TranslateApiException(ex);
        }
    }

    public async Task<RuntimeRunsCatalogPageDto> QueryRunsAsync(
        string? tenantId = null,
        string? spiderId = null,
        string? spiderVersion = null,
        IReadOnlyList<string>? states = null,
        string? sourceKind = null,
        string? planId = null,
        DateTimeOffset? createdFromUtc = null,
        DateTimeOffset? createdToUtc = null,
        string? cursor = null,
        int limit = 50,
        CancellationToken ct = default)
    {
        try
        {
            RemoteRunsCatalogPage page = await _sdkClient.QueryRunsAsync(
                tenantId, spiderId, spiderVersion, states, sourceKind, planId, createdFromUtc, createdToUtc, cursor, limit, ct)
                .ConfigureAwait(false);
            return new RuntimeRunsCatalogPageDto(
                page.Items.Select(static i => new RuntimeRunCatalogEntryDto(
                    MapRunRecord(i.Run),
                    new RuntimeRunCatalogTaskCountsDto(
                        i.TaskCounts.SucceededCount,
                        i.TaskCounts.DeadCount,
                        i.TaskCounts.ActiveTaskCount,
                        i.TaskCounts.TotalMaterializedTaskCount,
                        i.TaskCounts.CountsSampledAtUtc))).ToArray(),
                page.NextCursor,
                page.HasMore,
                page.AsOfUtc,
                page.Coverage);
        }
        catch (MaguireApiException ex)
        {
            throw TranslateApiException(ex);
        }
    }

    public async Task<RuntimeRunsSummaryDto> GetRunsSummaryAsync(
        string? tenantId = null,
        string? spiderId = null,
        string? spiderVersion = null,
        IReadOnlyList<string>? states = null,
        string? sourceKind = null,
        string? planId = null,
        DateTimeOffset? createdFromUtc = null,
        DateTimeOffset? createdToUtc = null,
        IReadOnlyList<string>? spiderIds = null,
        CancellationToken ct = default)
    {
        try
        {
            RemoteRunsSummary summary = await _sdkClient.GetRunsSummaryAsync(
                tenantId, spiderId, spiderVersion, states, sourceKind, planId, createdFromUtc, createdToUtc, spiderIds, ct)
                .ConfigureAwait(false);
            return new RuntimeRunsSummaryDto(
                summary.StateCounts,
                summary.TotalRunCount,
                summary.ActiveRunCount,
                summary.ActiveSpiderCount,
                summary.PausedOnlySpiderCount,
                summary.Spiders.Select(static s => new RuntimeSpiderRunSummaryDto(
                    s.SpiderId,
                    s.TotalRunCount,
                    s.ActiveRunCount,
                    s.PausedRunCount,
                    s.LastStartedAtUtc,
                    s.LastSucceededTerminalAtUtc,
                    s.LatestState,
                    s.LatestRunId)).ToArray(),
                summary.AsOfUtc,
                summary.Coverage);
        }
        catch (MaguireApiException ex)
        {
            throw TranslateApiException(ex);
        }
    }

    public async Task<RuntimeFailuresCatalogPageDto> QueryFailuresAsync(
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
        try
        {
            RemoteFailuresCatalogPage page = await _sdkClient.QueryFailuresAsync(
                mode, tenantId, runId, spiderId, businessKey, eventKind, fromUtc, toUtc, cursor, limit, includeSummary, ct)
                .ConfigureAwait(false);
            return new RuntimeFailuresCatalogPageDto(
                page.Mode,
                page.Items.Select(static i => new RuntimeFailureCatalogEntryDto(
                    i.FailureEventId,
                    i.EventKind,
                    i.TenantId,
                    i.RunId,
                    i.SpiderId,
                    i.SpiderVersion,
                    i.TaskId,
                    i.AttemptEpoch,
                    i.WorkerId,
                    i.WorkerIncarnation,
                    i.BusinessKey,
                    i.ErrorCategory,
                    i.ErrorMessage,
                    i.OccurredAtUtc,
                    i.CurrentTaskState)).ToArray(),
                page.NextCursor,
                page.HasMore,
                page.AsOfUtc,
                page.CoverageFromUtc,
                page.Summary is null ? null : new RuntimeFailuresCountSummaryDto(page.Summary.TotalCount, page.Summary.AttemptFailedCount, page.Summary.EnteredDeadCount),
                page.Coverage);
        }
        catch (MaguireApiException ex)
        {
            throw TranslateApiException(ex);
        }
    }

    public async Task<RuntimePlansCatalogPageDto> QueryPlansAsync(
        string? tenantId = null,
        string? spiderId = null,
        bool? enabled = null,
        string? cursor = null,
        int limit = 50,
        CancellationToken ct = default)
    {
        try
        {
            RemotePlansCatalogPage page = await _sdkClient.QueryPlansAsync(tenantId, spiderId, enabled, cursor, limit, ct)
                .ConfigureAwait(false);
            return new RuntimePlansCatalogPageDto(
                page.Items.Select(static i => new RuntimePlanCatalogItemDto(
                    i.PlanId, i.TenantId, i.SolutionId, i.SpiderId, i.SpiderVersion, i.CronExpression,
                    i.IntervalMs, i.OneShotAtUtc, i.TimeZoneId, i.Enabled, i.MisfirePolicy, i.OverlapPolicy,
                    i.ScheduleRevision, i.NextFireAtUtc, i.LastFireAtUtc, i.ActiveRunId, i.UpdatedAtUtc,
                    i.LastStatus, i.LastReason, i.LastRunId, i.LastOccurrenceFiredAtUtc)).ToArray(),
                page.NextCursor,
                page.HasMore,
                page.AsOfUtc);
        }
        catch (MaguireApiException ex)
        {
            throw TranslateApiException(ex);
        }
    }

    public async Task<RuntimePlanExecutionsPageDto> GetPlanExecutionsAsync(
        string planId,
        DateTimeOffset? fromUtc = null,
        DateTimeOffset? toUtc = null,
        string? cursor = null,
        int limit = 50,
        CancellationToken ct = default)
    {
        try
        {
            RemotePlanExecutionsPage page = await _sdkClient.GetPlanExecutionsAsync(planId, fromUtc, toUtc, cursor, limit, ct)
                .ConfigureAwait(false);
            return new RuntimePlanExecutionsPageDto(
                page.PlanId,
                page.Items.Select(static i => new RuntimePlanExecutionItemDto(
                    i.PlanId, i.FireId, i.ScheduledAtUtc, i.ActualTriggeredAtUtc, i.Status, i.Reason, i.RunId, i.ReplacedRunId)).ToArray(),
                page.NextCursor,
                page.HasMore,
                page.AsOfUtc);
        }
        catch (MaguireApiException ex)
        {
            throw TranslateApiException(ex);
        }
    }

    public async Task<RuntimeResourcesSnapshotDto> GetResourcesSnapshotAsync(
        string? scope = null,
        string? scopeId = null,
        string? tenantId = null,
        string? workerId = null,
        string? runId = null,
        string? stage = null,
        CancellationToken ct = default)
    {
        try
        {
            RemoteResourcesSnapshot s = await _sdkClient.GetResourcesSnapshotAsync(scope, scopeId, tenantId, workerId, runId, stage, ct)
                .ConfigureAwait(false);
            return new RuntimeResourcesSnapshotDto(
                s.AsOfUtc,
                s.Coverage,
                s.WorkerId,
                s.WorkerIncarnation,
                s.MaxBufferedBytesPerWorker,
                s.CurrentWorkerBufferedBytes,
                s.CachedUnusedCredits,
                s.TotalHttpInUse,
                s.TotalHttpWaiters,
                s.Scopes.Select(static sc => new RuntimeResourceScopeSnapshotDto(
                    sc.Scope, sc.ScopeId, sc.PolicyRevision, sc.MaxConcurrency, sc.GrantedConcurrency,
                    sc.InUseConcurrency, sc.FrozenConcurrency, sc.AvailableConcurrency, sc.MaxRequestsPerSecond,
                    sc.AvailableRateTokens, sc.MaxBufferedBytes, sc.CurrentBufferedBytes, sc.EnforcementState,
                    sc.PrimaryWaitCondition, MapWaiter(sc.Waiters))).ToArray(),
                s.Stages.Select(static st => new RuntimeStageResourceSnapshotDto(
                    st.Stage, st.Limit, st.InUse, st.Available, MapWaiter(st.Waiters)!)).ToArray(),
                s.BrowserSessions is null
                    ? null
                    : new RuntimeBrowserSessionSnapshotDto(
                        s.BrowserSessions.ActiveSessionCount,
                        s.BrowserSessions.Sessions.Select(static bs => new RuntimeActiveBrowserSessionDto(
                            bs.SessionHandleId, bs.WorkerId, bs.WorkerIncarnation, bs.TenantId, bs.RunId, bs.SpiderId, bs.StartedAtUtc)).ToArray(),
                        s.BrowserSessions.TotalCreatedCount,
                        s.BrowserSessions.TotalCreateFailures,
                        s.BrowserSessions.TotalCloseFailures,
                        s.BrowserSessions.LastSanitizedCloseError,
                        s.BrowserSessions.LastCloseErrorAtUtc),
                MapWaiter(s.HttpWaiters),
                MapWaiter(s.ByteWaiters));
        }
        catch (MaguireApiException ex)
        {
            throw TranslateApiException(ex);
        }
    }

    public async Task<RuntimeWorkerActivityResponseDto?> GetWorkerActivityAsync(
        string workerId,
        string? stage = null,
        string? spiderId = null,
        CancellationToken ct = default)
    {
        try
        {
            RemoteWorkerActivityResponse? r = await _sdkClient.GetWorkerActivityAsync(workerId, stage, spiderId, ct).ConfigureAwait(false);
            if (r is null)
            {
                return null;
            }

            return new RuntimeWorkerActivityResponseDto(
                r.WorkerId,
                r.Incarnation,
                r.State,
                r.IsStale,
                r.LastSeenUtc,
                r.TelemetryUpdatedAtUtc,
                r.TelemetrySequence,
                r.Coverage,
                r.TotalLeasedPending,
                r.TotalExecuting,
                r.ActiveBrowserSessions,
                r.ActiveDownloads,
                r.Activities.Select(MapActivityRow).ToArray(),
                r.Plugins.Select(static p => new RuntimeWorkerPluginStatusDto(
                    p.PackageId, p.Version, p.ContentHash, p.SpiderIds, p.State, p.SanitizedError, p.ConfirmedAtUtc)).ToArray(),
                r.ProcessSample is null
                    ? null
                    : new RuntimeProcessResourceSampleDto(
                        r.ProcessSample.SampledAtUtc, r.ProcessSample.WorkingSetBytes, r.ProcessSample.ProcessCpuPercent,
                        r.ProcessSample.ProcessorCount, r.ProcessSample.GcHeapSizeBytes, r.ProcessSample.GcTotalAllocatedBytes,
                        r.ProcessSample.GcGen0Delta, r.ProcessSample.GcGen1Delta, r.ProcessSample.GcGen2Delta, r.ProcessSample.IsStale),
                r.VolumeSample is null
                    ? null
                    : new RuntimeLocalVolumeSampleDto(
                        r.VolumeSample.SampledAtUtc, r.VolumeSample.VolumeRoot, r.VolumeSample.AvailableFreeBytes,
                        r.VolumeSample.TotalSizeBytes, r.VolumeSample.IsStale, r.VolumeSample.SanitizedError),
                r.HardwareSample is null
                    ? null
                    : new RuntimeHostHardwareSampleDto(
                        r.HardwareSample.SampledAtUtc, r.HardwareSample.CpuLoadPercent, r.HardwareSample.TotalPhysicalMemoryBytes,
                        r.HardwareSample.AvailablePhysicalMemoryBytes, r.HardwareSample.IsStale, r.HardwareSample.SanitizedError));
        }
        catch (MaguireApiException ex)
        {
            throw TranslateApiException(ex);
        }
    }

    public async Task<RuntimeRunWorkersResponseDto> GetRunWorkersAsync(
        string runId,
        string? stage = null,
        string? spiderId = null,
        CancellationToken ct = default)
    {
        RunId parsed = ParsePositiveRunId(runId);
        try
        {
            RemoteRunWorkersResponse r = await _sdkClient.GetRunWorkersAsync(parsed, stage, spiderId, ct).ConfigureAwait(false);
            return new RuntimeRunWorkersResponseDto(
                r.RunId,
                r.AsOfUtc,
                r.Coverage,
                r.TotalLeasedPending,
                r.TotalExecuting,
                r.TotalActiveBrowserSessions,
                r.TotalActiveDownloads,
                r.Workers.Select(static w => new RuntimeRunWorkerContributionDto(
                    w.WorkerId, w.Incarnation, w.State, w.IsStale, w.LastSeenUtc, w.TelemetryUpdatedAtUtc,
                    w.LeasedPending, w.Executing, w.ActiveBrowserSessions, w.ActiveDownloads, w.LastActivityAtUtc,
                    w.Activities.Select(MapActivityRow).ToArray())).ToArray());
        }
        catch (MaguireApiException ex)
        {
            throw TranslateApiException(ex);
        }
    }

    public async Task<RuntimeRunAssetsPageDto> GetRunAssetsAsync(
        string runId,
        string? cursor = null,
        int limit = 50,
        CancellationToken ct = default)
    {
        RunId parsed = ParsePositiveRunId(runId);
        try
        {
            RemoteRunAssetsPage page = await _sdkClient.GetRunAssetsAsync(parsed, cursor, limit, ct).ConfigureAwait(false);
            return new RuntimeRunAssetsPageDto(
                page.RunId,
                page.Items.Select(static i => new RuntimeRunAssetReferenceDto(
                    i.ReferenceId, i.RunId, i.TaskId, i.BusinessKey, i.SafeFileName, i.ContentType,
                    i.LengthBytes, i.Sha256Digest, i.CreatedAtUtc, i.AvailabilityState)).ToArray(),
                page.NextCursor,
                page.HasMore,
                page.TotalReferenceCount,
                page.DistinctObjectCount);
        }
        catch (MaguireApiException ex)
        {
            throw TranslateApiException(ex);
        }
    }

    public async Task<RuntimeAssetContentHandle?> OpenRunAssetContentAsync(
        string runId,
        long referenceId,
        CancellationToken ct = default)
    {
        RunId parsed = ParsePositiveRunId(runId);
        try
        {
            RemoteAssetContentStream? remote = await _sdkClient.OpenRunAssetContentAsync(parsed, referenceId, ct).ConfigureAwait(false);
            if (remote is null)
            {
                return null;
            }

            return new RuntimeAssetContentHandle(remote.Stream, remote.ContentType, remote.FileName, remote.ContentLength, remote);
        }
        catch (MaguireApiException ex)
        {
            throw TranslateApiException(ex);
        }
    }

    public async Task<RuntimeSpiderVersionDto> UploadSpiderPackageAsync(
        Stream packageStream,
        string fileName,
        bool activate = false,
        string? activationMode = null,
        CancellationToken ct = default)
    {
        try
        {
            RemoteSpiderVersionInfo info = await _sdkClient.UploadSpiderPackageAsync(packageStream, fileName, activate, activationMode, ct)
                .ConfigureAwait(false);
            return new RuntimeSpiderVersionDto(
                info.PackageId, info.Version, info.ContentHash, info.SdkVersion, info.SpiderIds, info.State,
                info.IsDefaultActive, info.Revision, info.UpdatedAtUtc);
        }
        catch (MaguireApiException ex)
        {
            throw TranslateApiException(ex);
        }
    }

    private static RuntimeRunDto MapRunRecord(RemoteRunRecord r) =>
        new(
            r.RunId,
            r.TenantId,
            r.SolutionId,
            r.SpiderId,
            r.PackageId,
            r.SpiderVersion,
            r.ContentHash,
            r.State,
            r.PauseMode,
            r.Generation,
            r.CommandRevision,
            r.IsInputSealed,
            r.DiscoveredCount,
            r.DuplicateCount,
            r.CreatedAtUtc,
            r.UpdatedAtUtc,
            r.StartedAtUtc,
            r.TerminalAtUtc,
            r.SourceKind,
            r.PlanId);

    private static RuntimeWaiterMetricsDto? MapWaiter(RemoteWaiterMetrics? w) =>
        w is null ? null : new RuntimeWaiterMetricsDto(w.CurrentWaiting, w.TotalWaitCount, w.CumulativeWaitMs, w.LastWaitCondition);

    private static RuntimeWorkerActivityRowDto MapActivityRow(RemoteWorkerActivityRow a) =>
        new(a.RunId, a.TenantId, a.SpiderId, a.SpiderVersion, a.Stage, a.LeasedPending, a.Executing, a.ActiveBrowserSessions, a.ActiveDownloads, a.LastActivityAtUtc);

    private static string? TryGetString(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out JsonElement p) && p.ValueKind == JsonValueKind.String
            ? p.GetString()
            : null;

    private static string[] ReadStringArray(JsonElement obj, string name)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out JsonElement p) || p.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        List<string> list = [];
        foreach (JsonElement item in p.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } s)
            {
                list.Add(s);
            }
        }

        return list.ToArray();
    }

    public void Dispose()
    {
        _sdkClient.Dispose();
        if (_ownsHttp)
        {
            _http.Dispose();
        }
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string relativePath)
    {
        HttpRequestMessage req = new(method, new Uri(relativePath, UriKind.Relative));
        if (!string.IsNullOrWhiteSpace(_options.BearerToken))
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.BearerToken.Trim());
        }
        else if (!string.IsNullOrWhiteSpace(_options.ApiKey))
        {
            req.Headers.TryAddWithoutValidation("X-Maguire-Api-Key", _options.ApiKey.Trim());
        }

        return req;
    }

    private HttpRequestMessage CreateJsonRequest(HttpMethod method, string relativePath, object payload, string? idempotencyKey = null)
    {
        HttpRequestMessage req = CreateRequest(method, relativePath);
        req.Content = new StringContent(JsonSerializer.Serialize(payload, JsonOptions), Encoding.UTF8, "application/json");
        if (!string.IsNullOrWhiteSpace(idempotencyKey))
        {
            req.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey.Trim());
        }

        return req;
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        if (resp.IsSuccessStatusCode)
        {
            return;
        }

        string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        throw TranslateHttpStatus(resp.StatusCode, body);
    }

    private static RunId ParsePositiveRunId(string runId)
    {
        if (string.IsNullOrWhiteSpace(runId) ||
            !RunId.TryParse(runId.Trim(), CultureInfo.InvariantCulture, out RunId parsed))
        {
            throw new PlatformValidationException($"Invalid RunId '{runId}'; expected a positive 64-bit integer.");
        }

        return parsed;
    }

    private static GlobalTaskId ParsePositiveTaskId(string taskId)
    {
        if (string.IsNullOrWhiteSpace(taskId) ||
            !GlobalTaskId.TryParse(taskId.Trim(), CultureInfo.InvariantCulture, out GlobalTaskId parsed))
        {
            throw new PlatformValidationException($"Invalid TaskId '{taskId}'; expected a positive 64-bit integer.");
        }

        return parsed;
    }

    private static Exception TranslateApiException(MaguireApiException ex) =>
        TranslateHttpStatus(ex.StatusCode ?? HttpStatusCode.InternalServerError, ex.ResponseBody ?? ex.Message);

    private static Exception TranslateHttpStatus(HttpStatusCode statusCode, string detail) =>
        statusCode switch
        {
            HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity => new PlatformValidationException(detail),
            HttpStatusCode.Unauthorized => new PlatformUnauthorizedException(detail),
            HttpStatusCode.Forbidden => new PlatformForbiddenException(detail),
            HttpStatusCode.NotFound => new PlatformNotFoundException(detail),
            HttpStatusCode.Conflict => new PlatformConflictException(detail),
            _ => new HttpRequestException($"Runtime API returned HTTP {(int)statusCode}: {detail}", null, statusCode),
        };

    private static async Task<T?> ReadJsonAsync<T>(HttpResponseMessage resp, CancellationToken ct)
    {
        await using Stream stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        return await JsonSerializer.DeserializeAsync<T>(stream, JsonOptions, ct).ConfigureAwait(false);
    }

    private static async Task<JsonElement> ReadRawJsonElementAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        await using Stream stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using JsonDocument doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
        return doc.RootElement.Clone();
    }
}
