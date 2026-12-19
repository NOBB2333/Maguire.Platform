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

    [SugarColumn(Length = 64)]
    public string RuntimeId { get; set; } = "default";

    [SugarColumn(ColumnDataType = "text")]
    public string SpiderIdsJson { get; set; } = "[]";
}

[SugarTable("platform_run_registry")]
internal sealed class PlatformRunRegistryRow
{
    [SugarColumn(IsPrimaryKey = true, Length = 200)]
    public string BindingKey { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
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

    [SugarColumn(Length = 64)]
    public string RuntimeId { get; set; } = "default";

    [SugarColumn(Length = 64, IsNullable = true)]
    public string? SourceKind { get; set; }

    [SugarColumn(Length = 128, IsNullable = true)]
    public string? PlanId { get; set; }
}

[SugarTable("platform_plan_registry")]
internal sealed class PlatformPlanRegistryRow
{
    [SugarColumn(IsPrimaryKey = true, Length = 200)]
    public string BindingKey { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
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

    [SugarColumn(Length = 64)]
    public string RuntimeId { get; set; } = "default";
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

    [SugarColumn(Length = 64, IsNullable = true)]
    public string? RuntimeId { get; set; }

    public int WindowSeconds { get; set; } = 300;

    public bool DistinctTargetsOnly { get; set; } = true;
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

    [SugarColumn(Length = 64)]
    public string RuntimeId { get; set; } = "default";

    [SugarColumn(Length = 256)]
    public string TargetKey { get; set; } = string.Empty;

    [SugarColumn(Length = 32)]
    public string Status { get; set; } = "Open";

    public int OccurrenceCount { get; set; } = 1;

    public DateTime FirstOccurredAtUtc { get; set; }

    public DateTime LastOccurredAtUtc { get; set; }

    [SugarColumn(Length = 128, IsNullable = true)]
    public string? AcknowledgedBy { get; set; }

    [SugarColumn(IsNullable = true)]
    public DateTime? AcknowledgedAtUtc { get; set; }

    [SugarColumn(IsNullable = true)]
    public DateTime? ResolvedAtUtc { get; set; }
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

    [SugarColumn(Length = 64)]
    public string RuntimeId { get; set; } = "default";
}

[SugarTable("platform_runtime_connection")]
internal sealed class PlatformRuntimeConnectionRow
{
    [SugarColumn(IsPrimaryKey = true, Length = 64)]
    public string RuntimeId { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
    public string Name { get; set; } = string.Empty;

    [SugarColumn(Length = 512)]
    public string BaseUrl { get; set; } = string.Empty;

    [SugarColumn(Length = 32)]
    public string AuthKind { get; set; } = "ApiKey";

    [SugarColumn(ColumnDataType = "text", IsNullable = true)]
    public string? EncryptedCredential { get; set; }

    [SugarColumn(Length = 256, IsNullable = true)]
    public string? CredentialRef { get; set; }

    public bool IsEnabled { get; set; } = true;

    public bool IsDefault { get; set; }

    [SugarColumn(IsNullable = true)]
    public DateTime? LastTestedAtUtc { get; set; }

    [SugarColumn(Length = 32, IsNullable = true)]
    public string? LastHealthState { get; set; }

    [SugarColumn(ColumnDataType = "text", IsNullable = true)]
    public string? CachedCapabilitiesJson { get; set; }

    public DateTime UpdatedAtUtc { get; set; }
}

[SugarTable("platform_metric_bucket")]
internal sealed class PlatformMetricBucketRow
{
    [SugarColumn(IsPrimaryKey = true, Length = 512)]
    public string BucketId { get; set; } = string.Empty;

    [SugarColumn(Length = 64)]
    public string RuntimeId { get; set; } = "default";

    [SugarColumn(Length = 128)]
    public string TenantId { get; set; } = "*";

    [SugarColumn(Length = 128)]
    public string MetricName { get; set; } = string.Empty;

