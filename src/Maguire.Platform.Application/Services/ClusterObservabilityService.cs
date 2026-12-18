using System.Text.Json;
using Maguire.Platform.Application.Contracts;
using Maguire.Platform.Application.Ports;
using Maguire.Platform.Domain.Exceptions;
using Maguire.Platform.Domain.Security;

namespace Maguire.Platform.Application.Services;

public sealed class ClusterObservabilityService(
    IPlatformRepository repository,
    IRuntimeControlGateway runtimeGateway)
{
    public Task<RuntimeMonitoringOverviewDto> GetOverviewAsync(PlatformPrincipal actor, CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.ClusterObserve);
        return runtimeGateway.GetMonitoringOverviewAsync(ct);
    }

    public async Task<JsonElement> DrainWorkerAsync(
        PlatformPrincipal actor,
        string workerId,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.ClusterObserve);
        if (!actor.IsPlatformAdmin)
        {
            throw new PlatformForbiddenException("Only PlatformAdmin may drain cluster workers.");
        }

        JsonElement result = await runtimeGateway.DrainWorkerAsync(workerId, ct).ConfigureAwait(false);

        await PlatformAuthorization.WriteAuditAsync(
            repository,
            actor,
            actor.TenantId,
            action: "worker.drain",
            resourceType: "cluster_worker",
            resourceId: workerId,
            detail: new { workerId },
            ct: ct).ConfigureAwait(false);

        return result;
    }
}
