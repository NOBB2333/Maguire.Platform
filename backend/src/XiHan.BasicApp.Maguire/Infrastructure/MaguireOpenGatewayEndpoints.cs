// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SqlSugar;
using XiHan.BasicApp.Contracts;
using XiHan.BasicApp.Maguire.Domain.Entities;
using XiHan.BasicApp.Maguire.Operations.MgServices;
using XiHan.BasicApp.Runtime.Persistence;
using XiHan.Framework.Persistence.Abstractions.Identifiers;
using XiHan.Framework.Persistence.SqlSugar;
using XiHan.Framework.Primitives;
using XiHan.Framework.Hosting.AspNetCore.Endpoints;

namespace XiHan.BasicApp.Maguire.Infrastructure;

/// <summary>
/// 外部 B2B 客户 OpenAPI 网关端点
/// </summary>
/// <remarks>
/// 提供 <c>POST/GET /api/open/v1/{endpointCode}</c> 与 <c>GET /api/open/v1/jobs/{requestId}</c>，绕过平台 JWT 管道，直接基于 API 密钥零缓存鉴权、限流、原子配额与幂等退款履约
/// </remarks>
public static partial class MaguireOpenGatewayEndpoints
{
    /// <summary>
    /// API 密钥请求头名称
    /// </summary>
    public const string ApiKeyHeader = "X-Maguire-Api-Key";

    /// <summary>
    /// 可选服务版本请求头名称
    /// </summary>
    public const string ServiceVersionHeader = "X-Maguire-Service-Version";

    /// <summary>
    /// 可选目标租户请求头名称
    /// </summary>
    public const string TargetTenantHeader = "X-Maguire-Tenant-Id";

    /// <summary>
    /// 幂等键请求头名称
    /// </summary>
    public const string IdempotencyKeyHeader = "Idempotency-Key";

    /// <summary>
    /// 幂等重放响应头名称
    /// </summary>
    public const string IdempotencyReplayedHeader = "X-Idempotency-Replayed";

    private const string AuthErrorCode = "MAGUIRE_AUTH_001";
    private const string GrantDeniedErrorCode = "MAGUIRE_DENIED_003";
    private const string TenantDeniedErrorCode = "MAGUIRE_DENIED_004";
    private const string RateLimitErrorCode = "MAGUIRE_UNAVAILABLE_005";
    private const string QuotaExhaustedErrorCode = "MAGUIRE_UNAVAILABLE_006";

    private static readonly SemaphoreSlim _sqliteQuotaGate = new(1, 1);

    /// <summary>
    /// 映射外部客户 OpenAPI 网关端点
    /// </summary>
    /// <param name="endpoints">端点路由构建器</param>
    /// <returns>同一构建器</returns>
    public static IEndpointRouteBuilder MapMaguireOpenGateway(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        PipelineBypassMetadata.BypassXiHanPipeline(
            endpoints.MapPost("/api/open/v1/{endpointCode}", (HttpContext http, string endpointCode) => InvokeAsync(http, endpointCode, isGet: false)))
            .ExcludeFromDescription();

        PipelineBypassMetadata.BypassXiHanPipeline(
            endpoints.MapGet("/api/open/v1/{endpointCode}", (HttpContext http, string endpointCode) => InvokeAsync(http, endpointCode, isGet: true)))
            .ExcludeFromDescription();

        PipelineBypassMetadata.BypassXiHanPipeline(
            endpoints.MapGet("/api/open/v1/jobs/{requestId}", GetJobStatusAsync))
            .ExcludeFromDescription();

        return endpoints;
    }

    /// <summary>
    /// 幂等执行配额退款并回退对应计费周期用量
    /// </summary>
    /// <param name="scopes">作用域工厂</param>
    /// <param name="requestId">原请求唯一标识</param>
    /// <param name="grant">授权实体</param>
    /// <param name="clock">时间源</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>实际完成首次退款返回真，已退过款返回假</returns>
    public static async Task<bool> RefundQuotaAsync(
        IServiceScopeFactory scopes,
        string requestId,
        MgApiGrant grant,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scopes);
        ArgumentException.ThrowIfNullOrWhiteSpace(requestId);
        ArgumentNullException.ThrowIfNull(grant);
        ArgumentNullException.ThrowIfNull(clock);

        var refunded = false;
        var now = clock.GetUtcNow().ToUniversalTime();
        var result = await StoreScope.WriteAsync(scopes, async (services, token) =>
        {
            var uow = services.GetRequiredService<SqlSugarUnitOfWork>();
            var ids = services.GetRequiredService<IIdGenerator<Guid>>();
            var client = uow.ConnectionFor(typeof(MgQuotaLedger));
            var dbType = client.CurrentConnectionConfig.DbType;

            var sqliteLocked = false;
            if (dbType == DbType.Sqlite)
            {
                await _sqliteQuotaGate.WaitAsync(token).ConfigureAwait(false);
                sqliteLocked = true;
            }

            try
            {
                await client.Ado.BeginTranAsync().ConfigureAwait(false);
                try
                {
                    var ledgerId = ids.NewId();
                    var inserted = await TryInsertLedgerAsync(
                        client,
                        dbType,
                        ledgerId,
                        grant.OwnerTenantId,
                        requestId,
                        grant.Id,
                        delta: -1,
                        reason: "refund",
                        now,
                        token).ConfigureAwait(false);
                    if (!inserted)
                    {
                        await client.Ado.RollbackTranAsync().ConfigureAwait(false);
                        return Result.Success();
                    }

                    // 读取原扣费发生时间以回退对应的日、月结算周期
                    var charge = await client.Queryable<MgQuotaLedger>()
                        .Where(l => l.RequestId == requestId && l.Reason == "charge")
                        .FirstAsync(token)
                        .ConfigureAwait(false);
                    var chargedAt = charge?.OccurredAtUtc ?? now;
                    var (dailyKey, monthlyKey) = ComputePeriodKeys(chargedAt, grant.QuotaTimeZone);

                    await DecrementUsageAsync(client, grant.Id, "daily", dailyKey, token).ConfigureAwait(false);
                    await DecrementUsageAsync(client, grant.Id, "monthly", monthlyKey, token).ConfigureAwait(false);

                    await client.Ado.CommitTranAsync().ConfigureAwait(false);
                    refunded = true;
                    return Result.Success();
                }
                catch
                {
                    await client.Ado.RollbackTranAsync().ConfigureAwait(false);
                    throw;
                }
            }
            finally
            {
                if (sqliteLocked)
                {
                    _sqliteQuotaGate.Release();
                }
            }
        }, cancellationToken).ConfigureAwait(false);