    [SugarColumn(Length = 256)]
    public string DimensionKey { get; set; } = string.Empty;

    public DateTime BucketStartUtc { get; set; }

    public int SampleCount { get; set; }

    public double LastValue { get; set; }

    public double MinValue { get; set; }

    public double MaxValue { get; set; }

    [SugarColumn(IsNullable = true)]
    public double? DeltaValue { get; set; }
}

[SugarTable("platform_alert_window_event")]
internal sealed class PlatformAlertWindowEventRow
{
    [SugarColumn(IsPrimaryKey = true, Length = 512)]
    public string EventKey { get; set; } = string.Empty;

    [SugarColumn(Length = 64)]
    public string RuntimeId { get; set; } = "default";

    [SugarColumn(Length = 128)]
    public string TenantId { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
    public string RuleId { get; set; } = string.Empty;

    [SugarColumn(Length = 256)]
    public string GroupKey { get; set; } = string.Empty;

    [SugarColumn(Length = 256)]
    public string DistinctEntityId { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
    public string EventId { get; set; } = string.Empty;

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

[SugarTable("platform_api_client")]
internal sealed class PlatformApiClientRow
{
    [SugarColumn(IsPrimaryKey = true, Length = 128)]
    public string ClientId { get; set; } = string.Empty;

    [SugarColumn(Length = 256)]
    public string Name { get; set; } = string.Empty;

    [SugarColumn(Length = 256, IsNullable = true)]
    public string? ContactEmail { get; set; }

    [SugarColumn(Length = 128, IsNullable = true)]
    public string? TenantId { get; set; }

    public bool IsActive { get; set; } = true;

    [SugarColumn(ColumnDataType = "text", IsNullable = true)]
    public string? Notes { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DateTime UpdatedAtUtc { get; set; }
}

[SugarTable("platform_api_app")]
internal sealed class PlatformApiAppRow
{
    [SugarColumn(IsPrimaryKey = true, Length = 128)]
    public string AppId { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
    public string ClientId { get; set; } = string.Empty;

    [SugarColumn(Length = 256)]
    public string Name { get; set; } = string.Empty;

    [SugarColumn(ColumnDataType = "text", IsNullable = true)]
    public string? Description { get; set; }

    [SugarColumn(Length = 128)]
    public string TenantId { get; set; } = string.Empty;

    [SugarColumn(Length = 64)]
    public string RuntimeId { get; set; } = "default";

    public bool IsActive { get; set; } = true;

    public DateTime CreatedAtUtc { get; set; }

    public DateTime UpdatedAtUtc { get; set; }
}

[SugarTable("platform_api_key")]
internal sealed class PlatformApiKeyRow
{
    [SugarColumn(IsPrimaryKey = true, Length = 128)]
    public string KeyId { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
    public string AppId { get; set; } = string.Empty;

    [SugarColumn(Length = 256)]
    public string Label { get; set; } = string.Empty;

    [SugarColumn(Length = 64)]
    public string KeyPrefix { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
    public string SecretSha256 { get; set; } = string.Empty;

    [SugarColumn(Length = 32)]
    public string Status { get; set; } = "Active";

    public DateTime CreatedAtUtc { get; set; }

    [SugarColumn(IsNullable = true)]
    public DateTime? ExpiresAtUtc { get; set; }

    [SugarColumn(IsNullable = true)]
    public DateTime? RevokedAtUtc { get; set; }

    [SugarColumn(IsNullable = true)]
    public DateTime? LastUsedAtUtc { get; set; }
}

[SugarTable("platform_api_grant")]
internal sealed class PlatformApiGrantRow
{
    [SugarColumn(IsPrimaryKey = true, Length = 256)]
    public string GrantKey { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
    public string AppId { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
    public string EndpointId { get; set; } = string.Empty;

    [SugarColumn(Length = 32)]
    public string Version { get; set; } = "v1";

    public bool Enabled { get; set; }

    [SugarColumn(IsNullable = true)]
    public int? RateLimitPerMinute { get; set; }

    [SugarColumn(IsNullable = true)]
    public int? DailyQuota { get; set; }

    [SugarColumn(IsNullable = true)]
    public int? MonthlyQuota { get; set; }

    [SugarColumn(ColumnDataType = "text")]
    public string AllowedTenantsJson { get; set; } = "[]";

    [SugarColumn(Length = 64)]
    public string TimeZoneId { get; set; } = "UTC";

    public bool BillOnFailure { get; set; }

    public DateTime UpdatedAtUtc { get; set; }
}

[SugarTable("platform_api_quota_usage")]
internal sealed class PlatformApiQuotaUsageRow
{
    [SugarColumn(IsPrimaryKey = true, Length = 384)]
    public string UsageKey { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
    public string AppId { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
    public string EndpointId { get; set; } = string.Empty;

    [SugarColumn(Length = 16)]
    public string PeriodKind { get; set; } = "Day";

    [SugarColumn(Length = 32)]
    public string PeriodBucket { get; set; } = string.Empty;

    public long UsedCount { get; set; }

    public DateTime UpdatedAtUtc { get; set; }
}

[SugarTable("platform_api_idempotency")]
internal sealed class PlatformApiIdempotencyRow
{
    [SugarColumn(IsPrimaryKey = true, Length = 512)]
    public string IdemKey { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
    public string AppId { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
    public string EndpointId { get; set; } = string.Empty;

    [SugarColumn(Length = 256)]
    public string IdempotencyKey { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
    public string RequestSha256 { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
    public string RequestId { get; set; } = string.Empty;

    public int HttpStatus { get; set; }

    [SugarColumn(ColumnDataType = "text")]
    public string ResponseJson { get; set; } = "{}";

    public DateTime CreatedAtUtc { get; set; }
}

[SugarTable("platform_api_call_log")]
internal sealed class PlatformApiCallLogRow
{
    [SugarColumn(IsPrimaryKey = true, Length = 128)]
    public string CallLogId { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
    public string RequestId { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
    public string ClientId { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
    public string AppId { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
    public string KeyId { get; set; } = string.Empty;

    [SugarColumn(Length = 64)]
    public string RuntimeId { get; set; } = "default";

    [SugarColumn(Length = 128)]
    public string TenantId { get; set; } = string.Empty;

    [SugarColumn(Length = 128)]
    public string EndpointId { get; set; } = string.Empty;

    [SugarColumn(Length = 32)]
    public string EndpointVersion { get; set; } = "v1";

    public int HttpStatus { get; set; }

    [SugarColumn(Length = 64)]
    public string BusinessStatus { get; set; } = string.Empty;

    public int DurationMs { get; set; }

    public DateTime OccurredAtUtc { get; set; }

    [SugarColumn(Length = 128, IsNullable = true)]
    public string? RunId { get; set; }

    [SugarColumn(ColumnDataType = "text", IsNullable = true)]
    public string? SecondaryRunIdsJson { get; set; }

    [SugarColumn(Length = 128, IsNullable = true)]
    public string? InvocationId { get; set; }

    public bool IsAcceptedAsync { get; set; }

    [SugarColumn(IsNullable = true)]
    public DateTime? CompletedAtUtc { get; set; }
}

[SugarTable("platform_monitoring_settings")]
internal sealed class PlatformMonitoringSettingsRow
{
    [SugarColumn(IsPrimaryKey = true, Length = 64)]
    public string SettingsKey { get; set; } = "global";

    public bool MetricSamplingEnabled { get; set; } = true;

    public int SamplingIntervalSeconds { get; set; } = 60;

    public int MetricRetentionDays { get; set; } = 14;

    public int ShortCacheTtlSeconds { get; set; } = 5;

    public DateTime UpdatedAtUtc { get; set; }
}
