// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using XiHan.BasicApp.Maguire.Infrastructure;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Primitives;

namespace XiHan.BasicApp.Maguire.Operations.MgResults;

/// <summary>
/// 查询指定运行的已提交采集结果列表
/// </summary>
/// <param name="gateway">运行时网关</param>
[Operation(Id, Stability = Stability.Preview, ReadOnly = true, Expose = Expose.Http, Permission = MaguirePermissions.ResultsRead)]
public sealed class ListMgResults(MaguireRuntimeGateway gateway) : IOperation<MgResultsListRequest, MgResultsListResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-results.list";

    /// <inheritdoc />
    public async ValueTask<Result<MgResultsListResponse>> HandleAsync(MgResultsListRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var runId = request.RunId.Trim();

        // 仅转发运行时 /v1/runs/{id}/results 支持的参数，不再转发不支持的 itemType
        var path = MaguireJsonHelpers.BuildPathWithQuery(
            $"/v1/runs/{Uri.EscapeDataString(runId)}/results",
            ("businessKey", request.BusinessKey),
            ("cursor", request.Cursor),
            ("limit", Math.Clamp(request.Limit, 1, 200).ToString(CultureInfo.InvariantCulture)));
        var resp = await gateway.QueryRuntimeAsync(request.RuntimeCode, path, context.CancellationToken, request.TargetTenantId, MaguireOwnership.OwnerOf(context)).ConfigureAwait(false);

        return new MgResultsListResponse(
            resp.RuntimeCode,
            runId,
            resp.Coverage,
            resp.HttpStatus,
            resp.SampledAtUtc,
            resp.Payload,
            resp.ErrorMessage);
    }
}

/// <summary>
/// 查询指定运行产生的脱敏资产引用列表
/// </summary>
/// <param name="gateway">运行时网关</param>
[Operation(Id, Stability = Stability.Preview, ReadOnly = true, Expose = Expose.Http, Permission = MaguirePermissions.ResultsRead)]
public sealed class ListMgRunAssets(MaguireRuntimeGateway gateway) : IOperation<MgRunAssetsRequest, MgRunAssetsResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-results.assets";

    /// <inheritdoc />
    public async ValueTask<Result<MgRunAssetsResponse>> HandleAsync(MgRunAssetsRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var runId = request.RunId.Trim();

        var path = MaguireJsonHelpers.BuildPathWithQuery(
            $"/v1/runs/{Uri.EscapeDataString(runId)}/assets",
            ("cursor", request.Cursor),
            ("limit", Math.Clamp(request.Limit, 1, 200).ToString(CultureInfo.InvariantCulture)));
        var resp = await gateway.QueryRuntimeAsync(request.RuntimeCode, path, context.CancellationToken, request.TargetTenantId, MaguireOwnership.OwnerOf(context)).ConfigureAwait(false);

        return new MgRunAssetsResponse(
            resp.RuntimeCode,
            runId,
            resp.Coverage,
            resp.HttpStatus,
            resp.SampledAtUtc,
            resp.Payload,
            resp.ErrorMessage);
    }
}
