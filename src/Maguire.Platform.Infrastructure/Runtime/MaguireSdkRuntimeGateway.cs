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

    public async Task<RuntimeRunDto> CreateRunAsync(
        string tenantId,
        string solutionId,
        string spiderId,
        string? spiderVersion,
        bool sealInput,
        string? idempotencyKey,
        IReadOnlyList<RuntimeTaskSubmissionDto>? tasks,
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
            return r is null
                ? null
                : new RuntimeRunDto(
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
                    r.UpdatedAtUtc);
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
