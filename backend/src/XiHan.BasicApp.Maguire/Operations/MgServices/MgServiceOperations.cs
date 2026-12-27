// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using XiHan.BasicApp.Contracts.Paging;
using XiHan.BasicApp.Maguire.Domain.Entities;
using XiHan.BasicApp.Maguire.Infrastructure;
using XiHan.BasicApp.Runtime.Persistence;
using XiHan.BasicApp.Runtime.Queries;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Persistence.Abstractions.Identifiers;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Persistence.SqlSugar;
using XiHan.Framework.Primitives;

namespace XiHan.BasicApp.Maguire.Operations.MgServices;

/// <summary>
/// 分页查询开放数据服务绑定列表
/// </summary>
/// <param name="unitOfWork">SqlSugar 工作单元</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.ServicesRead)]
public sealed class ListMgServices(SqlSugarUnitOfWork unitOfWork) : IOperation<PageRequest, PageResult<MgServiceBindingResponse>>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-services.list";

    /// <inheritdoc />
    public async ValueTask<Result<PageResult<MgServiceBindingResponse>>> HandleAsync(PageRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var query = (await TenantScopedQuery.ForAsync<MgServiceBinding>(unitOfWork.ConnectionFor(typeof(MgServiceBinding)), context).ConfigureAwait(false)).OwnedByCurrentTenantOrPlatform(context);
        if (!string.IsNullOrWhiteSpace(request.Keyword))
        {
            var keyword = request.Keyword.Trim();
            query = query.Where(s => s.EndpointCode.Contains(keyword) || s.DisplayName.Contains(keyword) || s.SpiderId.Contains(keyword));
        }

        foreach (var filter in request.Filters)
        {
            var value = filter.Value ?? string.Empty;
            var filtered = (filter.Field, filter.Operator) switch
            {
                ("endpointCode", "eq") => Result.Success(query.Where(s => s.EndpointCode == value)),
                ("runtimeCode", "eq") => Result.Success(query.Where(s => s.RuntimeCode == value)),
                ("mode", "eq") => Result.Success(query.Where(s => s.Mode == value)),
                ("isEnabled", "eq") when bool.TryParse(value, out var enabled) => Result.Success(query.Where(s => s.IsEnabled == enabled)),
                _ => Error.Validation(MaguireErrors.QueryUnsupported, MaguireMessages.FilterUnsupported, MessageArguments.Of(("field", filter.Field), ("operator", filter.Operator))),
            };
            if (!filtered.TryGetValue(out query))
            {
                return filtered.Error!;
            }
        }

        query = query.OrderBy(s => s.EndpointCode, OrderByType.Asc).OrderBy(s => s.Version, OrderByType.Desc);
        var total = new RefAsync<int>();
        var rows = await query.ToStablePageAsync(request.Page, total, context.CancellationToken).ConfigureAwait(false);
        return new PageResult<MgServiceBindingResponse>(rows.Select(MgServiceBindingResponse.From).ToList(), total.Value, request.Page);
    }
}

