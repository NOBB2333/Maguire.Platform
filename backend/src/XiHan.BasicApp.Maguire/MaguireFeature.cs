// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using XiHan.BasicApp.Contracts;
using XiHan.BasicApp.Contracts.Pages;
using XiHan.BasicApp.Contracts.Security;
using XiHan.BasicApp.Maguire.Infrastructure;
using XiHan.BasicApp.Maguire.Jobs;
using XiHan.BasicApp.Runtime;
using XiHan.BasicApp.Runtime.Http;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Localization.Abstractions;
using XiHan.Framework.Persistence.Abstractions;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;
using XiHan.Framework.Scheduling.Abstractions;
using XiHan.Framework.Scheduling.Abstractions.Jobs;
using XiHan.Framework.Security.Abstractions;

[assembly: AppPackage("Maguire", AppPackageRanks.Module)]

namespace XiHan.BasicApp.Maguire;

/// <summary>
/// Maguire 采集控制平面模块（Tier 3，可选）
/// </summary>
/// <remarks>
/// 宿主按 <c>BasicApp:Modules:Maguire:Enabled</c> 决定是否装配；登记 14 张控制平面表、84 个操作、28 个权限码、16 个页面与分钟级指标采样作业
/// </remarks>
public sealed class MaguireFeature : IFeature
{
    /// <inheritdoc />
    public Manifest Manifest { get; } = new()
    {
        Id = AppInfo.ManifestIdPrefix + "maguire",
        Package = "XiHan.BasicApp.Maguire",
        Version = AppInfo.Version,
        Primitives = 1,
        Stability = Stability.Preview,
        Kind = ManifestKind.Capability,
        Provides = [new CapabilityDeclaration(MaguireCapabilities.ControlPlane, MaguireCapabilities.Version)],
        Requires =
        [
            new CapabilityRequirement(KernelCapabilities.Hosting, KernelCapabilities.Version),
            new CapabilityRequirement(PersistenceCapabilities.Relational, PersistenceCapabilities.Version),
            new CapabilityRequirement(SecurityCapabilities.Authorization, SecurityCapabilities.Version),
            new CapabilityRequirement(SchedulingCapabilities.Jobs, SchedulingCapabilities.Version),
            new CapabilityRequirement(RuntimeCapabilities.Runtime, RuntimeCapabilities.Version),
        ],
        Contributes = new Contributions
        {
            Permissions = MaguirePermissions.All.Select(static p => p.Code).ToList(),
        },
        Entry = typeof(MaguireFeature).FullName,
    };

    /// <inheritdoc />
    public void Configure(FeatureContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var options = MaguireOptions.FromConfiguration(context.Configuration);

        context.Services.AddMessageCatalog(MaguireMessages.Catalog);
        context.Services.AddGeneratedRepositories();
        context.Services.AddSingleton(options);
        context.Services.AddSingleton<MaguireCredentialProtector>();
        context.Services.AddHttpClient(MaguireRuntimeGateway.HttpClientName).AddOutboundCallLog();
        context.Services.AddScoped<MaguireRuntimeGateway>();

        context.Services.AddPermissionCatalog("maguire", MaguirePermissions.All);
        context.Services.AddPageCatalog("maguire", MaguirePages.All);
        foreach (var permission in MaguirePermissions.All)
        {
            context.AddPermission(permission.ToDefinition());
        }

        context.Services.AddJob<MaguireMetricSamplerJob>(new JobName(MaguireMetricSamplerJob.Name), options.SamplerSchedule);
        context.Services.AddJob<MaguireAlertEvaluatorJob>(new JobName(MaguireAlertEvaluatorJob.Name), options.AlertEvaluatorSchedule);
        context.AddGeneratedOperations();
    }
}
