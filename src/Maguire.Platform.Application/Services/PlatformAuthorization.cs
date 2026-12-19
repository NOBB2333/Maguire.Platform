using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Maguire.Platform.Application.Ports;
using Maguire.Platform.Domain.Entities;
using Maguire.Platform.Domain.Exceptions;
using Maguire.Platform.Domain.Security;

namespace Maguire.Platform.Application.Services;

internal static partial class PlatformAuthorization
{
    public static string ValidateAndNormalizeSecretRef(string secretRef)
    {
        if (string.IsNullOrWhiteSpace(secretRef))
        {
            throw new PlatformValidationException("SecretRef must be a non-empty tenant-scoped identifier.");
        }

        string trimmed = secretRef.Trim();
        if (trimmed.Length > 128 ||
            trimmed.StartsWith("env:", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains("..", StringComparison.Ordinal) ||
            !SecretRefPattern().IsMatch(trimmed))
        {
            throw new PlatformValidationException(
                "SecretRef must be 1..128 characters matching [A-Za-z0-9._:-] and cannot reference environment variables ('env:') or paths.");
        }

        return trimmed;
    }

    public static string BuildDefaultDataSourceSecretRef(string tenantId, string dataSourceId)
    {
        string raw = $"dsref-{SanitizeRefSegment(tenantId)}-{SanitizeRefSegment(dataSourceId)}";
        if (raw.Length > 128)
        {
            raw = raw[..128];
        }

        return ValidateAndNormalizeSecretRef(raw);
    }

    private static string SanitizeRefSegment(string value)
    {
        StringBuilder sb = new(value.Length);
        foreach (char ch in value.Trim())
        {
            sb.Append(char.IsAsciiLetterOrDigit(ch) || ch is '.' or '_' or ':' or '-' ? ch : '-');
        }

        return sb.Length > 0 ? sb.ToString() : "default";
    }

    [GeneratedRegex("^[A-Za-z0-9._:-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex SecretRefPattern();
    public static void EnsurePermission(PlatformPrincipal principal, string permission)
    {
        ArgumentNullException.ThrowIfNull(principal);
        if (!principal.HasPermission(permission))
        {
            throw new PlatformForbiddenException($"Caller '{principal.Username}' lacks required permission '{permission}'.");
        }
    }

    public static string ResolveAuthorizedTenant(PlatformPrincipal principal, string? requestedTenantId)
    {
        ArgumentNullException.ThrowIfNull(principal);
        string target = string.IsNullOrWhiteSpace(requestedTenantId)
            ? principal.TenantId
            : requestedTenantId.Trim();

        if (!principal.CanAccessTenant(target))
        {
            throw new PlatformForbiddenException($"Caller '{principal.Username}' (tenant '{principal.TenantId}') cannot access tenant '{target}'.");
        }

        return target;
    }

    public static string? ResolveAuthorizedTenantFilter(PlatformPrincipal principal, string? requestedTenantId)
    {
        ArgumentNullException.ThrowIfNull(principal);
        if (principal.IsPlatformAdmin)
        {
            return string.IsNullOrWhiteSpace(requestedTenantId) ? null : requestedTenantId.Trim();
        }

        if (!string.IsNullOrWhiteSpace(requestedTenantId) &&
            !string.Equals(requestedTenantId.Trim(), principal.TenantId, StringComparison.Ordinal))
        {
            throw new PlatformForbiddenException(
                $"Caller '{principal.Username}' (tenant '{principal.TenantId}') cannot access tenant '{requestedTenantId.Trim()}'.");
        }

        return principal.TenantId;
    }

    public static async Task WriteAuditAsync(
        IPlatformRepository repository,
        PlatformPrincipal principal,
        string tenantId,
        string action,
        string resourceType,
        string resourceId,
        object detail,
        bool succeeded = true,
        CancellationToken ct = default)
    {
        OperationAuditEntry entry = new(
            AuditId: $"aud-{Guid.NewGuid():N}",
            TenantId: tenantId,
            ActorUserId: principal.UserId,
            ActorUsername: principal.Username,
            Action: action,
            ResourceType: resourceType,
            ResourceId: resourceId,
            DetailJson: JsonSerializer.Serialize(detail),
            Succeeded: succeeded,
            OccurredAtUtc: DateTimeOffset.UtcNow,
            RuntimeId: PlatformRuntimeContext.CurrentRuntimeId);

        await repository.InsertAuditEntryAsync(entry, ct).ConfigureAwait(false);
    }
}

public static class StrictJsonValidator
{
    public static void EnsureNoDuplicatePropertiesCaseInsensitive(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
            {
                HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
                foreach (JsonProperty prop in element.EnumerateObject())
                {
                    if (!seen.Add(prop.Name))
                    {
                        throw new PlatformValidationException(
                            $"Request JSON contains ambiguous duplicate property '{prop.Name}' (case-insensitive).");
                    }

                    EnsureNoDuplicatePropertiesCaseInsensitive(prop.Value);
                }

                break;
            }
            case JsonValueKind.Array:
                foreach (JsonElement item in element.EnumerateArray())
                {
                    EnsureNoDuplicatePropertiesCaseInsensitive(item);
                }

                break;
        }
    }
}