/// <summary>
/// 新建开放数据服务绑定
/// </summary>
/// <param name="repository">服务绑定仓储</param>
/// <param name="unitOfWork">SqlSugar 工作单元</param>
/// <param name="ids">主键生成器</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.ServicesManage)]
public sealed class CreateMgServiceBinding(
    IRepository<MgServiceBinding, Guid> repository,
    SqlSugarUnitOfWork unitOfWork,
    IIdGenerator<Guid> ids) : IOperation<CreateMgServiceBindingRequest, MgServiceBindingResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-services.create";

    private static readonly HashSet<string> _validModes = new(StringComparer.Ordinal)
    {
        "StoredQuery",
        "RealtimeInvoke",
        "AsyncJob",
    };

    /// <inheritdoc />
    public async ValueTask<Result<MgServiceBindingResponse>> HandleAsync(CreateMgServiceBindingRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var mode = request.Mode.Trim();
        if (!IsValidMode(mode))
        {
            return Error.Validation(MaguireErrors.ArgumentInvalid, MaguireMessages.ArgumentInvalid, MessageArguments.Of(("field", "mode")));
        }

        var scopeJson = MaguireJsonHelpers.EnsureValidJson(request.DataScopeJson, "dataScopeJson", JsonValueKind.Object);
        if (!scopeJson.TryGetValue(out var normalizedScope))
        {
            return scopeJson.Error!;
        }

        var projJson = MaguireJsonHelpers.EnsureValidJson(request.FieldProjectionJson, "fieldProjectionJson", JsonValueKind.Array);
        if (!projJson.TryGetValue(out var normalizedProj))
        {
            return projJson.Error!;
        }

        var tplJson = MaguireJsonHelpers.EnsureValidJson(request.InputTemplateJson, "inputTemplateJson", JsonValueKind.Object);
        if (!tplJson.TryGetValue(out var normalizedTpl))
        {
            return tplJson.Error!;
        }

        var endpointCode = request.EndpointCode.Trim();
        var version = request.Version.Trim();
        var exists = await unitOfWork.ConnectionFor(typeof(MgServiceBinding))
            .Queryable<MgServiceBinding>()
            .Where(s => !s.IsDeleted && s.EndpointCode == endpointCode && s.Version == version)
            .AnyAsync(context.CancellationToken)
            .ConfigureAwait(false);
        if (exists)
        {
            return Error.Conflict(MaguireErrors.ServiceBindingTaken, MaguireMessages.ServiceBindingTaken, MessageArguments.Of(("endpoint", endpointCode), ("version", version)));
        }

        var entity = new MgServiceBinding
        {
            Id = ids.NewId(),
            OwnerTenantId = MaguireOwnership.OwnerOf(context),
            EndpointCode = endpointCode,
            Version = version,
            DisplayName = request.DisplayName.Trim(),
            Mode = mode,
            RuntimeCode = request.RuntimeCode.Trim(),
            SpiderId = request.SpiderId.Trim(),
            SpiderVersion = string.IsNullOrWhiteSpace(request.SpiderVersion) ? null : request.SpiderVersion.Trim(),
            OperationName = request.OperationName.Trim(),
            DataSourceCode = string.IsNullOrWhiteSpace(request.DataSourceCode) ? null : request.DataSourceCode.Trim(),
            DataScopeJson = normalizedScope,
            FieldProjectionJson = normalizedProj,
            InputTemplateJson = normalizedTpl,
            TimeoutMs = request.TimeoutMs,
            IsEnabled = request.IsEnabled,
        };

        var added = await repository.AddAsync(entity, context.CancellationToken).ConfigureAwait(false);
        return added.IsFailure ? added.Error! : MgServiceBindingResponse.From(entity);
    }

    /// <summary>
    /// 判断服务执行模式是否合法
    /// </summary>
    /// <param name="mode">执行模式文本</param>
    /// <returns>属于受支持模式返回真</returns>
    internal static bool IsValidMode(string mode) => _validModes.Contains(mode);
}

