namespace Maguire.Platform.Domain.Security;

/// <summary>
/// Built-in Platform RBAC roles governing multi-tenant governance and data access.
/// </summary>
public enum PlatformRole
{
    PlatformAdmin = 0,
    TenantOperator = 1,
    BusinessAnalyst = 2,
}

/// <summary>
/// Granular permissions enforced across all Platform API endpoints and application services.
/// </summary>
public static class PlatformPermission
{
    public const string UsersManage = "users:manage";
    public const string DataSourcesRead = "datasources:read";
    public const string DataSourcesWrite = "datasources:write";
    public const string SpidersRead = "spiders:read";
    public const string SpidersDeploy = "spiders:deploy";
    public const string RunsRead = "runs:read";
    public const string RunsControl = "runs:control";
    public const string TasksReplay = "tasks:replay";
    public const string ResultsRead = "results:read";
    public const string ResultsExport = "results:export";
    public const string AlertsRead = "alerts:read";
    public const string AlertsManage = "alerts:manage";
    public const string AuditRead = "audit:read";
    public const string ClusterObserve = "cluster:observe";

    public static IReadOnlyList<string> All { get; } =
    [
        UsersManage,
        DataSourcesRead,
        DataSourcesWrite,
        SpidersRead,
        SpidersDeploy,
        RunsRead,
        RunsControl,
        TasksReplay,
        ResultsRead,
        ResultsExport,
        AlertsRead,
        AlertsManage,
        AuditRead,
        ClusterObserve,
    ];
}

/// <summary>
/// Authoritative mapping from <see cref="PlatformRole"/> to granted <see cref="PlatformPermission"/> sets.
/// </summary>
public static class PlatformRolePermissions
{
    private static readonly IReadOnlyDictionary<PlatformRole, IReadOnlySet<string>> Matrix =
        new Dictionary<PlatformRole, IReadOnlySet<string>>
        {
            [PlatformRole.PlatformAdmin] = new HashSet<string>(PlatformPermission.All, StringComparer.Ordinal),
            [PlatformRole.TenantOperator] = new HashSet<string>(StringComparer.Ordinal)
            {
                PlatformPermission.DataSourcesRead,
                PlatformPermission.DataSourcesWrite,
                PlatformPermission.SpidersRead,
                PlatformPermission.SpidersDeploy,
                PlatformPermission.RunsRead,
                PlatformPermission.RunsControl,
                PlatformPermission.TasksReplay,
                PlatformPermission.ResultsRead,
                PlatformPermission.ResultsExport,
                PlatformPermission.AlertsRead,
                PlatformPermission.AlertsManage,
                PlatformPermission.AuditRead,
                PlatformPermission.ClusterObserve,
            },
            [PlatformRole.BusinessAnalyst] = new HashSet<string>(StringComparer.Ordinal)
            {
                PlatformPermission.ResultsRead,
                PlatformPermission.ResultsExport,
            },
        };

    public static IReadOnlySet<string> GetPermissions(PlatformRole role) =>
        Matrix.TryGetValue(role, out IReadOnlySet<string>? perms)
            ? perms
            : new HashSet<string>(StringComparer.Ordinal);
}

/// <summary>
/// Authenticated Platform caller identity extracted from verified Bearer tokens.
/// </summary>
public sealed record PlatformPrincipal(
    string UserId,
    string Username,
    PlatformRole Role,
    string TenantId,
    IReadOnlySet<string> Permissions,
    string? DisplayName = null)
{
    public bool IsPlatformAdmin => Role == PlatformRole.PlatformAdmin;

    public bool HasPermission(string permission) => Permissions.Contains(permission);

    public bool CanAccessTenant(string targetTenantId) =>
        IsPlatformAdmin || string.Equals(TenantId, targetTenantId, StringComparison.Ordinal);
}