        return result.IsSuccess && refunded;
    }

    /// <summary>
    /// 处理外部数据服务调用请求
    /// </summary>
    /// <param name="http">HTTP 上下文</param>
    /// <param name="endpointCode">服务端点编码</param>
    /// <param name="isGet">是否为 GET 请求</param>
    /// <returns>HTTP 响应结果</returns>
    private static async Task<IResult> InvokeAsync(HttpContext http, string endpointCode, bool isGet)
    {
        var ct = http.RequestAborted;
        var services = http.RequestServices;
        var scopes = services.GetRequiredService<IServiceScopeFactory>();
        var clock = services.GetRequiredService<TimeProvider>();
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(MaguireOpenGatewayEndpoints));
        var startedAt = clock.GetUtcNow();
        var totalWatch = Stopwatch.StartNew();
        var stages = new List<MgCallStageTiming>(6);

        var trimmedEndpoint = endpointCode.Trim();
        var requestId = $"gw_{Guid.NewGuid():N}";

        // 第一阶段：零缓存 API 密钥鉴权（支持即时吊销）
        var authWatch = Stopwatch.StartNew();
        var authOutcome = await AuthenticateAsync(scopes, http.Request, startedAt, ct).ConfigureAwait(false);
        authWatch.Stop();
        if (authOutcome.Caller is not { } caller)
        {
            stages.Add(new MgCallStageTiming("auth", "failed", authWatch.ElapsedMilliseconds, authOutcome.ErrorCode ?? AuthErrorCode));
            stages.Add(new MgCallStageTiming("quota", "skipped", 0, "auth_failed"));
            stages.Add(new MgCallStageTiming("validation", "skipped", 0, "auth_failed"));
            stages.Add(new MgCallStageTiming("dispatch", "skipped", 0, "auth_failed"));
            stages.Add(new MgCallStageTiming("fulfillment", "skipped", 0, "auth_failed"));
            stages.Add(new MgCallStageTiming("projection", "skipped", 0, "auth_failed"));
            return ProblemResponse(StatusCodes.Status401Unauthorized, authOutcome.ErrorCode ?? AuthErrorCode, "Unauthorized", authOutcome.Detail ?? "Invalid or revoked API key.", requestId);
        }

        // 幂等键校验与重放检测（按 appId + endpointCode + idempotencyKey 隔离）
        var idempotencyKey = http.Request.Headers[IdempotencyKeyHeader].FirstOrDefault()?.Trim();
        if (!string.IsNullOrEmpty(idempotencyKey))
        {
            if (idempotencyKey.Length > 64)
            {
                return ProblemResponse(StatusCodes.Status400BadRequest, MaguireErrors.ArgumentInvalid, "Bad Request", "Idempotency-Key must not exceed 64 characters.", requestId);
            }

            requestId = ComputeIdempotentRequestId(caller.App.Id, trimmedEndpoint, idempotencyKey);
            var replay = await TryReplayAsync(scopes, http.Response, requestId, caller.App.Id, ct).ConfigureAwait(false);
            if (replay is not null)
            {
                return replay;
            }
        }

        // 绑定与授权校验
        var requestedVersion = http.Request.Headers[ServiceVersionHeader].FirstOrDefault()?.Trim();
        var bindingOutcome = await ResolveBindingAndGrantAsync(scopes, caller, trimmedEndpoint, requestedVersion, ct).ConfigureAwait(false);
        if (bindingOutcome.Binding is not { } binding || bindingOutcome.Grant is not { } grant)
        {
            stages.Add(new MgCallStageTiming("auth", "failed", authWatch.ElapsedMilliseconds, bindingOutcome.ErrorCode ?? GrantDeniedErrorCode));
            stages.Add(new MgCallStageTiming("quota", "skipped", 0, "authorization_failed"));
            stages.Add(new MgCallStageTiming("validation", "skipped", 0, "authorization_failed"));
            stages.Add(new MgCallStageTiming("dispatch", "skipped", 0, "authorization_failed"));
            stages.Add(new MgCallStageTiming("fulfillment", "skipped", 0, "authorization_failed"));
            stages.Add(new MgCallStageTiming("projection", "skipped", 0, "authorization_failed"));
            totalWatch.Stop();
            await PersistCallLogAsync(scopes, caller.App.OwnerTenantId, requestId, caller, bindingOutcome.Binding, trimmedEndpoint, bindingOutcome.StatusCode, "rejected", totalWatch.ElapsedMilliseconds, null, false, null, stages, bindingOutcome.ErrorCode, startedAt, clock.GetUtcNow(), null, ct).ConfigureAwait(false);
            return ProblemResponse(bindingOutcome.StatusCode, bindingOutcome.ErrorCode ?? GrantDeniedErrorCode, bindingOutcome.StatusCode == 404 ? "Not Found" : "Forbidden", bindingOutcome.Detail ?? "Access denied.", requestId);
        }

        // GET 便捷入口仅允许 StoredQuery 模式
        if (isGet && !string.Equals(binding.Mode, "StoredQuery", StringComparison.Ordinal))
        {
            return ProblemResponse(StatusCodes.Status405MethodNotAllowed, MaguireErrors.ArgumentInvalid, "Method Not Allowed", "GET is only supported for StoredQuery endpoints.", requestId);
        }

        // 目标租户白名单校验
        var requestedTenant = http.Request.Headers[TargetTenantHeader].FirstOrDefault()?.Trim();
        var targetTenant = string.IsNullOrEmpty(requestedTenant) ? caller.App.TargetTenantId : requestedTenant;
        if (!IsTargetTenantAllowed(grant.AllowedTenantsJson, caller.App.TargetTenantId, targetTenant))
        {
            stages.Add(new MgCallStageTiming("auth", "failed", authWatch.ElapsedMilliseconds, TenantDeniedErrorCode));
            stages.Add(new MgCallStageTiming("quota", "skipped", 0, "tenant_denied"));
            stages.Add(new MgCallStageTiming("validation", "skipped", 0, "tenant_denied"));
            stages.Add(new MgCallStageTiming("dispatch", "skipped", 0, "tenant_denied"));
            stages.Add(new MgCallStageTiming("fulfillment", "skipped", 0, "tenant_denied"));
            stages.Add(new MgCallStageTiming("projection", "skipped", 0, "tenant_denied"));
            totalWatch.Stop();
            await PersistCallLogAsync(scopes, caller.App.OwnerTenantId, requestId, caller, binding, trimmedEndpoint, StatusCodes.Status403Forbidden, "rejected", totalWatch.ElapsedMilliseconds, null, false, null, stages, TenantDeniedErrorCode, startedAt, clock.GetUtcNow(), null, ct).ConfigureAwait(false);
            return ProblemResponse(StatusCodes.Status403Forbidden, TenantDeniedErrorCode, "Forbidden", $"Target tenant '{targetTenant}' is not allowed by this grant.", requestId);
        }

        stages.Add(new MgCallStageTiming("auth", "ok", authWatch.ElapsedMilliseconds, caller.Key.KeyPrefix));

        // 第二阶段：参数解析与禁用控制平面字段校验（校验失败不扣配额）
        var validationWatch = Stopwatch.StartNew();
        var parsedInput = isGet
            ? ParseQueryInput(http.Request.Query)
            : await ParseBodyInputAsync(http.Request, ct).ConfigureAwait(false);
        validationWatch.Stop();
        if (!parsedInput.TryGetValue(out var customerInput))
        {
            var err = parsedInput.Error!;
            stages.Add(new MgCallStageTiming("quota", "skipped", 0, "blocked_by_validation"));
            stages.Add(new MgCallStageTiming("validation", "failed", validationWatch.ElapsedMilliseconds, err.Code));
            stages.Add(new MgCallStageTiming("dispatch", "skipped", 0, "blocked_by_validation"));
            stages.Add(new MgCallStageTiming("fulfillment", "skipped", 0, "blocked_by_validation"));
            stages.Add(new MgCallStageTiming("projection", "skipped", 0, "blocked_by_validation"));
            totalWatch.Stop();
            var errorBody = BuildProblemJson(StatusCodes.Status400BadRequest, err.Code, "Bad Request", err.Message, requestId);
            await PersistCallLogAsync(scopes, caller.App.OwnerTenantId, requestId, caller, binding, trimmedEndpoint, StatusCodes.Status400BadRequest, "rejected", totalWatch.ElapsedMilliseconds, null, string.Equals(binding.Mode, "AsyncJob", StringComparison.Ordinal), null, stages, err.Code, startedAt, clock.GetUtcNow(), string.IsNullOrEmpty(idempotencyKey) ? null : errorBody, ct).ConfigureAwait(false);
            return JsonResponse(StatusCodes.Status400BadRequest, errorBody, "application/problem+json");
        }

        var validationStage = new MgCallStageTiming("validation", "ok", validationWatch.ElapsedMilliseconds, "payload_clean");

        // 第三阶段：每分钟 RPM 限流与原子日/月配额预扣
        var quotaWatch = Stopwatch.StartNew();
        var (rpmAllowed, retryAfterSeconds) = await TryAcquireRpmAsync(
            scopes,
            http.RequestServices.GetService<IMaguireRpmLimiter>(),
            grant,
            startedAt,
            ct).ConfigureAwait(false);
        if (!rpmAllowed)
        {
            quotaWatch.Stop();
            stages.Add(new MgCallStageTiming("quota", "failed", quotaWatch.ElapsedMilliseconds, "rpm_limit_exceeded"));
            stages.Add(validationStage);
            stages.Add(new MgCallStageTiming("dispatch", "skipped", 0, "rate_limited"));
            stages.Add(new MgCallStageTiming("fulfillment", "skipped", 0, "rate_limited"));
            stages.Add(new MgCallStageTiming("projection", "skipped", 0, "rate_limited"));
            totalWatch.Stop();
            http.Response.Headers["Retry-After"] = retryAfterSeconds.ToString(CultureInfo.InvariantCulture);
            await PersistCallLogAsync(scopes, caller.App.OwnerTenantId, requestId, caller, binding, trimmedEndpoint, StatusCodes.Status429TooManyRequests, "rejected", totalWatch.ElapsedMilliseconds, null, false, null, stages, RateLimitErrorCode, startedAt, clock.GetUtcNow(), null, ct).ConfigureAwait(false);
            return ProblemResponse(StatusCodes.Status429TooManyRequests, RateLimitErrorCode, "Too Many Requests", "Per-grant RPM rate limit exceeded.", requestId);
        }

        var quotaOutcome = await ReserveQuotaAsync(scopes, requestId, grant, startedAt, ct).ConfigureAwait(false);
        quotaWatch.Stop();
        if (quotaOutcome == QuotaReserveStatus.DuplicateIdempotencyKey)
        {
            // 并发重复幂等请求：等待胜出请求落库后重放
            var concurrentReplay = await WaitForReplayAsync(scopes, http.Response, requestId, caller.App.Id, ct).ConfigureAwait(false);
            return concurrentReplay ?? ProblemResponse(StatusCodes.Status409Conflict, "MAGUIRE_CONFLICT_010", "Conflict", "A request with the same Idempotency-Key is currently in progress.", requestId);
        }

        if (quotaOutcome != QuotaReserveStatus.Reserved)
        {
            stages.Add(new MgCallStageTiming("quota", "failed", quotaWatch.ElapsedMilliseconds, quotaOutcome == QuotaReserveStatus.DailyExhausted ? "daily_quota_exhausted" : "monthly_quota_exhausted"));
            stages.Add(validationStage);
            stages.Add(new MgCallStageTiming("dispatch", "skipped", 0, "quota_exhausted"));
            stages.Add(new MgCallStageTiming("fulfillment", "skipped", 0, "quota_exhausted"));
            stages.Add(new MgCallStageTiming("projection", "skipped", 0, "quota_exhausted"));
            totalWatch.Stop();
            await PersistCallLogAsync(scopes, caller.App.OwnerTenantId, requestId, caller, binding, trimmedEndpoint, StatusCodes.Status429TooManyRequests, "rejected", totalWatch.ElapsedMilliseconds, null, false, null, stages, QuotaExhaustedErrorCode, startedAt, clock.GetUtcNow(), null, ct).ConfigureAwait(false);
            return ProblemResponse(StatusCodes.Status429TooManyRequests, QuotaExhaustedErrorCode, "Too Many Requests", $"Grant {quotaOutcome.ToString().ToLowerInvariant()}.", requestId);
        }

        stages.Add(new MgCallStageTiming("quota", "ok", quotaWatch.ElapsedMilliseconds, "reserved"));
        stages.Add(validationStage);

        // 第四阶段：合并输入并解析运行时
        var mergedInput = MergeInputJson(binding.InputTemplateJson, customerInput, binding.DataScopeJson);
        var dispatchWatch = Stopwatch.StartNew();
        await using var gatewayScope = scopes.CreateAsyncScope();
        var gateway = gatewayScope.ServiceProvider.GetRequiredService<MaguireRuntimeGateway>();
        var resolvedRuntime = await gateway.ResolveRuntimeAsync(binding.RuntimeCode, ct, binding.OwnerTenantId).ConfigureAwait(false);
        dispatchWatch.Stop();
        var isAsyncJob = string.Equals(binding.Mode, "AsyncJob", StringComparison.Ordinal);

        if (!resolvedRuntime.TryGetValue(out var runtime))
        {
            var errCode = resolvedRuntime.Error?.Code ?? MaguireErrors.RuntimeUnreachable;
            stages.Add(new MgCallStageTiming("dispatch", "failed", dispatchWatch.ElapsedMilliseconds, errCode));
            stages.Add(new MgCallStageTiming("fulfillment", "skipped", 0, "runtime_unavailable"));
            stages.Add(new MgCallStageTiming("projection", "skipped", 0, "runtime_unavailable"));
            var refunded = !grant.BillOnFailure && await RefundQuotaAsync(scopes, requestId, grant, clock, CancellationToken.None).ConfigureAwait(false);
            totalWatch.Stop();
            var body = BuildProblemJson(StatusCodes.Status503ServiceUnavailable, errCode, "Service Unavailable", "Target runtime is unavailable.", requestId, refunded);
            await PersistCallLogAsync(scopes, caller.App.OwnerTenantId, requestId, caller, binding, trimmedEndpoint, StatusCodes.Status503ServiceUnavailable, "failed", totalWatch.ElapsedMilliseconds, null, isAsyncJob, isAsyncJob ? "Failed" : null, stages, errCode, startedAt, clock.GetUtcNow(), string.IsNullOrEmpty(idempotencyKey) ? null : body, ct).ConfigureAwait(false);
            return JsonResponse(StatusCodes.Status503ServiceUnavailable, body, "application/problem+json");
        }

        stages.Add(new MgCallStageTiming("dispatch", "ok", dispatchWatch.ElapsedMilliseconds, runtime.RuntimeCode));

        // 第五与第六阶段：按绑定模式执行并应用数据范围过滤与字段投影
        ExecutionOutcome exec;
        try
        {
            exec = binding.Mode switch
            {
                "StoredQuery" => await ExecuteStoredQueryAsync(gateway, runtime, binding, targetTenant, mergedInput, requestId, ct).ConfigureAwait(false),
                "AsyncJob" => await ExecuteAsyncJobAsync(gateway, runtime, binding, targetTenant, mergedInput, requestId, ct).ConfigureAwait(false),
                _ => await ExecuteRealtimeInvokeAsync(gateway, runtime, binding, targetTenant, mergedInput, requestId, ct).ConfigureAwait(false),
            };
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogGatewayExecutionFailed(logger, exception, requestId, trimmedEndpoint);
            exec = new ExecutionOutcome(
                StatusCodes.Status502BadGateway,
                "failed",
                null,
                isAsyncJob ? "Failed" : null,
                MaguireErrors.RuntimeRequestFailed,
                BuildProblemJson(StatusCodes.Status502BadGateway, MaguireErrors.RuntimeRequestFailed, "Bad Gateway", "Upstream execution failed.", requestId),
                new MgCallStageTiming("fulfillment", "failed", 0, "unhandled_exception"),
                new MgCallStageTiming("projection", "skipped", 0, "execution_failed"),
                Failed: true);
        }

        stages.Add(exec.FulfillmentStage);
        stages.Add(exec.ProjectionStage);

        // 失败且未配置失败计费时执行幂等退款
        if (exec.Failed && !grant.BillOnFailure)
        {
            await RefundQuotaAsync(scopes, requestId, grant, clock, CancellationToken.None).ConfigureAwait(false);
        }

        totalWatch.Stop();
        var completedAt = isAsyncJob && exec.HttpStatus == StatusCodes.Status202Accepted ? (DateTimeOffset?)null : clock.GetUtcNow();
        await PersistCallLogAsync(
            scopes,
            caller.App.OwnerTenantId,
            requestId,
            caller,
            binding,
            trimmedEndpoint,
            exec.HttpStatus,
            exec.BusinessStatus,
            totalWatch.ElapsedMilliseconds,
            exec.PrimaryRunId,
            isAsyncJob,
            exec.JobState,
            stages,
            exec.ErrorCode,
            startedAt,
            completedAt,
            string.IsNullOrEmpty(idempotencyKey) ? null : exec.ResponseJson,
            CancellationToken.None).ConfigureAwait(false);

        return JsonResponse(exec.HttpStatus, exec.ResponseJson, exec.HttpStatus >= 400 ? "application/problem+json" : "application/json");
    }

    /// <summary>
    /// 轮询异步作业执行状态并在终态失败时幂等退款
    /// </summary>
    /// <param name="http">HTTP 上下文</param>
    /// <param name="requestId">作业请求唯一标识</param>
    /// <returns>作业状态与可选结果 JSON</returns>
    private static async Task<IResult> GetJobStatusAsync(HttpContext http, string requestId)
    {
        var ct = http.RequestAborted;
        var services = http.RequestServices;
        var scopes = services.GetRequiredService<IServiceScopeFactory>();
        var clock = services.GetRequiredService<TimeProvider>();
        var now = clock.GetUtcNow();

        var authOutcome = await AuthenticateAsync(scopes, http.Request, now, ct).ConfigureAwait(false);
        if (authOutcome.Caller is not { } caller)
        {
            return ProblemResponse(StatusCodes.Status401Unauthorized, authOutcome.ErrorCode ?? AuthErrorCode, "Unauthorized", authOutcome.Detail ?? "Invalid or revoked API key.", requestId);
        }

        var trimmedId = requestId.Trim();
        var (log, binding, grant) = await StoreScope.ReadAsync(scopes, async (sp, token) =>
        {
            var uow = sp.GetRequiredService<SqlSugarUnitOfWork>();
            var callLog = await uow.ConnectionFor(typeof(MgApiCallLog))
                .Queryable<MgApiCallLog>()
                .Where(c => c.RequestId == trimmedId && c.IsAsyncJob && c.AppId == caller.App.Id)
                .FirstAsync(token)
                .ConfigureAwait(false);
            if (callLog is null || callLog.ServiceBindingId is null)
            {
                return (callLog, (MgServiceBinding?)null, (MgApiGrant?)null);
            }

            var svc = await uow.ConnectionFor(typeof(MgServiceBinding))
                .Queryable<MgServiceBinding>()
                .Where(b => !b.IsDeleted && b.Id == callLog.ServiceBindingId.Value)
                .FirstAsync(token)
                .ConfigureAwait(false);
            var gr = await uow.ConnectionFor(typeof(MgApiGrant))
                .Queryable<MgApiGrant>()
                .Where(g => !g.IsDeleted && g.AppId == caller.App.Id && g.ServiceBindingId == callLog.ServiceBindingId.Value)
                .FirstAsync(token)
                .ConfigureAwait(false);
            return (callLog, svc, gr);
        }, ct).ConfigureAwait(false);

        if (log is null || binding is null)
        {
            return ProblemResponse(StatusCodes.Status404NotFound, MaguireErrors.CallLogNotFound, "Not Found", $"Job '{trimmedId}' was not found.", trimmedId);
        }

        if (string.IsNullOrWhiteSpace(log.PrimaryRunId))
        {
            var pending = new JsonObject
            {
                ["requestId"] = log.RequestId,
                ["jobId"] = log.RequestId,
                ["runId"] = null,
                ["status"] = log.JobState ?? log.BusinessStatus,
            };
            return JsonResponse(StatusCodes.Status200OK, pending.ToJsonString());
        }

        await using var gatewayScope = scopes.CreateAsyncScope();
        var gateway = gatewayScope.ServiceProvider.GetRequiredService<MaguireRuntimeGateway>();
        var resolved = await gateway.ResolveRuntimeAsync(binding.RuntimeCode, ct, binding.OwnerTenantId).ConfigureAwait(false);
        if (!resolved.TryGetValue(out var runtime))
        {
            return ProblemResponse(StatusCodes.Status503ServiceUnavailable, MaguireErrors.RuntimeUnreachable, "Service Unavailable", "Target runtime is unavailable.", trimmedId);
        }

        var runResp = await gateway.GetAsync(runtime, $"/v1/runs/{Uri.EscapeDataString(log.PrimaryRunId)}", ct, caller.App.TargetTenantId).ConfigureAwait(false);
        if (!runResp.IsSuccess)
        {
            return ProblemResponse(StatusCodes.Status502BadGateway, MaguireErrors.RuntimeRequestFailed, "Bad Gateway", runResp.ErrorMessage ?? "Failed to query run status.", trimmedId);
        }

        var runState = MaguireJsonHelpers.ReadString(runResp.Payload, "state", "status") ?? "Running";
        if (IsSucceededRunState(runState))
        {
            var resResp = await gateway.GetAsync(runtime, $"/v1/runs/{Uri.EscapeDataString(log.PrimaryRunId)}/results?limit=100", ct, caller.App.TargetTenantId).ConfigureAwait(false);
            var projected = resResp.IsSuccess && resResp.Payload is { } rawResults
                ? ApplyFieldProjection(ApplyDataScopeFilter(rawResults, binding.DataScopeJson), binding.FieldProjectionJson)
                : (JsonElement?)null;
            await UpdateJobLogAsync(scopes, log.Id, "succeeded", "Succeeded", null, now, ct).ConfigureAwait(false);

            var done = new JsonObject
            {
                ["requestId"] = log.RequestId,
                ["jobId"] = log.RequestId,
                ["runId"] = log.PrimaryRunId,
                ["status"] = "Succeeded",
                ["results"] = projected is { } proj ? JsonNode.Parse(proj.GetRawText()) : new JsonArray(),
            };
            return JsonResponse(StatusCodes.Status200OK, done.ToJsonString());
        }

        if (IsFailedRunState(runState))
        {
            var refunded = false;
            if (grant is not null && !grant.BillOnFailure)
            {
                refunded = await RefundQuotaAsync(scopes, log.RequestId, grant, clock, CancellationToken.None).ConfigureAwait(false);
            }

            var errMsg = MaguireJsonHelpers.ReadString(runResp.Payload, "errorMessage", "failureReason") ?? $"Run ended in state {runState}.";
            await UpdateJobLogAsync(scopes, log.Id, "failed", runState, MaguireErrors.RuntimeRequestFailed, now, ct).ConfigureAwait(false);

            var failed = new JsonObject
            {
                ["requestId"] = log.RequestId,
                ["jobId"] = log.RequestId,
                ["runId"] = log.PrimaryRunId,
                ["status"] = runState,
                ["refunded"] = refunded,
                ["error"] = errMsg,
            };
            return JsonResponse(StatusCodes.Status200OK, failed.ToJsonString());
        }

        var inProgress = new JsonObject
        {
            ["requestId"] = log.RequestId,
            ["jobId"] = log.RequestId,
            ["runId"] = log.PrimaryRunId,
            ["status"] = runState,
        };
        return JsonResponse(StatusCodes.Status200OK, inProgress.ToJsonString());
    }

    /// <summary>
    /// 执行 StoredQuery 模式：查询最近一次运行的结果并应用数据范围与字段投影
    /// </summary>
    /// <param name="gateway">运行时网关</param>
    /// <param name="runtime">目标运行时</param>
    /// <param name="binding">服务绑定</param>
    /// <param name="targetTenant">目标租户</param>
    /// <param name="mergedInput">合并后输入</param>
    /// <param name="requestId">请求唯一标识</param>
    /// <param name="ct">取消令牌</param>
    /// <returns>执行结果</returns>
    private static async Task<ExecutionOutcome> ExecuteStoredQueryAsync(
        MaguireRuntimeGateway gateway,
        MgRuntimeConnection runtime,
        MgServiceBinding binding,
        string targetTenant,
        JsonObject mergedInput,
        string requestId,
        CancellationToken ct)
    {
        var fulfillWatch = Stopwatch.StartNew();
        var runsPath = MaguireJsonHelpers.BuildPathWithQuery("/v1/runs", ("spiderId", binding.SpiderId), ("limit", "10"));
        var runsResp = await gateway.GetAsync(runtime, runsPath, ct, targetTenant).ConfigureAwait(false);
        if (!runsResp.IsSuccess)
        {
            fulfillWatch.Stop();
            var status = runsResp.HttpStatus == 0 ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status502BadGateway;
            var errCode = runsResp.HttpStatus == 0 ? MaguireErrors.RuntimeUnreachable : MaguireErrors.RuntimeRequestFailed;
            return new ExecutionOutcome(
                status,
                "failed",
                null,
                null,
                errCode,
                BuildProblemJson(status, errCode, "Upstream Error", runsResp.ErrorMessage ?? "Failed to query latest runs.", requestId),
                new MgCallStageTiming("fulfillment", "failed", fulfillWatch.ElapsedMilliseconds, errCode),
                new MgCallStageTiming("projection", "skipped", 0, "upstream_failed"),
                Failed: true);
        }

        var latestRunId = ExtractPreferredRunId(runsResp.Payload);
        if (string.IsNullOrWhiteSpace(latestRunId))
        {
            fulfillWatch.Stop();
            var empty = new JsonObject
            {
                ["requestId"] = requestId,
                ["endpointCode"] = binding.EndpointCode,
                ["mode"] = "StoredQuery",
                ["runId"] = null,
                ["coverage"] = runsResp.Coverage,
                ["data"] = new JsonArray(),
            };
            return new ExecutionOutcome(
                StatusCodes.Status200OK,
                "succeeded",
                null,
                null,
                null,
                empty.ToJsonString(),
                new MgCallStageTiming("fulfillment", "ok", fulfillWatch.ElapsedMilliseconds, "no_runs"),
                new MgCallStageTiming("projection", "ok", 0, "empty"),
                Failed: false);
        }

        var limit = 100;
        if (mergedInput.TryGetPropertyValue("limit", out var limitNode) && limitNode is JsonValue lv && lv.TryGetValue<int>(out var reqLimit))
        {
            limit = Math.Clamp(reqLimit, 1, 500);
        }

        var resultsPath = MaguireJsonHelpers.BuildPathWithQuery(
            $"/v1/runs/{Uri.EscapeDataString(latestRunId)}/results",
            ("limit", limit.ToString(CultureInfo.InvariantCulture)));
        var resultsResp = await gateway.GetAsync(runtime, resultsPath, ct, targetTenant).ConfigureAwait(false);
        fulfillWatch.Stop();
        if (!resultsResp.IsSuccess)
        {
            var status = resultsResp.HttpStatus == 0 ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status502BadGateway;
            var errCode = resultsResp.HttpStatus == 0 ? MaguireErrors.RuntimeUnreachable : MaguireErrors.RuntimeRequestFailed;
            return new ExecutionOutcome(
                status,
                "failed",
                latestRunId,
                null,
                errCode,
                BuildProblemJson(status, errCode, "Upstream Error", resultsResp.ErrorMessage ?? "Failed to query stored results.", requestId),
                new MgCallStageTiming("fulfillment", "failed", fulfillWatch.ElapsedMilliseconds, errCode),
                new MgCallStageTiming("projection", "skipped", 0, "upstream_failed"),
                Failed: true);
        }

        var projWatch = Stopwatch.StartNew();
        var dataElement = resultsResp.Payload is { } raw
            ? ApplyFieldProjection(ApplyDataScopeFilter(raw, binding.DataScopeJson), binding.FieldProjectionJson)
            : JsonElement.Parse("[]");
        projWatch.Stop();

        var body = new JsonObject
        {
            ["requestId"] = requestId,
            ["endpointCode"] = binding.EndpointCode,
            ["mode"] = "StoredQuery",
            ["runId"] = latestRunId,
            ["coverage"] = resultsResp.Coverage,
            ["data"] = JsonNode.Parse(dataElement.GetRawText()),
        };

        return new ExecutionOutcome(
            StatusCodes.Status200OK,
            "succeeded",
            latestRunId,
            null,
            null,
            body.ToJsonString(),
            new MgCallStageTiming("fulfillment", "ok", fulfillWatch.ElapsedMilliseconds, $"run:{latestRunId}"),
            new MgCallStageTiming("projection", "ok", projWatch.ElapsedMilliseconds, "scoped_and_projected"),
            Failed: false);
    }

    /// <summary>
    /// 执行 RealtimeInvoke 模式：实时调用爬虫操作并投影响应
    /// </summary>
    /// <param name="gateway">运行时网关</param>
    /// <param name="runtime">目标运行时</param>
    /// <param name="binding">服务绑定</param>
    /// <param name="targetTenant">目标租户</param>
    /// <param name="mergedInput">合并后输入</param>
    /// <param name="requestId">请求唯一标识</param>
    /// <param name="ct">取消令牌</param>
    /// <returns>执行结果</returns>
    private static async Task<ExecutionOutcome> ExecuteRealtimeInvokeAsync(
        MaguireRuntimeGateway gateway,
        MgRuntimeConnection runtime,
        MgServiceBinding binding,
        string targetTenant,
        JsonObject mergedInput,
        string requestId,
        CancellationToken ct)
    {
        var envelope = new JsonObject
        {
            ["input"] = mergedInput,
            ["waitTimeoutMs"] = binding.TimeoutMs,
            ["tenantId"] = targetTenant,
        };
        if (!string.IsNullOrWhiteSpace(binding.SpiderVersion))
        {
            envelope["spiderVersion"] = binding.SpiderVersion.Trim();
        }

        if (!string.IsNullOrWhiteSpace(binding.DataSourceCode))
        {
            envelope["sourceId"] = binding.DataSourceCode.Trim();
        }

        var path = $"/v1/spiders/{Uri.EscapeDataString(binding.SpiderId)}/operations/{Uri.EscapeDataString(binding.OperationName)}/invoke";
        var resp = await gateway.SendAsync(runtime, HttpMethod.Post, path, envelope.ToJsonString(), ct, null, binding.TimeoutMs).ConfigureAwait(false);
        var primaryRunId = MaguireJsonHelpers.ReadString(resp.Payload, "runId", "primaryRunId", "invocationId");

        if (resp.HttpStatus == StatusCodes.Status202Accepted)
        {
            var accepted = new JsonObject
            {
                ["requestId"] = requestId,
                ["endpointCode"] = binding.EndpointCode,
                ["mode"] = "RealtimeInvoke",
                ["status"] = "Accepted",
                ["runId"] = primaryRunId,
                ["data"] = resp.Payload is { } p ? JsonNode.Parse(p.GetRawText()) : null,
            };
            return new ExecutionOutcome(
                StatusCodes.Status202Accepted,
                "accepted",
                primaryRunId,
                "Pending",
                null,
                accepted.ToJsonString(),
                new MgCallStageTiming("fulfillment", "pending", resp.DurationMs, "http_202"),
                new MgCallStageTiming("projection", "skipped", 0, "invocation_pending"),
                Failed: false);
        }

        if (!resp.IsSuccess)
        {
            var status = resp.HttpStatus == 0 ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status502BadGateway;
            var errCode = resp.HttpStatus == 0 ? MaguireErrors.RuntimeUnreachable : MaguireErrors.RuntimeRequestFailed;
            return new ExecutionOutcome(
                status,
                "failed",
                primaryRunId,
                null,
                errCode,
                BuildProblemJson(status, errCode, "Upstream Error", resp.ErrorMessage ?? "Realtime invocation failed.", requestId),
                new MgCallStageTiming("fulfillment", "failed", resp.DurationMs, resp.ErrorMessage ?? errCode),
                new MgCallStageTiming("projection", "skipped", 0, "upstream_failed"),
                Failed: true);
        }

        var invState = MaguireJsonHelpers.ReadString(resp.Payload, "state");
        var errCategory = MaguireJsonHelpers.ReadString(resp.Payload, "errorCategory");
        if (IsFailedRunState(invState) || !string.IsNullOrWhiteSpace(errCategory))
        {
            var errCode = errCategory ?? MaguireErrors.RuntimeRequestFailed;
            var errMsg = MaguireJsonHelpers.ReadString(resp.Payload, "errorMessage") ?? $"Invocation ended in state {invState ?? "Failed"}.";
            return new ExecutionOutcome(
                StatusCodes.Status502BadGateway,
                "failed",
                primaryRunId,
                null,
                errCode,
                BuildProblemJson(StatusCodes.Status502BadGateway, errCode, "Invocation Failed", errMsg, requestId),
                new MgCallStageTiming("fulfillment", "failed", resp.DurationMs, errCode),
                new MgCallStageTiming("projection", "skipped", 0, "invocation_failed"),
                Failed: true);
        }

        if (IsPendingRunState(invState))
        {
            var pending = new JsonObject
            {
                ["requestId"] = requestId,
                ["endpointCode"] = binding.EndpointCode,
                ["mode"] = "RealtimeInvoke",
                ["status"] = "Accepted",
                ["runId"] = primaryRunId,
                ["data"] = resp.Payload is { } p ? JsonNode.Parse(p.GetRawText()) : null,
            };
            return new ExecutionOutcome(
                StatusCodes.Status202Accepted,
                "accepted",
                primaryRunId,
                "Pending",
                null,
                pending.ToJsonString(),
                new MgCallStageTiming("fulfillment", "pending", resp.DurationMs, invState ?? "pending"),
                new MgCallStageTiming("projection", "skipped", 0, "invocation_pending"),
                Failed: false);
        }

        var projWatch = Stopwatch.StartNew();
        var projected = resp.Payload is { } okPayload
            ? ApplyFieldProjection(okPayload, binding.FieldProjectionJson)
            : JsonElement.Parse("null");
        projWatch.Stop();

        var body = new JsonObject
        {
            ["requestId"] = requestId,
            ["endpointCode"] = binding.EndpointCode,
            ["mode"] = "RealtimeInvoke",
            ["status"] = "Succeeded",
            ["runId"] = primaryRunId,
            ["data"] = JsonNode.Parse(projected.GetRawText()),
        };

        return new ExecutionOutcome(
            StatusCodes.Status200OK,
            "succeeded",
            primaryRunId,
            null,
            null,
            body.ToJsonString(),
            new MgCallStageTiming("fulfillment", "ok", resp.DurationMs, $"http_{resp.HttpStatus}"),
            new MgCallStageTiming("projection", "ok", projWatch.ElapsedMilliseconds, "projected"),
            Failed: false);
    }

    /// <summary>
    /// 执行 AsyncJob 模式：提交异步运行并返回 202 与轮询地址
    /// </summary>
    /// <param name="gateway">运行时网关</param>
    /// <param name="runtime">目标运行时</param>
    /// <param name="binding">服务绑定</param>
    /// <param name="targetTenant">目标租户</param>
    /// <param name="mergedInput">合并后输入</param>
    /// <param name="requestId">请求唯一标识</param>
    /// <param name="ct">取消令牌</param>
    /// <returns>执行结果</returns>
    private static async Task<ExecutionOutcome> ExecuteAsyncJobAsync(
        MaguireRuntimeGateway gateway,
        MgRuntimeConnection runtime,
        MgServiceBinding binding,
        string targetTenant,
        JsonObject mergedInput,
        string requestId,
        CancellationToken ct)
    {
        var task = new JsonObject
        {
            ["kind"] = "Operation",
            ["targetName"] = binding.OperationName,
            ["input"] = mergedInput,
        };
        if (!string.IsNullOrWhiteSpace(binding.DataSourceCode))
        {
            task["sourceId"] = binding.DataSourceCode.Trim();
        }

        var runRequest = new JsonObject
        {
            ["spiderId"] = binding.SpiderId,
            ["tenantId"] = targetTenant,
            ["idempotencyKey"] = requestId,
            ["tasks"] = new JsonArray(task),
        };
        if (!string.IsNullOrWhiteSpace(binding.SpiderVersion))
        {
            runRequest["spiderVersion"] = binding.SpiderVersion.Trim();
        }

        var resp = await gateway.SendAsync(runtime, HttpMethod.Post, "/v1/runs", runRequest.ToJsonString(), ct, null, binding.TimeoutMs).ConfigureAwait(false);
        if (!resp.IsSuccess)
        {
            var status = resp.HttpStatus == 0 ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status502BadGateway;
            var errCode = resp.HttpStatus == 0 ? MaguireErrors.RuntimeUnreachable : MaguireErrors.RuntimeRequestFailed;
            return new ExecutionOutcome(
                status,
                "failed",
                null,
                "Failed",
                errCode,
                BuildProblemJson(status, errCode, "Upstream Error", resp.ErrorMessage ?? "Failed to submit async run.", requestId),
                new MgCallStageTiming("fulfillment", "failed", resp.DurationMs, resp.ErrorMessage ?? errCode),
                new MgCallStageTiming("projection", "skipped", 0, "submit_failed"),
                Failed: true);
        }

        var runId = MaguireJsonHelpers.ReadString(resp.Payload, "runId", "id");
        var accepted = new JsonObject
        {
            ["requestId"] = requestId,
            ["jobId"] = requestId,
            ["runId"] = runId,
            ["status"] = "Accepted",
            ["statusUrl"] = $"/api/open/v1/jobs/{Uri.EscapeDataString(requestId)}",
        };

        return new ExecutionOutcome(
            StatusCodes.Status202Accepted,
            "accepted",
            runId,
            "Accepted",
            null,
            accepted.ToJsonString(),
            new MgCallStageTiming("fulfillment", "pending", resp.DurationMs, $"submitted:{runId ?? "pending"}"),
            new MgCallStageTiming("projection", "skipped", 0, "async_pending"),
            Failed: false);
    }

    /// <summary>
    /// 零缓存校验 API 密钥及其所属应用、客户启用状态
    /// </summary>
    /// <param name="scopes">作用域工厂</param>
    /// <param name="request">HTTP 请求</param>
    /// <param name="now">当前 UTC 时间</param>
    /// <param name="ct">取消令牌</param>
    /// <returns>鉴权结果</returns>
    private static async Task<(CallerContext? Caller, string? ErrorCode, string? Detail)> AuthenticateAsync(
        IServiceScopeFactory scopes,
        HttpRequest request,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var rawKey = ExtractApiKey(request);
        if (string.IsNullOrWhiteSpace(rawKey))
        {
            return (null, AuthErrorCode, "Missing API key.");
        }

        var keyHash = MaguireJsonHelpers.ComputeSha256Hex(rawKey);
        (CallerContext? Caller, string? ErrorCode, string? Detail) authResult = (null, AuthErrorCode, "Authentication failed.");
        var wrote = await StoreScope.WriteAsync(scopes, async (sp, token) =>
        {
            var uow = sp.GetRequiredService<SqlSugarUnitOfWork>();
            var key = await uow.ConnectionFor(typeof(MgApiKey))
                .Queryable<MgApiKey>()
                .Where(k => !k.IsDeleted && k.KeyHash == keyHash)
                .FirstAsync(token)
                .ConfigureAwait(false);
            if (key is null)
            {
                authResult = (null, AuthErrorCode, "Unknown API key.");
                return Result.Success();
            }

            if (key.RevokedAtUtc is not null)
            {
                authResult = (null, AuthErrorCode, "API key has been revoked.");
                return Result.Success();
            }

            if (key.ExpiresAtUtc is { } expires && expires <= now)
            {
                authResult = (null, AuthErrorCode, "API key has expired.");
                return Result.Success();
            }

            var app = await uow.ConnectionFor(typeof(MgApiApplication))
                .Queryable<MgApiApplication>()
                .Where(a => !a.IsDeleted && a.Id == key.AppId)
                .FirstAsync(token)
                .ConfigureAwait(false);
            if (app is null || !app.IsActive)
            {
                authResult = (null, AuthErrorCode, "Application is missing or inactive.");
                return Result.Success();
            }

            var client = await uow.ConnectionFor(typeof(MgApiClient))
                .Queryable<MgApiClient>()
                .Where(c => !c.IsDeleted && c.Id == app.ClientId)
                .FirstAsync(token)
                .ConfigureAwait(false);
            if (client is null || !client.IsActive)
            {
                authResult = (null, AuthErrorCode, "Client is missing or inactive.");
                return Result.Success();
            }

            // 仅更新 LastUsedAtUtc，避免覆盖并发的吊销字段
            await uow.ConnectionFor(typeof(MgApiKey))
                .Updateable<MgApiKey>()
                .SetColumns(k => new MgApiKey { LastUsedAtUtc = now })
                .Where(k => k.Id == key.Id)
                .ExecuteCommandAsync(token)
                .ConfigureAwait(false);

            authResult = (new CallerContext(key, app, client), null, null);
            return Result.Success();
        }, ct).ConfigureAwait(false);

        return wrote.IsSuccess ? authResult : (null, AuthErrorCode, "Authentication failed.");
    }

    /// <summary>
    /// 解析匹配的服务绑定及应用的授权策略
    /// </summary>
    /// <param name="scopes">作用域工厂</param>
    /// <param name="caller">已认证调用方</param>
    /// <param name="endpointCode">端点编码</param>
    /// <param name="requestedVersion">可选版本头</param>
    /// <param name="ct">取消令牌</param>
    /// <returns>绑定、授权与错误状态</returns>
    private static async Task<(MgServiceBinding? Binding, MgApiGrant? Grant, int StatusCode, string? ErrorCode, string? Detail)> ResolveBindingAndGrantAsync(
        IServiceScopeFactory scopes,
        CallerContext caller,
        string endpointCode,
        string? requestedVersion,
        CancellationToken ct)
    {
        return await StoreScope.ReadAsync(scopes, async (sp, token) =>
        {
            var uow = sp.GetRequiredService<SqlSugarUnitOfWork>();
            var owner = caller.App.OwnerTenantId;
            var bindingQuery = uow.ConnectionFor(typeof(MgServiceBinding))
                .Queryable<MgServiceBinding>()
                .Where(b => !b.IsDeleted
                    && b.EndpointCode == endpointCode
                    && (b.OwnerTenantId == owner || b.OwnerTenantId == TenantIds.Platform));
            if (!string.IsNullOrEmpty(requestedVersion))
            {
                bindingQuery = bindingQuery.Where(b => b.Version == requestedVersion);
            }

            var candidates = await bindingQuery.ToListAsync(token).ConfigureAwait(false);
            if (candidates.Count == 0)
            {
                return ((MgServiceBinding?)null, (MgApiGrant?)null, StatusCodes.Status404NotFound, MaguireErrors.ServiceBindingNotFound, $"Service endpoint '{endpointCode}' was not found.");
            }

            var binding = candidates
                .Where(static b => b.IsEnabled)
                .OrderByDescending(b => string.Equals(b.OwnerTenantId, owner, StringComparison.Ordinal))
                .ThenByDescending(static b => b.ModifiedAt ?? b.CreatedAt)
                .ThenByDescending(static b => b.Version, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
            if (binding is null)
            {
                return (candidates[0], (MgApiGrant?)null, StatusCodes.Status403Forbidden, MaguireErrors.ServiceDisabled, $"Service endpoint '{endpointCode}' is disabled.");
            }

            var grant = await uow.ConnectionFor(typeof(MgApiGrant))
                .Queryable<MgApiGrant>()
                .Where(g => !g.IsDeleted && g.AppId == caller.App.Id && g.ServiceBindingId == binding.Id)
                .FirstAsync(token)
                .ConfigureAwait(false);
            if (grant is null || !grant.IsEnabled)
            {
                return (binding, (MgApiGrant?)null, StatusCodes.Status403Forbidden, GrantDeniedErrorCode, "Application is not granted access to this service endpoint.");
            }

            return (binding, grant, StatusCodes.Status200OK, (string?)null, (string?)null);
        }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 在单个事务内原子预扣日与月配额并写入幂等扣费流水
    /// </summary>
    /// <param name="scopes">作用域工厂</param>
    /// <param name="requestId">请求唯一标识</param>
    /// <param name="grant">授权实体</param>
    /// <param name="now">当前 UTC 时间</param>
    /// <param name="ct">取消令牌</param>
    /// <returns>预扣结果状态</returns>
    private static async Task<QuotaReserveStatus> ReserveQuotaAsync(
        IServiceScopeFactory scopes,
        string requestId,
        MgApiGrant grant,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var utcNow = now.ToUniversalTime();
        var (dailyKey, monthlyKey) = ComputePeriodKeys(utcNow, grant.QuotaTimeZone);

        var status = QuotaReserveStatus.MonthlyExhausted;
        var outcome = await StoreScope.WriteAsync(scopes, async (sp, token) =>
        {
            var uow = sp.GetRequiredService<SqlSugarUnitOfWork>();
            var ids = sp.GetRequiredService<IIdGenerator<Guid>>();
            var client = uow.ConnectionFor(typeof(MgQuotaUsage));
            var dbType = client.CurrentConnectionConfig.DbType;

            var sqliteLocked = false;
            if (dbType == DbType.Sqlite)
            {
                await _sqliteQuotaGate.WaitAsync(token).ConfigureAwait(false);
                sqliteLocked = true;
            }

            try
            {
                await client.Ado.BeginTranAsync().ConfigureAwait(false);
                try
                {
                    // 先插入幂等扣费流水，若同 requestId 已扣费则回滚并通知重放
                    var ledgerInserted = await TryInsertLedgerAsync(
                        client,
                        dbType,
                        ids.NewId(),
                        grant.OwnerTenantId,
                        requestId,
                        grant.Id,
                        delta: 1,
                        reason: "charge",
                        utcNow,
                        token).ConfigureAwait(false);
                    if (!ledgerInserted)
                    {
                        await client.Ado.RollbackTranAsync().ConfigureAwait(false);
                        status = QuotaReserveStatus.DuplicateIdempotencyKey;
                        return Result.Success();
                    }

                    // 原子条件自增日配额（used_count < daily_quota）
                    var dailyOk = await TryIncrementUsageAsync(client, dbType, ids.NewId(), grant.OwnerTenantId, grant.Id, "daily", dailyKey, grant.DailyQuota, token).ConfigureAwait(false);
                    if (!dailyOk)
                    {
                        await client.Ado.RollbackTranAsync().ConfigureAwait(false);
                        status = QuotaReserveStatus.DailyExhausted;
                        return Result.Success();
                    }

                    // 原子条件自增月配额（used_count < monthly_quota）
                    var monthlyOk = await TryIncrementUsageAsync(client, dbType, ids.NewId(), grant.OwnerTenantId, grant.Id, "monthly", monthlyKey, grant.MonthlyQuota, token).ConfigureAwait(false);
                    if (!monthlyOk)
                    {
                        await client.Ado.RollbackTranAsync().ConfigureAwait(false);
                        status = QuotaReserveStatus.MonthlyExhausted;
                        return Result.Success();
                    }

                    await client.Ado.CommitTranAsync().ConfigureAwait(false);
                    status = QuotaReserveStatus.Reserved;
                    return Result.Success();
                }
                catch
                {
                    await client.Ado.RollbackTranAsync().ConfigureAwait(false);
                    throw;
                }
            }
            finally
            {
                if (sqliteLocked)
                {
                    _sqliteQuotaGate.Release();
                }
            }
        }, ct).ConfigureAwait(false);

        return outcome.IsSuccess ? status : QuotaReserveStatus.MonthlyExhausted;
    }

    /// <summary>
    /// 按数据库方言幂等插入配额流水
    /// </summary>
    /// <param name="client">数据库客户端</param>
    /// <param name="dbType">数据库类型</param>
    /// <param name="id">流水主键</param>
    /// <param name="ownerTenantId">属主租户 ID</param>
    /// <param name="requestId">请求唯一标识</param>
    /// <param name="grantId">授权主键</param>
    /// <param name="delta">变更量</param>
    /// <param name="reason">记账原因</param>
    /// <param name="occurredAtUtc">发生时间</param>
    /// <param name="ct">取消令牌</param>
    /// <returns>成功插入新行返回真，冲突跳过返回假</returns>
    private static async Task<bool> TryInsertLedgerAsync(
        ISqlSugarClient client,
        DbType dbType,
        Guid id,
        string ownerTenantId,
        string requestId,
        Guid grantId,
        long delta,
        string reason,
        DateTimeOffset occurredAtUtc,
        CancellationToken ct)
    {
        var stamp = Guid.NewGuid().ToString("N");
        if (dbType == DbType.PostgreSQL)
        {
            const string pgSql = """
                INSERT INTO mg_quota_ledger (id, concurrency_stamp, owner_tenant_id, request_id, grant_id, delta, reason, occurred_at_utc, created_at)
                VALUES (@id, @stamp, @owner, @reqId, @grantId, @delta, @reason, @occurredAt, @createdAt)
                ON CONFLICT (request_id, reason) DO NOTHING
                """;
            var affected = await client.Ado.ExecuteCommandAsync(
                pgSql,
                new SugarParameter("@id", id),
                new SugarParameter("@stamp", stamp),
                new SugarParameter("@owner", ownerTenantId),
                new SugarParameter("@reqId", requestId),
                new SugarParameter("@grantId", grantId),
                new SugarParameter("@delta", delta),
                new SugarParameter("@reason", reason),
                new SugarParameter("@occurredAt", occurredAtUtc),
                new SugarParameter("@createdAt", occurredAtUtc)).ConfigureAwait(false);
            return affected > 0;
        }

        if (dbType == DbType.Sqlite)
        {
            const string sqliteSql = """
                INSERT OR IGNORE INTO mg_quota_ledger (id, concurrency_stamp, owner_tenant_id, request_id, grant_id, delta, reason, occurred_at_utc, created_at)
                VALUES (@id, @stamp, @owner, @reqId, @grantId, @delta, @reason, @occurredAt, @createdAt)
                """;
            var affected = await client.Ado.ExecuteCommandAsync(
                sqliteSql,
                new SugarParameter("@id", id),
                new SugarParameter("@stamp", stamp),
                new SugarParameter("@owner", ownerTenantId),
                new SugarParameter("@reqId", requestId),
                new SugarParameter("@grantId", grantId),
                new SugarParameter("@delta", delta),
                new SugarParameter("@reason", reason),
                new SugarParameter("@occurredAt", occurredAtUtc),
                new SugarParameter("@createdAt", occurredAtUtc)).ConfigureAwait(false);
            return affected > 0;
        }

        try
        {
            var entry = new MgQuotaLedger
            {
                Id = id,
                ConcurrencyStamp = stamp,
                OwnerTenantId = ownerTenantId,
                RequestId = requestId,
                GrantId = grantId,
                Delta = delta,
                Reason = reason,
                OccurredAtUtc = occurredAtUtc,
                CreatedAt = occurredAtUtc,
            };
            await client.Insertable(entry).ExecuteCommandAsync(ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is DbException or SqlSugarException)
        {
            return false;
        }
    }

    /// <summary>
    /// 原子初始化周期行并在未超限条件下将用量加一
    /// </summary>
    /// <param name="client">数据库客户端</param>
    /// <param name="dbType">数据库类型</param>
    /// <param name="seedId">初始化主键</param>
    /// <param name="ownerTenantId">属主租户 ID</param>
    /// <param name="grantId">授权主键</param>
    /// <param name="periodKind">周期类型</param>
    /// <param name="periodKey">周期键</param>
    /// <param name="limit">配额上限</param>
    /// <param name="ct">取消令牌</param>
    /// <returns>成功预扣返回真，超限返回假</returns>
    private static async Task<bool> TryIncrementUsageAsync(
        ISqlSugarClient client,
        DbType dbType,
        Guid seedId,
        string ownerTenantId,
        Guid grantId,
        string periodKind,
        string periodKey,
        long limit,
        CancellationToken ct)
    {
        var stamp = Guid.NewGuid().ToString("N");
        if (dbType == DbType.PostgreSQL)
        {
            const string pgInit = """
                INSERT INTO mg_quota_usage (id, concurrency_stamp, owner_tenant_id, grant_id, period_kind, period_key, used_count)
                VALUES (@id, @stamp, @owner, @grantId, @kind, @key, 0)
                ON CONFLICT (grant_id, period_kind, period_key) DO NOTHING
                """;
            await client.Ado.ExecuteCommandAsync(
                pgInit,
                new SugarParameter("@id", seedId),
                new SugarParameter("@stamp", stamp),
                new SugarParameter("@owner", ownerTenantId),
                new SugarParameter("@grantId", grantId),
                new SugarParameter("@kind", periodKind),
                new SugarParameter("@key", periodKey)).ConfigureAwait(false);
        }
        else if (dbType == DbType.Sqlite)
        {
            const string sqliteInit = """
                INSERT OR IGNORE INTO mg_quota_usage (id, concurrency_stamp, owner_tenant_id, grant_id, period_kind, period_key, used_count)
                VALUES (@id, @stamp, @owner, @grantId, @kind, @key, 0)
                """;
            await client.Ado.ExecuteCommandAsync(
                sqliteInit,
                new SugarParameter("@id", seedId),
                new SugarParameter("@stamp", stamp),
                new SugarParameter("@owner", ownerTenantId),
                new SugarParameter("@grantId", grantId),
                new SugarParameter("@kind", periodKind),
                new SugarParameter("@key", periodKey)).ConfigureAwait(false);
        }
        else
        {
            var exists = await client.Queryable<MgQuotaUsage>()
                .Where(u => u.GrantId == grantId && u.PeriodKind == periodKind && u.PeriodKey == periodKey)
                .AnyAsync(ct)
                .ConfigureAwait(false);
            if (!exists)
            {
                try
                {
                    await client.Insertable(new MgQuotaUsage
                    {
                        Id = seedId,
                        ConcurrencyStamp = stamp,
                        OwnerTenantId = ownerTenantId,
                        GrantId = grantId,
                        PeriodKind = periodKind,
                        PeriodKey = periodKey,
                        UsedCount = 0,
                    }).ExecuteCommandAsync(ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is DbException or SqlSugarException)
                {
                    // 并发初始化时交由下方条件更新
                }
            }
        }

        const string updateSql = """
            UPDATE mg_quota_usage
            SET used_count = used_count + 1, concurrency_stamp = @stamp
            WHERE grant_id = @grantId AND period_kind = @kind AND period_key = @key AND used_count < @limit
            """;
        var affected = await client.Ado.ExecuteCommandAsync(
            updateSql,
            new SugarParameter("@stamp", Guid.NewGuid().ToString("N")),
            new SugarParameter("@grantId", grantId),
            new SugarParameter("@kind", periodKind),
            new SugarParameter("@key", periodKey),
            new SugarParameter("@limit", limit)).ConfigureAwait(false);
        return affected == 1;
    }

    /// <summary>
    /// 回退指定周期的配额用量计数
    /// </summary>
    /// <param name="client">数据库客户端</param>
    /// <param name="grantId">授权主键</param>
    /// <param name="periodKind">周期类型</param>
    /// <param name="periodKey">周期键</param>
    /// <param name="ct">取消令牌</param>
    /// <returns>异步任务</returns>
    private static Task<int> DecrementUsageAsync(ISqlSugarClient client, Guid grantId, string periodKind, string periodKey, CancellationToken ct)
    {
        _ = ct;
        const string sql = """
            UPDATE mg_quota_usage
            SET used_count = CASE WHEN used_count > 0 THEN used_count - 1 ELSE 0 END, concurrency_stamp = @stamp
            WHERE grant_id = @grantId AND period_kind = @kind AND period_key = @key
            """;
        return client.Ado.ExecuteCommandAsync(
            sql,
            new SugarParameter("@stamp", Guid.NewGuid().ToString("N")),
            new SugarParameter("@grantId", grantId),
            new SugarParameter("@kind", periodKind),
            new SugarParameter("@key", periodKey));
    }

    /// <summary>
    /// 校验授权级 UTC 固定分钟 RPM 限流
    /// </summary>
    /// <remarks>
    /// 启用 Redis 时交由宿主注入的 <see cref="IMaguireRpmLimiter"/>（Lua 严格固定分钟桶）；
    /// 未启用 Redis 时回落至 <c>mg_quota_usage</c>（<c>period_kind = "rpm"</c>）数据库原子计数，两者语义完全一致；
    /// 日/月计费配额与调用明细始终以数据库为准
    /// </remarks>
    /// <param name="scopes">作用域工厂</param>
    /// <param name="rpmLimiter">可选分布式固定分钟限流器</param>
    /// <param name="grant">授权实体</param>
    /// <param name="nowUtc">当前 UTC 时间</param>
    /// <param name="ct">取消令牌</param>
    /// <returns>是否放行及建议重试秒数</returns>
    private static async Task<(bool Allowed, int RetryAfterSeconds)> TryAcquireRpmAsync(
        IServiceScopeFactory scopes,
        IMaguireRpmLimiter? rpmLimiter,
        MgApiGrant grant,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        var utcNow = nowUtc.ToUniversalTime();
        var retryAfterSeconds = Math.Max(1, 60 - utcNow.Second);
        if (grant.RpmLimit <= 0)
        {
            return (true, retryAfterSeconds);
        }

        if (rpmLimiter is not null)
        {
            return await rpmLimiter.TryAcquireAsync(grant.Id, grant.RpmLimit, utcNow, ct).ConfigureAwait(false);
        }

        var minuteKey = utcNow.ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture);
        var allowed = false;
        var outcome = await StoreScope.WriteAsync(scopes, async (sp, token) =>
        {
            var uow = sp.GetRequiredService<SqlSugarUnitOfWork>();
            var ids = sp.GetRequiredService<IIdGenerator<Guid>>();
            var client = uow.ConnectionFor(typeof(MgQuotaUsage));
            var dbType = client.CurrentConnectionConfig.DbType;

            var sqliteLocked = false;
            if (dbType == DbType.Sqlite)
            {
                await _sqliteQuotaGate.WaitAsync(token).ConfigureAwait(false);
                sqliteLocked = true;
            }

            try
            {
                await client.Ado.BeginTranAsync().ConfigureAwait(false);
                try
                {
                    allowed = await TryIncrementUsageAsync(
                        client,
                        dbType,
                        ids.NewId(),
                        grant.OwnerTenantId,
                        grant.Id,
                        "rpm",
                        minuteKey,
                        grant.RpmLimit,
                        token).ConfigureAwait(false);
                    if (allowed)
                    {
                        await client.Ado.CommitTranAsync().ConfigureAwait(false);
                    }
                    else
                    {
                        await client.Ado.RollbackTranAsync().ConfigureAwait(false);
                    }

                    return Result.Success();
                }
                catch
                {
                    await client.Ado.RollbackTranAsync().ConfigureAwait(false);
                    throw;
                }
            }
            finally
            {
                if (sqliteLocked)
                {
                    _sqliteQuotaGate.Release();
                }
            }
        }, ct).ConfigureAwait(false);

        return (outcome.IsSuccess && allowed, retryAfterSeconds);
    }

    /// <summary>
    /// 尝试重放已处理的幂等请求响应
    /// </summary>
    /// <param name="scopes">作用域工厂</param>
    /// <param name="response">HTTP 响应对象</param>
    /// <param name="requestId">幂等确定性请求 ID</param>
    /// <param name="appId">当前应用主键</param>
    /// <param name="ct">取消令牌</param>
    /// <returns>命中已处理记录时返回重放结果，否则返回空</returns>
    private static async Task<IResult?> TryReplayAsync(
        IServiceScopeFactory scopes,
        HttpResponse response,
        string requestId,
        Guid appId,
        CancellationToken ct)
    {
        var existing = await StoreScope.ReadAsync(scopes, async (sp, token) =>
        {
            var uow = sp.GetRequiredService<SqlSugarUnitOfWork>();
            return await uow.ConnectionFor(typeof(MgApiCallLog))
                .Queryable<MgApiCallLog>()
                .Where(c => c.RequestId == requestId && c.AppId == appId)
                .FirstAsync(token)
                .ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
        if (existing is null)
        {
            return null;
        }

        response.Headers[IdempotencyReplayedHeader] = "true";
        var body = !string.IsNullOrEmpty(existing.ResponseBodyJson)
            ? existing.ResponseBodyJson
            : new JsonObject
            {
                ["requestId"] = existing.RequestId,
                ["endpointCode"] = existing.EndpointCode,
                ["status"] = existing.JobState ?? existing.BusinessStatus,
                ["runId"] = existing.PrimaryRunId,
                ["errorCode"] = existing.ErrorCode,
            }.ToJsonString();
        return JsonResponse(existing.HttpStatus, body, existing.HttpStatus >= 400 ? "application/problem+json" : "application/json");
    }

    /// <summary>
    /// 在并发幂等冲突后短暂等待胜出请求落库并返回重放结果
    /// </summary>
    /// <param name="scopes">作用域工厂</param>
    /// <param name="response">HTTP 响应</param>
    /// <param name="requestId">确定性请求 ID</param>
    /// <param name="appId">应用主键</param>
    /// <param name="ct">取消令牌</param>
    /// <returns>重放结果或空</returns>
    private static async Task<IResult?> WaitForReplayAsync(
        IServiceScopeFactory scopes,
        HttpResponse response,
        string requestId,
        Guid appId,
        CancellationToken ct)
    {
        for (var i = 0; i < 6; i++)
        {
            var replay = await TryReplayAsync(scopes, response, requestId, appId, ct).ConfigureAwait(false);
            if (replay is not null)
            {
                return replay;
            }

            await Task.Delay(50, ct).ConfigureAwait(false);
        }

        return null;
    }

    /// <summary>
    /// 写入网关调用审计日志
    /// </summary>
    /// <param name="scopes">作用域工厂</param>
    /// <param name="ownerTenantId">属主租户 ID</param>
    /// <param name="requestId">请求 ID</param>
    /// <param name="caller">调用方上下文</param>
    /// <param name="binding">命中的服务绑定</param>
    /// <param name="endpointCode">端点编码</param>
    /// <param name="httpStatus">HTTP 状态码</param>
    /// <param name="businessStatus">业务状态</param>
    /// <param name="durationMs">总耗时毫秒</param>
    /// <param name="primaryRunId">主运行 ID</param>
    /// <param name="isAsyncJob">是否异步作业</param>
    /// <param name="jobState">作业状态</param>
    /// <param name="stages">六阶段时间轴</param>
    /// <param name="errorCode">错误码</param>
    /// <param name="startedAt">开始时间</param>
    /// <param name="completedAt">完成时间</param>
    /// <param name="responseBodyJson">可选幂等响应体</param>
    /// <param name="ct">取消令牌</param>
    /// <returns>异步任务</returns>
    private static async Task PersistCallLogAsync(
        IServiceScopeFactory scopes,
        string ownerTenantId,
        string requestId,
        CallerContext caller,
        MgServiceBinding? binding,
        string endpointCode,
        int httpStatus,
        string businessStatus,
        long durationMs,
        string? primaryRunId,
        bool isAsyncJob,
        string? jobState,
        IReadOnlyList<MgCallStageTiming> stages,
        string? errorCode,
        DateTimeOffset startedAt,
        DateTimeOffset? completedAt,
        string? responseBodyJson,
        CancellationToken ct)
    {
        await StoreScope.WriteAsync(scopes, async (sp, token) =>
        {
            var uow = sp.GetRequiredService<SqlSugarUnitOfWork>();
            var ids = sp.GetRequiredService<IIdGenerator<Guid>>();
            var log = new MgApiCallLog
            {
                Id = ids.NewId(),
                ConcurrencyStamp = Guid.NewGuid().ToString("N"),
                OwnerTenantId = ownerTenantId,
                RequestId = requestId,
                ClientId = caller.Client.Id,
                AppId = caller.App.Id,
                KeyPrefix = caller.Key.KeyPrefix,
                ServiceBindingId = binding?.Id,
                EndpointCode = endpointCode,
                HttpStatus = httpStatus,
                BusinessStatus = businessStatus,
                DurationMs = durationMs,
                PrimaryRunId = primaryRunId,
                SecondaryRunIdsJson = "[]",
                IsAsyncJob = isAsyncJob,
                JobState = jobState,
                StageTimingsJson = SerializeStages(stages),
                ErrorCode = errorCode,
                OccurredAtUtc = startedAt,
                CompletedAtUtc = completedAt,
                CreatedAt = startedAt,
                ResponseBodyJson = responseBodyJson,
            };

            try
            {
                await uow.ConnectionFor(typeof(MgApiCallLog)).Insertable(log).ExecuteCommandAsync(token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is DbException or SqlSugarException)
            {
                // 并发同 requestId 写入时保留先落库的记录
            }

            return Result.Success();
        }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 更新异步作业调用日志的终态字段
    /// </summary>
    /// <param name="scopes">作用域工厂</param>
    /// <param name="callLogId">日志主键</param>
    /// <param name="businessStatus">业务状态</param>
    /// <param name="jobState">作业状态</param>
    /// <param name="errorCode">错误码</param>
    /// <param name="completedAt">完成时间</param>
    /// <param name="ct">取消令牌</param>
    /// <returns>异步任务</returns>
    private static async Task UpdateJobLogAsync(
        IServiceScopeFactory scopes,
        Guid callLogId,
        string businessStatus,
        string jobState,
        string? errorCode,
        DateTimeOffset completedAt,
        CancellationToken ct)
    {
        await StoreScope.WriteAsync(scopes, async (sp, token) =>
        {
            var uow = sp.GetRequiredService<SqlSugarUnitOfWork>();
            await uow.ConnectionFor(typeof(MgApiCallLog))
                .Updateable<MgApiCallLog>()
                .SetColumns(c => new MgApiCallLog
                {
                    BusinessStatus = businessStatus,
                    JobState = jobState,
                    ErrorCode = errorCode,
                    CompletedAtUtc = completedAt,
                })
                .Where(c => c.Id == callLogId)
                .ExecuteCommandAsync(token)
                .ConfigureAwait(false);
            return Result.Success();
        }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 从请求头提取 API 密钥明文
    /// </summary>
    /// <param name="request">HTTP 请求</param>
    /// <returns>密钥文本或空</returns>
    private static string? ExtractApiKey(HttpRequest request)
    {
        var headerKey = request.Headers[ApiKeyHeader].FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(headerKey))
        {
            return headerKey.Trim();
        }

        var auth = request.Headers.Authorization.FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(auth) && auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            var bearer = auth["Bearer ".Length..].Trim();
            if (bearer.StartsWith("mgk_", StringComparison.Ordinal))
            {
                return bearer;
            }
        }

        return null;
    }

    /// <summary>
    /// 读取并递归校验 POST JSON 请求体
    /// </summary>
    /// <param name="request">HTTP 请求</param>
    /// <param name="ct">取消令牌</param>
    /// <returns>校验通过返回 JSON 对象，否则返回错误</returns>
    private static async Task<Result<JsonObject>> ParseBodyInputAsync(HttpRequest request, CancellationToken ct)
    {
        using var reader = new StreamReader(request.Body, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        var raw = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return new JsonObject();
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(raw);
        }
        catch (JsonException)
        {
            return Error.Validation(MaguireErrors.JsonInvalid, MaguireMessages.JsonInvalid, MessageArguments.Of(("field", "body")));
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return Error.Validation(MaguireErrors.JsonInvalid, MaguireMessages.JsonInvalid, MessageArguments.Of(("field", "body")));
            }

            var forbidden = MaguireForbiddenFieldsValidator.ValidateElement(doc.RootElement);
            if (forbidden.IsFailure)
            {
                return forbidden.Error!;
            }

            return JsonNode.Parse(doc.RootElement.GetRawText()) as JsonObject ?? new JsonObject();
        }
    }

    /// <summary>
    /// 将 GET 查询参数转换为 JSON 对象并校验禁用字段
    /// </summary>
    /// <param name="query">查询集合</param>
    /// <returns>校验通过返回 JSON 对象</returns>
    private static Result<JsonObject> ParseQueryInput(IQueryCollection query)
    {
        var obj = new JsonObject();
        foreach (var pair in query)
        {
            obj[pair.Key] = pair.Value.Count > 1
                ? new JsonArray([.. pair.Value.Select(static v => (JsonNode?)v)])
                : pair.Value.FirstOrDefault();
        }

        using var doc = JsonDocument.Parse(obj.ToJsonString());
        var forbidden = MaguireForbiddenFieldsValidator.ValidateElement(doc.RootElement);
        return forbidden.IsFailure ? forbidden.Error! : obj;
    }

    /// <summary>
    /// 按模板 &lt; 客户输入 &lt; 锁定数据范围优先级合并输入对象
    /// </summary>
    /// <param name="inputTemplateJson">输入模板 JSON</param>
    /// <param name="customerInput">客户输入对象</param>
    /// <param name="dataScopeJson">锁定数据范围 JSON</param>
    /// <returns>合并后的 JSON 对象</returns>
    private static JsonObject MergeInputJson(string? inputTemplateJson, JsonObject customerInput, string? dataScopeJson)
    {
        var merged = ParseObjectSafe(inputTemplateJson);
        foreach (var pair in customerInput)
        {
            merged[pair.Key] = pair.Value?.DeepClone();
        }

        var lockedScope = ParseObjectSafe(dataScopeJson);
        foreach (var pair in lockedScope)
        {
            // 锁定数据范围始终覆盖客户同名字段
            merged[pair.Key] = pair.Value?.DeepClone();
        }

        return merged;
    }

    /// <summary>
    /// 按 DataScopeJson 键值等值条件过滤结果数组
    /// </summary>
    /// <param name="payload">原始结果 JSON</param>
    /// <param name="dataScopeJson">数据范围过滤 JSON</param>
    /// <returns>过滤后的 JSON 元素</returns>
    private static JsonElement ApplyDataScopeFilter(JsonElement payload, string? dataScopeJson)
    {
        var scope = ParseObjectSafe(dataScopeJson);
        if (scope.Count == 0)
        {
            return payload;
        }

        if (payload.ValueKind == JsonValueKind.Array)
        {
            var filtered = new JsonArray();
            foreach (var item in payload.EnumerateArray())
            {
                if (MatchesScope(item, scope))
                {
                    filtered.Add(JsonNode.Parse(item.GetRawText()));
                }
            }

            return JsonElement.Parse(filtered.ToJsonString());
        }

        if (payload.ValueKind == JsonValueKind.Object)
        {
            foreach (var arrayProp in new[] { "items", "results", "data" })
            {
                if (TryGetPropertyIgnoreCase(payload, arrayProp, out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    var node = JsonNode.Parse(payload.GetRawText()) as JsonObject ?? new JsonObject();
                    var filtered = new JsonArray();
                    foreach (var item in arr.EnumerateArray())
                    {
                        if (MatchesScope(item, scope))
                        {
                            filtered.Add(JsonNode.Parse(item.GetRawText()));
                        }
                    }

                    ReplacePropertyIgnoreCase(node, arrayProp, filtered);
                    return JsonElement.Parse(node.ToJsonString());
                }
            }

            return MatchesScope(payload, scope) ? payload : JsonElement.Parse("null");
        }

        return payload;
    }

    /// <summary>
    /// 按 FieldProjectionJson 字段白名单裁剪响应字段
    /// </summary>
    /// <param name="payload">待裁剪 JSON</param>
    /// <param name="fieldProjectionJson">字段白名单 JSON 数组</param>
    /// <returns>裁剪后的 JSON 元素</returns>
    private static JsonElement ApplyFieldProjection(JsonElement payload, string? fieldProjectionJson)
    {
        var allowed = ParseStringSet(fieldProjectionJson, StringComparer.OrdinalIgnoreCase);
        if (allowed.Count == 0)
        {
            return payload;
        }

        if (payload.ValueKind == JsonValueKind.Array)
        {
            var projected = new JsonArray();
            foreach (var item in payload.EnumerateArray())
            {
                projected.Add(ProjectNode(item, allowed));
            }

            return JsonElement.Parse(projected.ToJsonString());
        }

        if (payload.ValueKind == JsonValueKind.Object)
        {
            foreach (var arrayProp in new[] { "items", "results", "data" })
            {
                if (TryGetPropertyIgnoreCase(payload, arrayProp, out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    var envelope = JsonNode.Parse(payload.GetRawText()) as JsonObject ?? new JsonObject();
                    var projected = new JsonArray();
                    foreach (var item in arr.EnumerateArray())
                    {
                        projected.Add(ProjectNode(item, allowed));
                    }

                    ReplacePropertyIgnoreCase(envelope, arrayProp, projected);
                    return JsonElement.Parse(envelope.ToJsonString());
                }
            }

            foreach (var nestedProp in new[] { "output", "result" })
            {
                if (TryGetPropertyIgnoreCase(payload, nestedProp, out var nested) && nested.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                {
                    var envelope = JsonNode.Parse(payload.GetRawText()) as JsonObject ?? new JsonObject();
                    JsonNode? projectedNested = nested.ValueKind == JsonValueKind.Array
                        ? new JsonArray([.. nested.EnumerateArray().Select(item => ProjectNode(item, allowed))])
                        : ProjectNode(nested, allowed);
                    if (projectedNested is not null)
                    {
                        ReplacePropertyIgnoreCase(envelope, nestedProp, projectedNested);
                        return JsonElement.Parse(envelope.ToJsonString());
                    }
                }
            }

            return JsonElement.Parse(ProjectNode(payload, allowed)?.ToJsonString() ?? "null");
        }

        return payload;
    }

    /// <summary>
    /// 校验目标租户是否在授权白名单内
    /// </summary>
    /// <param name="allowedTenantsJson">授权租户白名单 JSON 数组</param>
    /// <param name="defaultAppTenant">应用默认目标租户</param>
    /// <param name="targetTenant">本次请求的目标租户</param>
    /// <returns>允许访问返回真</returns>
    private static bool IsTargetTenantAllowed(string? allowedTenantsJson, string defaultAppTenant, string targetTenant)
    {
        var allowed = ParseStringSet(allowedTenantsJson, StringComparer.Ordinal);
        if (allowed.Count == 0)
        {
            return string.Equals(targetTenant, defaultAppTenant, StringComparison.Ordinal);
        }

        return allowed.Contains(targetTenant);
    }

    /// <summary>
    /// 按授权时区计算日与月结算周期键
    /// </summary>
    /// <param name="utcNow">UTC 时间</param>
    /// <param name="quotaTimeZone">时区标识</param>
    /// <returns>日键与月键</returns>
    private static (string DailyKey, string MonthlyKey) ComputePeriodKeys(DateTimeOffset utcNow, string? quotaTimeZone)
    {
        var tz = TimeZoneInfo.Utc;
        if (!string.IsNullOrWhiteSpace(quotaTimeZone))
        {
            try
            {
                tz = TimeZoneInfo.FindSystemTimeZoneById(quotaTimeZone.Trim());
            }
            catch (TimeZoneNotFoundException)
            {
                tz = TimeZoneInfo.Utc;
            }
            catch (InvalidTimeZoneException)
            {
                tz = TimeZoneInfo.Utc;
            }
        }

        var local = TimeZoneInfo.ConvertTime(utcNow, tz);
        return (
            local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            local.ToString("yyyy-MM", CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// 计算幂等请求确定性标识
    /// </summary>
    /// <param name="appId">应用主键</param>
    /// <param name="endpointCode">端点编码</param>
    /// <param name="idempotencyKey">调用方幂等键</param>
    /// <returns>长度不超过 128 的确定性标识</returns>
    private static string ComputeIdempotentRequestId(Guid appId, string endpointCode, string idempotencyKey)
        => $"idem_{MaguireJsonHelpers.ComputeSha256Hex($"{appId:N}\n{endpointCode}\n{idempotencyKey}")[..32]}";

    /// <summary>
    /// 判断单个 JSON 项是否满足等值数据范围过滤
    /// </summary>
    /// <param name="item">待检查元素</param>
    /// <param name="scope">等值条件对象</param>
    /// <returns>全部条件匹配返回真</returns>
    private static bool MatchesScope(JsonElement item, JsonObject scope)
    {
        if (item.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        // Maguire.Host 的结果记录将业务字段包在 payload 对象内，同时兼容顶层字段
        var hasPayload = TryGetPropertyIgnoreCase(item, "payload", out var payloadObj)
            && payloadObj.ValueKind == JsonValueKind.Object;

        foreach (var pair in scope)
        {
            var found = TryGetPropertyIgnoreCase(item, pair.Key, out var actual)
                || (hasPayload && TryGetPropertyIgnoreCase(payloadObj, pair.Key, out actual));
            if (!found)
            {
                return false;
            }

            var expectedText = pair.Value?.ToJsonString();
            if (!string.Equals(actual.GetRawText(), expectedText, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// 将单个 JSON 对象裁剪至白名单字段
    /// </summary>
    /// <param name="item">待裁剪元素</param>
    /// <param name="allowed">白名单字段集合</param>
    /// <returns>裁剪后的节点</returns>
    private static JsonNode? ProjectNode(JsonElement item, HashSet<string> allowed)
    {
        if (item.ValueKind != JsonValueKind.Object)
        {
            return JsonNode.Parse(item.GetRawText());
        }

        var projected = new JsonObject();
        foreach (var prop in item.EnumerateObject())
        {
            if (allowed.Contains(prop.Name))
            {
                projected[prop.Name] = JsonNode.Parse(prop.Value.GetRawText());
            }
        }

        return projected;
    }

    /// <summary>
    /// 优先提取已成功的运行标识，否则回退至首条
    /// </summary>
    /// <param name="payload">运行列表响应 JSON</param>
    /// <returns>运行标识或空</returns>
    private static string? ExtractPreferredRunId(JsonElement? payload)
    {
        if (payload is not { } root)
        {
            return null;
        }

        JsonElement array = default;
        if (root.ValueKind == JsonValueKind.Array)
        {
            array = root;
        }
        else if (root.ValueKind == JsonValueKind.Object)
        {
            foreach (var name in new[] { "items", "runs", "data" })
            {
                if (TryGetPropertyIgnoreCase(root, name, out var candidate) && candidate.ValueKind == JsonValueKind.Array)
                {
                    array = candidate;
                    break;
                }
            }
        }

        if (array.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        string? fallbackRunId = null;
        foreach (var item in array.EnumerateArray())
        {
            var runId = MaguireJsonHelpers.ReadNestedString(item, "run", "runId")
                ?? MaguireJsonHelpers.ReadString(item, "runId", "id");
            if (string.IsNullOrWhiteSpace(runId))
            {
                continue;
            }

            fallbackRunId ??= runId;
            var state = MaguireJsonHelpers.ReadNestedString(item, "run", "state", "status")
                ?? MaguireJsonHelpers.ReadString(item, "state", "status");
            if (string.Equals(state, "Succeeded", StringComparison.OrdinalIgnoreCase)
                || string.Equals(state, "CompletedWithErrors", StringComparison.OrdinalIgnoreCase)
                || string.Equals(state, "Completed", StringComparison.OrdinalIgnoreCase))
            {
                return runId;
            }
        }

        return fallbackRunId;
    }

    /// <summary>
    /// 安全解析 JSON 对象文本
    /// </summary>
    /// <param name="json">JSON 文本</param>
    /// <returns>解析后的对象（失败或非对象返回空对象）</returns>
    private static JsonObject ParseObjectSafe(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new JsonObject();
        }

        try
        {
            return JsonNode.Parse(json) as JsonObject ?? new JsonObject();
        }
        catch (JsonException)
        {
            return new JsonObject();
        }
    }

    /// <summary>
    /// 解析 JSON 字符串数组为指定比较器的集合
    /// </summary>
    /// <param name="json">JSON 数组文本</param>
    /// <param name="comparer">字符串比较器</param>
    /// <returns>字符串集合</returns>
    private static HashSet<string> ParseStringSet(string? json, StringComparer comparer)
    {
        var set = new HashSet<string>(comparer);
        if (string.IsNullOrWhiteSpace(json))
        {
            return set;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return set;
            }

            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } name)
                {
                    set.Add(name.Trim());
                }
            }
        }
        catch (JsonException)
        {
            // 非法配置按空集合处理
        }

        return set;
    }

    /// <summary>
    /// 按忽略大小写查找 JSON 对象属性
    /// </summary>
    /// <param name="obj">源对象</param>
    /// <param name="name">目标属性名</param>
    /// <param name="value">输出属性值</param>
    /// <returns>找到属性返回真</returns>
    private static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    /// <summary>
    /// 按忽略大小写替换 JsonObject 中的属性
    /// </summary>
    /// <param name="obj">目标对象</param>
    /// <param name="name">属性名</param>
    /// <param name="value">新值节点</param>
    private static void ReplacePropertyIgnoreCase(JsonObject obj, string name, JsonNode value)
    {
        foreach (var pair in obj.ToList())
        {
            if (string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase))
            {
                obj[pair.Key] = value;
                return;
            }
        }

        obj[name] = value;
    }

    /// <summary>
    /// 判断运行时状态是否表示终态成功
    /// </summary>
    /// <param name="state">运行状态文本</param>
    /// <returns>成功终态返回真</returns>
    private static bool IsSucceededRunState(string? state)
        => string.Equals(state, "Succeeded", StringComparison.OrdinalIgnoreCase)
            || string.Equals(state, "Completed", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 判断运行时状态是否表示终态失败
    /// </summary>
    /// <param name="state">运行状态文本</param>
    /// <returns>失败终态返回真</returns>
    private static bool IsFailedRunState(string? state)
        => string.Equals(state, "Dead", StringComparison.OrdinalIgnoreCase)
            || string.Equals(state, "Cancelled", StringComparison.OrdinalIgnoreCase)
            || string.Equals(state, "Failed", StringComparison.OrdinalIgnoreCase)
            || string.Equals(state, "Faulted", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 判断运行时状态是否表示等待或执行中
    /// </summary>
    /// <param name="state">运行状态文本</param>
    /// <returns>等待中返回真</returns>
    private static bool IsPendingRunState(string? state)
        => string.Equals(state, "Ready", StringComparison.OrdinalIgnoreCase)
            || string.Equals(state, "Leased", StringComparison.OrdinalIgnoreCase)
            || string.Equals(state, "Running", StringComparison.OrdinalIgnoreCase)
            || string.Equals(state, "Pending", StringComparison.OrdinalIgnoreCase)
            || string.Equals(state, "RetryWait", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 序列化六阶段履约时间轴
    /// </summary>
    /// <param name="stages">阶段集合</param>
    /// <returns>JSON 数组文本</returns>
    private static string SerializeStages(IReadOnlyList<MgCallStageTiming> stages)
    {
        var array = new JsonArray();
        foreach (var stage in stages)
        {
            array.Add(new JsonObject
            {
                ["stage"] = stage.Stage,
                ["status"] = stage.Status,
                ["durationMs"] = stage.DurationMs,
                ["detail"] = stage.Detail,
            });
        }

        return array.ToJsonString();
    }

    /// <summary>
    /// 构造 RFC 7807 ProblemDetails JSON 文本
    /// </summary>
    /// <param name="statusCode">HTTP 状态码</param>
    /// <param name="code">业务错误码</param>
    /// <param name="title">错误标题</param>
    /// <param name="detail">错误详情</param>
    /// <param name="requestId">请求 ID</param>
    /// <param name="refunded">是否已执行退款（可选）</param>
    /// <returns>ProblemDetails JSON 字符串</returns>
    private static string BuildProblemJson(int statusCode, string code, string title, string detail, string requestId, bool? refunded = null)
    {
        var problem = new JsonObject
        {
            ["type"] = $"https://maguire.local/problems/{Uri.EscapeDataString(code.ToLowerInvariant())}",
            ["title"] = title,
            ["status"] = statusCode,
            ["detail"] = detail,
            ["code"] = code,
            ["requestId"] = requestId,
        };
        if (refunded is { } isRefunded)
        {
            problem["refunded"] = isRefunded;
        }

        return problem.ToJsonString();
    }

    /// <summary>
    /// 返回 RFC 7807 ProblemDetails 响应
    /// </summary>
    /// <param name="statusCode">HTTP 状态码</param>
    /// <param name="code">业务错误码</param>
    /// <param name="title">错误标题</param>
    /// <param name="detail">错误详情</param>
    /// <param name="requestId">请求 ID</param>
    /// <returns>HTTP 响应</returns>
    private static IResult ProblemResponse(int statusCode, string code, string title, string detail, string requestId)
        => JsonResponse(statusCode, BuildProblemJson(statusCode, code, title, detail, requestId), "application/problem+json");

    /// <summary>
    /// 返回原始 JSON 文本响应
    /// </summary>
    /// <param name="statusCode">HTTP 状态码</param>
    /// <param name="json">JSON 文本</param>
    /// <param name="contentType">内容类型</param>
    /// <returns>HTTP 响应</returns>
    private static IResult JsonResponse(int statusCode, string json, string contentType = "application/json")
        => Results.Text(json, contentType, Encoding.UTF8, statusCode);

    /// <summary>
    /// 已认证的外部调用方上下文
    /// </summary>
    /// <param name="Key">API 密钥实体</param>
    /// <param name="App">所属应用实体</param>
    /// <param name="Client">所属客户实体</param>
    private sealed record CallerContext(MgApiKey Key, MgApiApplication App, MgApiClient Client);

    /// <summary>
    /// 单次网关执行结果
    /// </summary>
    /// <param name="HttpStatus">HTTP 状态码</param>
    /// <param name="BusinessStatus">业务状态</param>
    /// <param name="PrimaryRunId">关联主运行 ID</param>
    /// <param name="JobState">异步作业状态</param>
    /// <param name="ErrorCode">失败错误码</param>
    /// <param name="ResponseJson">响应 JSON 文本</param>
    /// <param name="FulfillmentStage">履约阶段记录</param>
    /// <param name="ProjectionStage">投影阶段记录</param>
    /// <param name="Failed">是否视为执行失败（触发非失败计费退款）</param>
    private sealed record ExecutionOutcome(
        int HttpStatus,
        string BusinessStatus,
        string? PrimaryRunId,
        string? JobState,
        string? ErrorCode,
        string ResponseJson,
        MgCallStageTiming FulfillmentStage,
        MgCallStageTiming ProjectionStage,
        bool Failed);

    /// <summary>
    /// 配额预扣结果状态
    /// </summary>
    private enum QuotaReserveStatus
    {
        Reserved,
        DailyExhausted,
        MonthlyExhausted,
        DuplicateIdempotencyKey,
    }

    /// <summary>
    /// 记录网关执行未捕获异常日志
    /// </summary>
    /// <param name="logger">日志记录器</param>
    /// <param name="exception">异常对象</param>
    /// <param name="requestId">请求 ID</param>
    /// <param name="endpointCode">服务端点编码</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "Open gateway execution failed for request '{RequestId}' on endpoint '{EndpointCode}'.")]
    private static partial void LogGatewayExecutionFailed(ILogger logger, Exception exception, string requestId, string endpointCode);
}
