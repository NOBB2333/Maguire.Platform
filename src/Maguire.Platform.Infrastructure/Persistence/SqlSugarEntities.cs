using SqlSugar;

namespace Maguire.Platform.Infrastructure.Persistence;

[SugarTable("platform_user")]
internal sealed class PlatformUserRow
{
    [SugarColumn(IsPrimaryKey = true, Length = 128)]
    public string UserId { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
    public string Username { get; set; } = string.Empty;

    [SugarColumn(Length = 256)]
    public string DisplayName { get; set; } = string.Empty;

    [SugarColumn(Length = 256)]
    public string PasswordHash { get; set; } = string.Empty;

    [SugarColumn(Length = 256)]
    public string PasswordSalt { get; set; } = string.Empty;

    [SugarColumn(Length = 64)]
    public string Role { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
    public string TenantId { get; set; } = string.Empty;

    public bool IsActive { get; set; }

    public DateTime CreatedAtUtc { get; set; }
}

[SugarTable("platform_role")]
internal sealed class PlatformRoleRow
{
    [SugarColumn(IsPrimaryKey = true, Length = 64)]
    public string RoleName { get; set; } = string.Empty;

    [SugarColumn(Length = 512)]
    public string Description { get; set; } = string.Empty;

    [SugarColumn(ColumnDataType = "text")]
    public string PermissionsJson { get; set; } = "[]";

    public DateTime UpdatedAtUtc { get; set; }
}

[SugarTable("platform_datasource")]
internal sealed class PlatformDataSourceRow
{
    [SugarColumn(IsPrimaryKey = true, Length = 128)]
    public string DataSourceId { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
    public string TenantId { get; set; } = string.Empty;

    [SugarColumn(Length = 256)]
    public string Name { get; set; } = string.Empty;

    [SugarColumn(ColumnDataType = "text")]
    public string AllowedDomainsJson { get; set; } = "[]";

    public int MaxConcurrency { get; set; }

    public double MaxRequestsPerSecond { get; set; }

    [SugarColumn(ColumnDataType = "text")]
    public string ProtocolAuthorizationNote { get; set; } = string.Empty;

    public long PolicyRevision { get; set; }

    public bool IsActive { get; set; }

    [SugarColumn(Length = 256, IsNullable = true)]
    public string? SecretRef { get; set; }

    [SugarColumn(ColumnDataType = "text", IsNullable = true)]
    public string? EncryptedSigningSecret { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DateTime UpdatedAtUtc { get; set; }
}

[SugarTable("platform_spider_artifact")]
internal sealed class PlatformSpiderArtifactRow
{
    [SugarColumn(IsPrimaryKey = true, Length = 256)]
    public string ArtifactId { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
    public string TenantId { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
    public string PackageId { get; set; } = string.Empty;

    [SugarColumn(Length = 64)]
    public string Version { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
    public string ContentHash { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
    public string SpiderId { get; set; } = string.Empty;

    [SugarColumn(ColumnDataType = "text")]
    public string SourcePath { get; set; } = string.Empty;

    [SugarColumn(Length = 64)]
    public string LifecycleState { get; set; } = string.Empty;

    public bool IsDefaultActive { get; set; }

    public long Revision { get; set; }

    [SugarColumn(Length = 128)]
    public string RegisteredBy { get; set; } = string.Empty;

    public DateTime CreatedAtUtc { get; set; }

    public DateTime UpdatedAtUtc { get; set; }
}

[SugarTable("platform_run_registry")]
internal sealed class PlatformRunRegistryRow
{
    [SugarColumn(IsPrimaryKey = true, Length = 128)]
    public string RunId { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
    public string TenantId { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
    public string SolutionId { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
    public string SpiderId { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
    public string SpiderVersion { get; set; } = string.Empty;

    [SugarColumn(Length = 128, IsNullable = true)]
    public string? DataSourceId { get; set; }

    [SugarColumn(Length = 64)]
    public string State { get; set; } = string.Empty;

    public bool IsInputSealed { get; set; }

    [SugarColumn(Length = 128)]
    public string CreatedBy { get; set; } = string.Empty;

    public DateTime CreatedAtUtc { get; set; }

    public DateTime UpdatedAtUtc { get; set; }
}

[SugarTable("platform_plan_registry")]
internal sealed class PlatformPlanRegistryRow
{
    [SugarColumn(IsPrimaryKey = true, Length = 128)]
    public string PlanId { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
    public string TenantId { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
    public string SpiderId { get; set; } = string.Empty;

    [SugarColumn(Length = 128, IsNullable = true)]
    public string? DataSourceId { get; set; }

    [SugarColumn(Length = 128, IsNullable = true)]
    public string? TargetOperation { get; set; }

    [SugarColumn(Length = 128)]
    public string CreatedBy { get; set; } = string.Empty;

    public DateTime CreatedAtUtc { get; set; }

    public DateTime UpdatedAtUtc { get; set; }
}

[SugarTable("platform_alert_rule")]
internal sealed class PlatformAlertRuleRow
{
    [SugarColumn(IsPrimaryKey = true, Length = 128)]
    public string RuleId { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
    public string TenantId { get; set; } = string.Empty;

    [SugarColumn(Length = 256)]
    public string Name { get; set; } = string.Empty;

    [SugarColumn(Length = 64)]
    public string MetricKind { get; set; } = string.Empty;

    [SugarColumn(DecimalDigits = 4, Length = 18)]
    public decimal ThresholdValue { get; set; }

    [SugarColumn(Length = 128, IsNullable = true)]
    public string? SpiderId { get; set; }

    public bool IsEnabled { get; set; }

    public DateTime CreatedAtUtc { get; set; }
}

[SugarTable("platform_alert_incident")]
internal sealed class PlatformAlertIncidentRow
{
    [SugarColumn(IsPrimaryKey = true, Length = 128)]
    public string IncidentId { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
    public string RuleId { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
    public string TenantId { get; set; } = string.Empty;

    [SugarColumn(Length = 128, IsNullable = true)]
    public string? RunId { get; set; }

    [SugarColumn(Length = 128, IsNullable = true)]
    public string? TaskId { get; set; }

    [SugarColumn(Length = 32)]
    public string Severity { get; set; } = string.Empty;

    [SugarColumn(ColumnDataType = "text")]
    public string Message { get; set; } = string.Empty;

    [SugarColumn(ColumnDataType = "text")]
    public string PayloadJson { get; set; } = "{}";

    public bool Acknowledged { get; set; }

    public DateTime CreatedAtUtc { get; set; }
}

[SugarTable("platform_audit_log")]
internal sealed class PlatformAuditLogRow
{
    [SugarColumn(IsPrimaryKey = true, Length = 128)]
    public string AuditId { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
    public string TenantId { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
    public string ActorUserId { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
    public string ActorUsername { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
    public string Action { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
    public string ResourceType { get; set; } = string.Empty;

    [SugarColumn(Length = 256)]
    public string ResourceId { get; set; } = string.Empty;

    [SugarColumn(ColumnDataType = "text")]
    public string DetailJson { get; set; } = "{}";

    public bool Succeeded { get; set; }

    public DateTime OccurredAtUtc { get; set; }
}

[SugarTable("platform_webhook_inbox")]
internal sealed class PlatformWebhookInboxRow
{
    [SugarColumn(IsPrimaryKey = true, Length = 256)]
    public string InboxId { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
    public string EventId { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
    public string EventType { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
    public string TenantId { get; set; } = string.Empty;

    public DateTime ReceivedAtUtc { get; set; }
}

[SugarTable("ecommerce_product_snapshot")]
internal sealed class EcommerceProductSnapshotRow
{
    [SugarColumn(IsPrimaryKey = true, Length = 256)]
    public string SnapshotId { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
    public string TenantId { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
    public string Sku { get; set; } = string.Empty;

    [SugarColumn(Length = 512)]
    public string Title { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
    public string Category { get; set; } = string.Empty;

    [SugarColumn(DecimalDigits = 4, Length = 18)]
    public decimal Price { get; set; }

    [SugarColumn(Length = 16)]
    public string Currency { get; set; } = "USD";

    public bool InStock { get; set; }

    [SugarColumn(Length = 128)]
    public string SpecAssetSha256 { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
    public string LastRunId { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
    public string LastEventId { get; set; } = string.Empty;

    public long Revision { get; set; }

    public DateTime CollectedAtUtc { get; set; }

    public DateTime UpdatedAtUtc { get; set; }
}

[SugarTable("ecommerce_price_history")]
internal sealed class EcommercePriceHistoryRow
{
    [SugarColumn(IsPrimaryKey = true, Length = 128)]
    public string HistoryId { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
    public string TenantId { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
    public string Sku { get; set; } = string.Empty;

    [SugarColumn(DecimalDigits = 4, Length = 18, IsNullable = true)]
    public decimal? PreviousPrice { get; set; }

    [SugarColumn(DecimalDigits = 4, Length = 18)]
    public decimal NewPrice { get; set; }

    [SugarColumn(Length = 16)]
    public string Currency { get; set; } = "USD";

    [SugarColumn(Length = 128)]
    public string RunId { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
    public string EventId { get; set; } = string.Empty;

    public DateTime ChangedAtUtc { get; set; }
}
