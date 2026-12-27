// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.BasicApp.Maguire.Infrastructure;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Primitives;

namespace XiHan.BasicApp.Maguire.Operations.MgSpiders;

/// <summary>
/// 查询目标运行时已安装的爬虫目录
/// </summary>
/// <param name="gateway">运行时网关</param>
[Operation(Id, Stability = Stability.Preview, ReadOnly = true, Expose = Expose.Http, Permission = MaguirePermissions.SpidersRead)]
public sealed class ListMgSpiders(MaguireRuntimeGateway gateway) : IOperation<MgSpidersListRequest, MgSpidersListResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-spiders.list";

    /// <inheritdoc />
    public async ValueTask<Result<MgSpidersListResponse>> HandleAsync(MgSpidersListRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var path = MaguireJsonHelpers.BuildPathWithQuery("/v1/spiders", ("packageId", request.PackageId));
        var response = await gateway.QueryRuntimeAsync(request.RuntimeCode, path, context.CancellationToken, request.TargetTenantId, MaguireOwnership.OwnerOf(context)).ConfigureAwait(false);

        return new MgSpidersListResponse(
            response.RuntimeCode,
            response.Coverage,
            response.HttpStatus,
            response.SampledAtUtc,
            response.Payload,
            response.ErrorMessage);
    }
}

/// <summary>
/// 查询指定爬虫暴露的操作契约列表
/// </summary>
/// <param name="gateway">运行时网关</param>
[Operation(Id, Stability = Stability.Preview, ReadOnly = true, Expose = Expose.Http, Permission = MaguirePermissions.SpidersRead)]
public sealed class GetMgSpiderOperations(MaguireRuntimeGateway gateway) : IOperation<MgSpiderOperationsRequest, MgSpiderOperationsResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "mg-spiders.operations";

    /// <inheritdoc />
    public async ValueTask<Result<MgSpiderOperationsResponse>> HandleAsync(MgSpiderOperationsRequest request, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var spiderId = request.SpiderId.Trim();
        var path = MaguireJsonHelpers.BuildPathWithQuery(
            $"/v1/spiders/{Uri.EscapeDataString(spiderId)}/operations",
            ("version", request.Version));
        var response = await gateway.QueryRuntimeAsync(request.RuntimeCode, path, context.CancellationToken, request.TargetTenantId, MaguireOwnership.OwnerOf(context)).ConfigureAwait(false);

        return new MgSpiderOperationsResponse(
            response.RuntimeCode,
            spiderId,
            response.Coverage,
            response.HttpStatus,
            response.SampledAtUtc,
            response.Payload,
            response.ErrorMessage);
    }
}