/// <summary>
/// 更新开放数据服务绑定
/// </summary>
/// <param name="repository">服务绑定仓储</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.ServicesManage)]
public sealed class UpdateMgServiceBinding(IRepository<MgServiceBinding, Guid> repository) : IOperation<UpdateMgServiceBindingRequest, MgServiceBindingResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-services.update";

    /// <inheritdoc />
    public async ValueTask<Result<MgServiceBindingResponse>> HandleAsync(UpdateMgServiceBindingRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var mode = request.Mode.Trim();
        if (!CreateMgServiceBinding.IsValidMode(mode))
        {
            return Error.Validation(MaguireErrors.ArgumentInvalid, MaguireMessages.ArgumentInvalid, MessageArguments.Of(("field", "mode")));
        }

        var scopeJson = MaguireJsonHelpers.EnsureValidJson(request.DataScopeJson, "dataScopeJson", JsonValueKind.Object);
        if (!scopeJson.TryGetValue(out var normalizedScope))
        {
            return scopeJson.Error!;
        }

        var projJson = MaguireJsonHelpers.EnsureValidJson(request.FieldProjectionJson, "fieldProjectionJson", JsonValueKind.Array);
        if (!projJson.TryGetValue(out var normalizedProj))
        {
            return projJson.Error!;
        }

        var tplJson = MaguireJsonHelpers.EnsureValidJson(request.InputTemplateJson, "inputTemplateJson", JsonValueKind.Object);
        if (!tplJson.TryGetValue(out var normalizedTpl))
        {
            return tplJson.Error!;
        }

        var found = await repository.FindAsync(request.Id, context.CancellationToken).ConfigureAwait(false);
        if (!found.TryGetValue(out var entity) || !MaguireOwnership.IsOwnedBy(entity, context))
        {
            return Error.NotFound(MaguireErrors.ServiceBindingNotFound, MaguireMessages.ServiceBindingNotFound, MessageArguments.Of(("id", request.Id.ToString())));
        }

        entity.DisplayName = request.DisplayName.Trim();
        entity.Mode = mode;
        entity.RuntimeCode = request.RuntimeCode.Trim();
        entity.SpiderId = request.SpiderId.Trim();
        entity.SpiderVersion = string.IsNullOrWhiteSpace(request.SpiderVersion) ? null : request.SpiderVersion.Trim();
        entity.OperationName = request.OperationName.Trim();
        entity.DataSourceCode = string.IsNullOrWhiteSpace(request.DataSourceCode) ? null : request.DataSourceCode.Trim();
        entity.DataScopeJson = normalizedScope;
        entity.FieldProjectionJson = normalizedProj;
        entity.InputTemplateJson = normalizedTpl;
        entity.TimeoutMs = request.TimeoutMs;
        entity.IsEnabled = request.IsEnabled;

        var updated = await repository.UpdateAsync(entity, context.CancellationToken).ConfigureAwait(false);
        return updated.IsFailure ? updated.Error! : MgServiceBindingResponse.From(entity);
    }
}

/// <summary>
/// 删除开放数据服务绑定
/// </summary>
/// <param name="repository">服务绑定仓储</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.ServicesManage)]
public sealed class DeleteMgServiceBinding(IRepository<MgServiceBinding, Guid> repository) : IOperation<MgServiceBindingIdRequest, MgServiceBindingDeleteResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-services.delete";

    /// <inheritdoc />
    public async ValueTask<Result<MgServiceBindingDeleteResponse>> HandleAsync(MgServiceBindingIdRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var found = await repository.FindAsync(request.Id, context.CancellationToken).ConfigureAwait(false);
        if (!found.TryGetValue(out var entity) || !MaguireOwnership.IsOwnedBy(entity, context))
        {
            return Error.NotFound(MaguireErrors.ServiceBindingNotFound, MaguireMessages.ServiceBindingNotFound, MessageArguments.Of(("id", request.Id.ToString())));
        }

        var removed = await repository.RemoveAsync(entity, context.CancellationToken).ConfigureAwait(false);
        return removed.IsFailure ? removed.Error! : new MgServiceBindingDeleteResponse(entity.Id, true);
    }
}

