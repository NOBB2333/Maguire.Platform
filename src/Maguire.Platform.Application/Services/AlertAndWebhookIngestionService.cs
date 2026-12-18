using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Maguire.Platform.Application.Contracts;
using Maguire.Platform.Application.Ports;
using Maguire.Platform.Domain.Entities;
using Maguire.Platform.Domain.Exceptions;
using Maguire.Platform.Domain.Security;

namespace Maguire.Platform.Application.Services;

public sealed partial class AlertAndWebhookIngestionService(
    IPlatformRepository repository,
    IEcommerceResultRepository ecommerceRepository,
    IRuntimeControlGateway runtimeGateway,
    string webhookSecret,
    TimeProvider? timeProvider = null,
    TimeSpan? replayTolerance = null,
    Func<IReadOnlyList<Uri>>? trustedCallbackUrisProvider = null)
{
    private const string PlatformWebhookSigningSecretRef = "platform-webhook-signing";
    private const string PlatformWebhookCallbackPath = "/api/platform/v1/webhooks/maguire";
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private readonly TimeSpan _replayTolerance = replayTolerance ?? TimeSpan.FromMinutes(5);
    private readonly Func<IReadOnlyList<Uri>>? _trustedCallbackUrisProvider = trustedCallbackUrisProvider;

    public async Task<JsonElement> RegisterSubscriptionAsync(
        PlatformPrincipal actor,
        CreatePlatformSubscriptionRequest request,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.AlertsManage);
        string tenantId = PlatformAuthorization.ResolveAuthorizedTenant(actor, request.TenantId);

        if (string.IsNullOrWhiteSpace(request.SubscriptionId) || string.IsNullOrWhiteSpace(request.Destination))
        {
            throw new PlatformValidationException("SubscriptionId and Destination are required.");
        }

        string destination = request.Destination.Trim();
        if (!Uri.TryCreate(destination, UriKind.Absolute, out Uri? destUri) ||
            (destUri.Scheme != Uri.UriSchemeHttp && destUri.Scheme != Uri.UriSchemeHttps))
        {
            throw new PlatformValidationException("Subscription Destination must be an absolute HTTP(S) URI.");
        }

        IReadOnlyList<Uri> trustedUris = _trustedCallbackUrisProvider?.Invoke() ?? [];
        string effectiveSecretRef;
        if (string.IsNullOrWhiteSpace(request.SecretRef))
        {
            if (!IsTrustedPlatformWebhookDestination(destUri, trustedUris))
            {
                throw new PlatformValidationException(
                    "Default or reserved Platform webhook signing secret may only target the configured Platform callback URI.");
            }

            await runtimeGateway.PutTenantSecretAsync(tenantId, PlatformWebhookSigningSecretRef, webhookSecret, ct).ConfigureAwait(false);
            effectiveSecretRef = PlatformWebhookSigningSecretRef;
        }
        else
        {
            string normalizedRef = PlatformAuthorization.ValidateAndNormalizeSecretRef(request.SecretRef);
            if (IsReservedPlatformSecretRef(normalizedRef))
            {
                if (!IsTrustedPlatformWebhookDestination(destUri, trustedUris))
                {
                    throw new PlatformValidationException(
                        "Default or reserved Platform webhook signing secret may only target the configured Platform callback URI.");
                }

                if (!string.Equals(normalizedRef, PlatformWebhookSigningSecretRef, StringComparison.OrdinalIgnoreCase))
                {
                    throw new PlatformValidationException(
                        $"SecretRef '{normalizedRef}' uses a reserved Platform secret prefix.");
                }

                await runtimeGateway.PutTenantSecretAsync(tenantId, PlatformWebhookSigningSecretRef, webhookSecret, ct).ConfigureAwait(false);
                effectiveSecretRef = PlatformWebhookSigningSecretRef;
            }
            else
            {
                effectiveSecretRef = normalizedRef;
            }
        }

        JsonElement created = await runtimeGateway.CreateSubscriptionAsync(
            request.SubscriptionId.Trim(),
            tenantId,
            "Webhook",
            destination,
            effectiveSecretRef,
            request.EventTypeFilter,
            request.IsActive,
            ct).ConfigureAwait(false);

        await PlatformAuthorization.WriteAuditAsync(
            repository,
            actor,
            tenantId,
            action: "subscription.create",
            resourceType: "runtime_subscription",
            resourceId: request.SubscriptionId.Trim(),
            detail: new { Destination = destination, SecretRef = effectiveSecretRef, request.EventTypeFilter, request.IsActive },
            ct: ct).ConfigureAwait(false);

        return created;
    }

    public async Task<AlertRule> CreateAlertRuleAsync(
        PlatformPrincipal actor,
        CreateAlertRuleRequest request,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.AlertsManage);
        string tenantId = PlatformAuthorization.ResolveAuthorizedTenant(actor, request.TenantId);

        if (string.IsNullOrWhiteSpace(request.RuleId) || string.IsNullOrWhiteSpace(request.Name))
        {
            throw new PlatformValidationException("RuleId and Name are required.");
        }

        string ruleId = request.RuleId.Trim();
        AlertRule? existing = await repository.GetAlertRuleAsync(ruleId, ct).ConfigureAwait(false);
        if (existing is not null && !string.Equals(existing.TenantId, tenantId, StringComparison.Ordinal))
        {
            throw new PlatformForbiddenException($"AlertRule '{ruleId}' belongs to another tenant.");
        }

        AlertRule rule = new(
            RuleId: ruleId,
            TenantId: tenantId,
            Name: request.Name.Trim(),
            MetricKind: request.MetricKind,
            ThresholdValue: request.ThresholdValue,
            SpiderId: string.IsNullOrWhiteSpace(request.SpiderId) ? null : request.SpiderId.Trim(),
            IsEnabled: request.IsEnabled,
            CreatedAtUtc: existing?.CreatedAtUtc ?? DateTimeOffset.UtcNow);

        await repository.UpsertAlertRuleAsync(rule, ct).ConfigureAwait(false);
        await PlatformAuthorization.WriteAuditAsync(
            repository,
            actor,
            tenantId,
            action: "alert_rule.create",
            resourceType: "platform_alert_rule",
            resourceId: rule.RuleId,
            detail: new { rule.Name, MetricKind = rule.MetricKind.ToString(), rule.ThresholdValue, rule.SpiderId },
            ct: ct).ConfigureAwait(false);

        return rule;
    }

    public Task<IReadOnlyList<AlertRule>> ListAlertRulesAsync(
        PlatformPrincipal actor,
        string? tenantId = null,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.AlertsRead);
        string? filterTenant = PlatformAuthorization.ResolveAuthorizedTenantFilter(actor, tenantId);
        return repository.ListAlertRulesAsync(filterTenant, ct);
    }

    public Task<IReadOnlyList<AlertIncident>> ListAlertIncidentsAsync(
        PlatformPrincipal actor,
        string? tenantId = null,
        int limit = 100,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.AlertsRead);
        string? filterTenant = PlatformAuthorization.ResolveAuthorizedTenantFilter(actor, tenantId);
        return repository.ListAlertIncidentsAsync(filterTenant, limit, ct);
    }

    public async Task<WebhookIngestionResult> IngestSignedWebhookAsync(
        string? eventIdHeader,
        string? eventTypeHeader,
        string? timestampHeader,
        string? signatureHeader,
        ReadOnlyMemory<byte> bodyUtf8,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(eventIdHeader) ||
            string.IsNullOrWhiteSpace(eventTypeHeader) ||
            string.IsNullOrWhiteSpace(timestampHeader) ||
            string.IsNullOrWhiteSpace(signatureHeader))
        {
            throw new PlatformUnauthorizedException("Missing required X-Maguire-* webhook signature headers.");
        }

        string eventId = eventIdHeader.Trim();
        string eventType = eventTypeHeader.Trim();
        string timestamp = timestampHeader.Trim();

        if (!VerifyHmacSha256Signature(webhookSecret, timestamp, eventId, bodyUtf8.Span, signatureHeader.Trim()))
        {
            throw new PlatformUnauthorizedException("Invalid HMAC-SHA256 webhook signature.");
        }

        DateTimeOffset webhookTimestampUtc = ParseWebhookTimestampOrThrow(timestamp);
        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        if (Math.Abs((nowUtc - webhookTimestampUtc).TotalMilliseconds) > _replayTolerance.TotalMilliseconds)
        {
            throw new PlatformUnauthorizedException("Webhook timestamp is outside the permitted replay window.");
        }

        _ = ecommerceRepository;

        using JsonDocument doc = JsonDocument.Parse(bodyUtf8);
        JsonElement root = doc.RootElement;
        StrictJsonValidator.EnsureNoDuplicatePropertiesCaseInsensitive(root);
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new PlatformValidationException("Webhook payload must be a JSON object.");
        }

        string? payloadTenantId = TryGetString(root, "tenantId")?.Trim();
        if (string.IsNullOrWhiteSpace(payloadTenantId))
        {
            payloadTenantId = null;
        }

        string? eventSpiderId = TryGetString(root, "spiderId")?.Trim();
        if (string.IsNullOrWhiteSpace(eventSpiderId))
        {
            eventSpiderId = null;
        }

        string runId = TryGetString(root, "runId")?.Trim() ?? string.Empty;
        string tenantId;
        if (!string.IsNullOrWhiteSpace(runId))
        {
            ManagedRunBinding? binding = await repository.GetRunBindingAsync(runId, ct).ConfigureAwait(false);
            if (binding is not null)
            {
                if (payloadTenantId is not null && !string.Equals(payloadTenantId, binding.TenantId, StringComparison.Ordinal))
                {
                    throw new PlatformForbiddenException(
                        $"Webhook payload tenantId '{payloadTenantId}' conflicts with Run '{runId}' owner tenant '{binding.TenantId}'.");
                }

                tenantId = binding.TenantId;
                eventSpiderId ??= string.IsNullOrWhiteSpace(binding.SpiderId) ? null : binding.SpiderId.Trim();
            }
            else
            {
                tenantId = payloadTenantId
                    ?? throw new PlatformValidationException("Webhook payload must include a non-empty 'tenantId'.");
            }
        }
        else
        {
            tenantId = payloadTenantId
                ?? throw new PlatformValidationException("Webhook payload must include a non-empty 'tenantId'.");
        }

        bool isProductEvent = string.Equals(eventType, "ecommerce.product.collected", StringComparison.Ordinal);
        string? sku = null;
        string title = string.Empty;
        string category = "general";
        decimal price = 0m;
        string currency = "USD";
        bool inStock = true;
        string specSha256 = string.Empty;
        DateTimeOffset collectedAt = DateTimeOffset.UtcNow;

        if (isProductEvent)
        {
            sku = TryGetString(root, "sku")?.Trim();
            if (string.IsNullOrWhiteSpace(sku))
            {
                throw new PlatformValidationException("ecommerce.product.collected event requires a non-empty 'sku'.");
            }

            decimal? parsedPrice = TryGetStrictNumericDecimal(root, "price");
            if (parsedPrice is null || parsedPrice.Value < 0m)
            {
                throw new PlatformValidationException("ecommerce.product.collected event requires a non-negative numeric 'price'.");
            }
            price = parsedPrice.Value;

            DateTimeOffset? parsedCollectedAt = TryGetDateTimeOffset(root, "collectedAtUtc");
            if (parsedCollectedAt is null)
            {
                throw new PlatformValidationException(
                    "ecommerce.product.collected event requires a valid RFC 3339 / ISO-8601 'collectedAtUtc' with explicit timezone offset ('Z' or '±HH:mm').");
            }
            collectedAt = parsedCollectedAt.Value;

            bool? parsedInStock = TryGetBool(root, "inStock");
            if (parsedInStock is null)
            {
                throw new PlatformValidationException("ecommerce.product.collected event requires a boolean 'inStock'.");
            }
            inStock = parsedInStock.Value;

            string? rawCurrency = TryGetString(root, "currency")?.Trim();
            if (string.IsNullOrWhiteSpace(rawCurrency) || rawCurrency.Length < 2 || rawCurrency.Length > 10)
            {
                throw new PlatformValidationException("ecommerce.product.collected event requires a valid 'currency' (2..10 characters).");
            }
            currency = rawCurrency;

            string? rawTitle = TryGetString(root, "title")?.Trim();
            title = string.IsNullOrWhiteSpace(rawTitle) ? sku : rawTitle;
            string? rawCategory = TryGetString(root, "category")?.Trim();
            category = string.IsNullOrWhiteSpace(rawCategory) ? "general" : rawCategory;
            specSha256 = TryGetString(root, "specSha256")?.Trim() ?? string.Empty;
        }
        else
        {
            sku = TryGetString(root, "sku");
        }

        string inboxId = $"{tenantId}::{eventId}";
        string rawPayloadJson = Encoding.UTF8.GetString(bodyUtf8.Span);
        string? rootTaskId = TryGetString(root, "taskId");

        return await repository.ExecuteWebhookTransactionAsync(async tx =>
        {
            bool accepted = await tx.TryInsertInboxAsync(inboxId, eventId, eventType, tenantId, ct).ConfigureAwait(false);
            if (!accepted)
            {
                return new WebhookIngestionResult(
                    Accepted: true,
                    Deduplicated: true,
                    EventId: eventId,
                    EventType: eventType,
                    Sku: sku,
                    IncidentsCreated: 0);
            }

            int incidentsCreated = 0;

            if (isProductEvent)
            {
                MonotonicProductUpsertOutcome outcome = await tx.UpsertMonotonicProductSnapshotAsync(
                        tenantId,
                        sku!,
                        title,
                        category,
                        price,
                        currency,
                        inStock,
                        specSha256,
                        runId,
                        eventId,
                        collectedAt,
                        ct)
                    .ConfigureAwait(false);

                if (!outcome.IsStaleOutOfOrder &&
                    outcome.PriceChange is { PreviousPrice: > 0m } priceChange &&
                    priceChange.NewPrice < priceChange.PreviousPrice.Value)
                {
                    decimal dropPct = (priceChange.PreviousPrice.Value - priceChange.NewPrice) / priceChange.PreviousPrice.Value * 100m;
                    IReadOnlyList<AlertRule> rules = await tx.ListAlertRulesAsync(tenantId, ct).ConfigureAwait(false);
                    foreach (AlertRule rule in rules.Where(r =>
                                 r.IsEnabled &&
                                 r.MetricKind == AlertMetricKind.PriceDropPercent &&
                                 MatchesSpiderFilter(r, eventSpiderId)))
                    {
                        if (dropPct >= rule.ThresholdValue)
                        {
                            await tx.InsertAlertIncidentAsync(
                                new AlertIncident(
                                    IncidentId: $"inc-{Guid.NewGuid():N}",
                                    RuleId: rule.RuleId,
                                    TenantId: tenantId,
                                    RunId: runId,
                                    TaskId: null,
                                    Severity: "Warning",
                                    Message: $"SKU {outcome.Snapshot.Sku} price dropped {dropPct:F1}% ({priceChange.PreviousPrice.Value} -> {priceChange.NewPrice} {outcome.Snapshot.Currency}).",
                                    PayloadJson: rawPayloadJson,
                                    Acknowledged: false,
                                    CreatedAtUtc: DateTimeOffset.UtcNow),
                                ct).ConfigureAwait(false);
                            incidentsCreated++;
                        }
                    }
                }
            }
            else if (eventType.Contains("dead", StringComparison.OrdinalIgnoreCase) ||
                     eventType.Contains("failed", StringComparison.OrdinalIgnoreCase))
            {
                IReadOnlyList<AlertRule> rules = await tx.ListAlertRulesAsync(tenantId, ct).ConfigureAwait(false);
                foreach (AlertRule rule in rules.Where(r =>
                             r.IsEnabled &&
                             r.MetricKind is AlertMetricKind.FailureCount or AlertMetricKind.DeadTaskCount &&
                             MatchesSpiderFilter(r, eventSpiderId)))
                {
                    await tx.InsertAlertIncidentAsync(
                        new AlertIncident(
                            IncidentId: $"inc-{Guid.NewGuid():N}",
                            RuleId: rule.RuleId,
                            TenantId: tenantId,
                            RunId: string.IsNullOrWhiteSpace(runId) ? null : runId,
                            TaskId: rootTaskId,
                            Severity: "Critical",
                            Message: $"Event '{eventType}' triggered rule '{rule.Name}'.",
                            PayloadJson: rawPayloadJson,
                            Acknowledged: false,
                            CreatedAtUtc: DateTimeOffset.UtcNow),
                        ct).ConfigureAwait(false);
                    incidentsCreated++;
                }
            }

            return new WebhookIngestionResult(
                Accepted: true,
                Deduplicated: false,
                EventId: eventId,
                EventType: eventType,
                Sku: sku,
                IncidentsCreated: incidentsCreated);
        }, ct).ConfigureAwait(false);
    }

    public static bool VerifyHmacSha256Signature(
        string secret,
        string timestampMs,
        string eventId,
        ReadOnlySpan<byte> payloadUtf8,
        string headerSignature)
    {
        const string prefix = "sha256=";
        string hexProvided = headerSignature.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? headerSignature[prefix.Length..]
            : headerSignature;

        byte[] providedBytes;
        try
        {
            providedBytes = Convert.FromHexString(hexProvided);
        }
        catch (FormatException)
        {
            return false;
        }

        byte[] key = Encoding.UTF8.GetBytes(secret);
        byte[] msgPrefix = Encoding.UTF8.GetBytes($"{timestampMs}.{eventId}.");
        using IncrementalHash hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, key);
        hmac.AppendData(msgPrefix);
        hmac.AppendData(payloadUtf8);
        Span<byte> expectedBytes = stackalloc byte[32];
        hmac.GetHashAndReset(expectedBytes);

        return CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes);
    }

    private static DateTimeOffset ParseWebhookTimestampOrThrow(string timestamp)
    {
        if (!long.TryParse(timestamp, NumberStyles.Integer, CultureInfo.InvariantCulture, out long rawTimestamp) ||
            rawTimestamp < 0)
        {
            throw new PlatformUnauthorizedException("Webhook timestamp is outside the permitted replay window.");
        }

        try
        {
            return rawTimestamp >= 100_000_000_000L
                ? DateTimeOffset.FromUnixTimeMilliseconds(rawTimestamp)
                : DateTimeOffset.FromUnixTimeSeconds(rawTimestamp);
        }
        catch (ArgumentOutOfRangeException)
        {
            throw new PlatformUnauthorizedException("Webhook timestamp is outside the permitted replay window.");
        }
    }

    internal static bool IsTrustedPlatformWebhookDestination(Uri candidate, IReadOnlyList<Uri>? trustedCallbackUris)
    {
        if (trustedCallbackUris is null || trustedCallbackUris.Count == 0 || !candidate.IsAbsoluteUri)
        {
            return false;
        }

        if (!string.Equals(candidate.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(candidate.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(candidate.Query) ||
            !string.IsNullOrEmpty(candidate.Fragment) ||
            !string.IsNullOrEmpty(candidate.UserInfo))
        {
            return false;
        }

        string candidatePath = candidate.AbsolutePath.TrimEnd('/');
        if (!string.Equals(candidatePath, PlatformWebhookCallbackPath, StringComparison.Ordinal))
        {
            return false;
        }

        foreach (Uri trusted in trustedCallbackUris)
        {
            if (!trusted.IsAbsoluteUri)
            {
                continue;
            }

            if (!string.Equals(trusted.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(trusted.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (string.Equals(candidate.Scheme, trusted.Scheme, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(candidate.IdnHost, trusted.IdnHost, StringComparison.OrdinalIgnoreCase) &&
                candidate.Port == trusted.Port &&
                string.Equals(candidatePath, trusted.AbsolutePath.TrimEnd('/'), StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsReservedPlatformSecretRef(string secretRef) =>
        string.Equals(secretRef, PlatformWebhookSigningSecretRef, StringComparison.OrdinalIgnoreCase) ||
        secretRef.StartsWith("platform-webhook", StringComparison.OrdinalIgnoreCase) ||
        secretRef.StartsWith("platform:", StringComparison.OrdinalIgnoreCase);

    private static bool MatchesSpiderFilter(AlertRule rule, string? eventSpiderId) =>
        string.IsNullOrWhiteSpace(rule.SpiderId) ||
        (!string.IsNullOrWhiteSpace(eventSpiderId) &&
         string.Equals(rule.SpiderId.Trim(), eventSpiderId, StringComparison.Ordinal));

    private static string? TryGetString(JsonElement obj, string propName)
    {
        if (obj.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty p in obj.EnumerateObject())
            {
                if (string.Equals(p.Name, propName, StringComparison.OrdinalIgnoreCase) &&
                    p.Value.ValueKind == JsonValueKind.String)
                {
                    return p.Value.GetString();
                }
            }
        }

        return null;
    }

    private static decimal? TryGetStrictNumericDecimal(JsonElement obj, string propName)
    {
        if (obj.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty p in obj.EnumerateObject())
            {
                if (string.Equals(p.Name, propName, StringComparison.OrdinalIgnoreCase))
                {
                    if (p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetDecimal(out decimal d))
                    {
                        return d;
                    }

                    return null;
                }
            }
        }

        return null;
    }

    private static bool? TryGetBool(JsonElement obj, string propName)
    {
        if (obj.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty p in obj.EnumerateObject())
            {
                if (string.Equals(p.Name, propName, StringComparison.OrdinalIgnoreCase) &&
                    p.Value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    return p.Value.GetBoolean();
                }
            }
        }

        return null;
    }

    private static DateTimeOffset? TryGetDateTimeOffset(JsonElement obj, string propName)
    {
        string? raw = TryGetString(obj, propName);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        string trimmed = raw.Trim();
        if (!Rfc3339TimestampPattern().IsMatch(trimmed))
        {
            return null;
        }

        if (!DateTimeOffset.TryParse(
                trimmed,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out DateTimeOffset dto))
        {
            return null;
        }

        if (Math.Abs(dto.Offset.TotalMinutes) > 14 * 60)
        {
            return null;
        }

        return dto.ToUniversalTime();
    }

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}[Tt]\d{2}:\d{2}:\d{2}(?:\.\d{1,7})?(?:[Zz]|[+-]\d{2}:\d{2})$", RegexOptions.CultureInvariant)]
    private static partial Regex Rfc3339TimestampPattern();
}