/// <summary>
/// 在沙盒中验证并试跑开放数据服务绑定
/// </summary>
/// <remarks>
/// 执行禁用控制平面字段递归拦截，支持干跑与真实调用运行时操作，并落库完整的六阶段调用日志
/// </remarks>
/// <param name="bindings">服务绑定仓储</param>
/// <param name="callLogs">调用日志仓储</param>
/// <param name="gateway">运行时网关</param>
/// <param name="scopes">作用域工厂（用于失败时独立落库审计日志）</param>
/// <param name="ids">主键生成器</param>
/// <param name="clock">时间源</param>
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http, Permission = MaguirePermissions.ServicesManage)]
public sealed class SandboxTryMgService(
    IRepository<MgServiceBinding, Guid> bindings,
    IRepository<MgApiCallLog, Guid> callLogs,
    MaguireRuntimeGateway gateway,
    IServiceScopeFactory scopes,
    IIdGenerator<Guid> ids,
    TimeProvider clock) : IOperation<SandboxTryMgServiceRequest, SandboxTryMgServiceResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-services.sandbox-try";

    /// <inheritdoc />
    public async ValueTask<Result<SandboxTryMgServiceResponse>> HandleAsync(SandboxTryMgServiceRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var ct = context.CancellationToken;
        var startedAt = clock.GetUtcNow();
        var totalWatch = Stopwatch.StartNew();
        var requestId = $"sbx_{Guid.NewGuid():N}";

        var ownerTenantId = MaguireOwnership.OwnerOf(context);
        var found = await bindings.FindAsync(request.ServiceBindingId, ct).ConfigureAwait(false);
        if (!found.TryGetValue(out var binding) || !MaguireOwnership.CanRead(binding, context))
        {
            return Error.NotFound(MaguireErrors.ServiceBindingNotFound, MaguireMessages.ServiceBindingNotFound, MessageArguments.Of(("id", request.ServiceBindingId.ToString())));
        }

        if (!binding.IsEnabled)
        {
            return Error.Denied(MaguireErrors.ServiceDisabled, MaguireMessages.ServiceDisabled, MessageArguments.Of(("endpoint", binding.EndpointCode)));
        }

        var stages = new List<MgCallStageTiming>(6)
        {
            new("auth", "ok", 0, "operator_sandbox"),
            new("quota", "skipped", 0, "sandbox_no_billing"),
        };

        // 第三阶段：递归拦截客户载荷中的控制平面禁用字段
        var validationWatch = Stopwatch.StartNew();
        var validated = MaguireForbiddenFieldsValidator.ValidateJson(request.PayloadJson);
        validationWatch.Stop();
        if (validated.IsFailure)
        {
            stages.Add(new MgCallStageTiming("validation", "failed", validationWatch.ElapsedMilliseconds, validated.Error!.Code));
            stages.Add(new MgCallStageTiming("dispatch", "skipped", 0, "blocked_by_validation"));
            stages.Add(new MgCallStageTiming("fulfillment", "skipped", 0, "blocked_by_validation"));
            stages.Add(new MgCallStageTiming("projection", "skipped", 0, "blocked_by_validation"));
            totalWatch.Stop();

            // 在独立事务中落库被拦截的沙盒调用审计日志
            await RecordRejectedCallAsync(requestId, ownerTenantId, binding, totalWatch.ElapsedMilliseconds, startedAt, clock.GetUtcNow(), stages, validated.Error!.Code, ct).ConfigureAwait(false);
            return validated.Error!;
        }

        stages.Add(new MgCallStageTiming("validation", "ok", validationWatch.ElapsedMilliseconds, "payload_clean"));

        var httpStatus = 200;
        var businessStatus = "dry-run";
        var coverage = MaguireCoverage.Complete;
        string? primaryRunId = null;
        string? errorCode = null;
        string? errorMessage = null;
        JsonElement? resultPayload = null;

        if (request.DryRun)
        {
            stages.Add(new MgCallStageTiming("dispatch", "dry-run", 0, "dry_run"));
            stages.Add(new MgCallStageTiming("fulfillment", "dry-run", 0, "dry_run"));
            stages.Add(new MgCallStageTiming("projection", "dry-run", 0, "dry_run_preview"));
            var preview = new JsonObject
            {
                ["dryRun"] = true,
                ["endpointCode"] = binding.EndpointCode,
                ["version"] = binding.Version,
                ["mode"] = binding.Mode,
                ["runtimeCode"] = binding.RuntimeCode,
                ["spiderId"] = binding.SpiderId,
                ["operationName"] = binding.OperationName,
            };
            resultPayload = JsonElement.Parse(preview.ToJsonString());
        }
        else
        {
            var dispatchWatch = Stopwatch.StartNew();
            var resolved = await gateway.ResolveRuntimeForWriteAsync(binding.RuntimeCode, ct, ownerTenantId).ConfigureAwait(false);
            dispatchWatch.Stop();
            if (!resolved.TryGetValue(out var runtime))
            {
                httpStatus = 503;
                businessStatus = "failed";
                coverage = MaguireCoverage.Unreachable;
                errorCode = resolved.Error?.Code ?? MaguireErrors.RuntimeUnreachable;
                errorMessage = resolved.Error?.Code;
                stages.Add(new MgCallStageTiming("dispatch", "failed", dispatchWatch.ElapsedMilliseconds, errorCode));
                stages.Add(new MgCallStageTiming("fulfillment", "skipped", 0, "runtime_unavailable"));
                stages.Add(new MgCallStageTiming("projection", "skipped", 0, "runtime_unavailable"));
            }
            else
            {
                stages.Add(new MgCallStageTiming("dispatch", "ok", dispatchWatch.ElapsedMilliseconds, runtime.RuntimeCode));
                var invokePath = $"/v1/spiders/{Uri.EscapeDataString(binding.SpiderId)}/operations/{Uri.EscapeDataString(binding.OperationName)}/invoke";
                // 按运行时 InvokeSpiderOperationRequest 精确包装 input 与控制参数
                var inputNode = string.IsNullOrWhiteSpace(request.PayloadJson)
                    ? new JsonObject()
                    : JsonNode.Parse(request.PayloadJson.Trim()) ?? new JsonObject();
                var envelope = new JsonObject
                {
                    ["input"] = inputNode,
                    ["waitTimeoutMs"] = binding.TimeoutMs,
                };
                if (!string.IsNullOrWhiteSpace(binding.SpiderVersion))
                {
                    envelope["spiderVersion"] = binding.SpiderVersion.Trim();
                }

                if (!string.IsNullOrWhiteSpace(binding.DataSourceCode))
                {
                    envelope["sourceId"] = binding.DataSourceCode.Trim();
                }

                if (!string.IsNullOrWhiteSpace(request.TargetTenantId))
                {
                    envelope["tenantId"] = request.TargetTenantId.Trim();
                }

                var invokeResp = await gateway.SendAsync(runtime, HttpMethod.Post, invokePath, envelope.ToJsonString(), ct, null, binding.TimeoutMs).ConfigureAwait(false);
                coverage = invokeResp.Coverage;
                httpStatus = invokeResp.HttpStatus == 0 ? 503 : invokeResp.HttpStatus;
                primaryRunId = MaguireJsonHelpers.ReadString(invokeResp.Payload, "runId", "primaryRunId", "invocationId");
                resultPayload = invokeResp.Payload;

                if (invokeResp.HttpStatus == 202)
                {
                    businessStatus = "Pending";
                    stages.Add(new MgCallStageTiming("fulfillment", "pending", invokeResp.DurationMs, "http_202"));
                    stages.Add(new MgCallStageTiming("projection", "skipped", 0, "invocation_pending"));
                }
                else if (invokeResp.IsSuccess)
                {
                    var invState = MaguireJsonHelpers.ReadString(invokeResp.Payload, "state");
                    var invErrCategory = MaguireJsonHelpers.ReadString(invokeResp.Payload, "errorCategory");
                    var invErrMessage = MaguireJsonHelpers.ReadString(invokeResp.Payload, "errorMessage");
                    var isFailedState = string.Equals(invState, "Dead", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(invState, "Cancelled", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(invState, "Failed", StringComparison.OrdinalIgnoreCase)
                        || !string.IsNullOrWhiteSpace(invErrCategory);
                    var isPendingState = string.Equals(invState, "Ready", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(invState, "Leased", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(invState, "Running", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(invState, "Pending", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(invState, "RetryWait", StringComparison.OrdinalIgnoreCase);

                    if (isFailedState)
                    {
                        businessStatus = string.IsNullOrWhiteSpace(invState) ? "Failed" : invState;
                        errorCode = invErrCategory ?? MaguireErrors.RuntimeRequestFailed;
                        errorMessage = invErrMessage ?? $"Invocation ended in state {businessStatus}";
                        stages.Add(new MgCallStageTiming("fulfillment", "failed", invokeResp.DurationMs, errorCode));
                        stages.Add(new MgCallStageTiming("projection", "skipped", 0, "invocation_failed"));
                    }
                    else if (isPendingState)
                    {
                        businessStatus = "Pending";
                        stages.Add(new MgCallStageTiming("fulfillment", "pending", invokeResp.DurationMs, invState ?? "pending"));
                        stages.Add(new MgCallStageTiming("projection", "skipped", 0, "invocation_pending"));
                    }
                    else
                    {
                        businessStatus = "Succeeded";
                        stages.Add(new MgCallStageTiming("fulfillment", "ok", invokeResp.DurationMs, $"http_{invokeResp.HttpStatus}"));
                        stages.Add(new MgCallStageTiming("projection", "ok", 0, "applied"));
                    }
                }
                else
                {
                    businessStatus = "failed";
                    errorCode = invokeResp.HttpStatus == 0 ? MaguireErrors.RuntimeUnreachable : MaguireErrors.RuntimeRequestFailed;
                    errorMessage = invokeResp.ErrorMessage;
                    stages.Add(new MgCallStageTiming("fulfillment", "failed", invokeResp.DurationMs, invokeResp.ErrorMessage ?? "failed"));
                    stages.Add(new MgCallStageTiming("projection", "skipped", 0, "upstream_failed"));
                }
            }
        }

        totalWatch.Stop();
        var completedAt = clock.GetUtcNow();
        var isAsync = string.Equals(binding.Mode, "AsyncJob", StringComparison.Ordinal);

        var log = new MgApiCallLog
        {
            Id = ids.NewId(),
            OwnerTenantId = ownerTenantId,
            RequestId = requestId,
            KeyPrefix = "sandbox",
            ServiceBindingId = binding.Id,
            EndpointCode = binding.EndpointCode,
            HttpStatus = httpStatus,
            BusinessStatus = businessStatus,
            DurationMs = totalWatch.ElapsedMilliseconds,
            PrimaryRunId = primaryRunId,
            SecondaryRunIdsJson = "[]",
            IsAsyncJob = isAsync,
            JobState = isAsync ? businessStatus : null,
            StageTimingsJson = SerializeStages(stages),
            ErrorCode = errorCode,
            OccurredAtUtc = startedAt,
            CompletedAtUtc = completedAt,
        };

        var saved = await callLogs.AddAsync(log, ct).ConfigureAwait(false);
        if (saved.IsFailure)
        {
            return saved.Error!;
        }

        return new SandboxTryMgServiceResponse(
            requestId,
            binding.EndpointCode,
            binding.Mode,
            request.DryRun,
            httpStatus,
            businessStatus,
            coverage,
            totalWatch.ElapsedMilliseconds,
            primaryRunId,
            stages,
            resultPayload,
            errorMessage);
    }

    /// <summary>
    /// 独立事务落库被校验拦截的沙盒调用审计日志
    /// </summary>
    /// <param name="requestId">请求唯一标识</param>
    /// <param name="ownerTenantId">属主租户 ID</param>
    /// <param name="binding">命中的服务绑定</param>
    /// <param name="durationMs">耗时毫秒</param>
    /// <param name="startedAt">开始时间</param>
    /// <param name="completedAt">结束时间</param>
    /// <param name="stages">六阶段时间轴</param>
    /// <param name="errorCode">拦截错误码</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>异步任务</returns>
    private async Task RecordRejectedCallAsync(
        string requestId,
        string ownerTenantId,
        MgServiceBinding binding,
        long durationMs,
        DateTimeOffset startedAt,
        DateTimeOffset completedAt,
        IReadOnlyList<MgCallStageTiming> stages,
        string errorCode,
        CancellationToken cancellationToken)
    {
        await StoreScope.WriteAsync(scopes, async (services, token) =>
        {
            var repo = services.GetRequiredService<IRepository<MgApiCallLog, Guid>>();
            var idGen = services.GetRequiredService<IIdGenerator<Guid>>();
            var log = new MgApiCallLog
            {
                Id = idGen.NewId(),
                OwnerTenantId = ownerTenantId,
                RequestId = requestId,
                KeyPrefix = "sandbox",
                ServiceBindingId = binding.Id,
                EndpointCode = binding.EndpointCode,
                HttpStatus = 400,
                BusinessStatus = "rejected",
                DurationMs = durationMs,
                SecondaryRunIdsJson = "[]",
                IsAsyncJob = string.Equals(binding.Mode, "AsyncJob", StringComparison.Ordinal),
                StageTimingsJson = SerializeStages(stages),
                ErrorCode = errorCode,
                OccurredAtUtc = startedAt,
                CompletedAtUtc = completedAt,
            };
            return await repo.AddAsync(log, token).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 将六阶段履约时间轴序列化为 JSON 字符串
    /// </summary>
    /// <param name="stages">阶段列表</param>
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
}
