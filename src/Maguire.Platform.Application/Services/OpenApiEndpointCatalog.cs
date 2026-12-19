using System.Text.Json;
using Maguire.Platform.Application.Contracts;
using Maguire.Platform.Domain.Entities;

namespace Maguire.Platform.Application.Services;

/// <summary>
/// Authoritative code-registered catalog of customer-facing Open Data API endpoints.
/// Customer grants reference stable <c>(endpointId, version)</c> pairs — never raw Spider permissions.
/// </summary>
public static class OpenApiEndpointCatalog
{
    public const string CatalogItemsEndpointId = "data.catalog.items";
    public const string RealtimeExtractEndpointId = "data.realtime.extract";
    public const string AsyncJobsEndpointId = "data.jobs.collect";
    public const string VersionV1 = "v1";

    private static readonly IReadOnlyList<ApiEndpointDescriptor> Catalog =
    [
        new(
            EndpointId: CatalogItemsEndpointId,
            Version: VersionV1,
            HttpMethod: "GET",
            RouteTemplate: "/api/data/v1/catalog/items",
            Summary: "Query stored generic dataset items scoped strictly to the caller app's server-bound tenant without launching any Spider Run.",
            Mode: "StoredQuery",
            LinkedSpiderIds: [],
            RequiresIdempotencyKey: false,
            DefaultDailyQuota: 5000,
            DefaultMonthlyQuota: 100000,
            DefaultRateLimitPerMinute: 120),
        new(
            EndpointId: RealtimeExtractEndpointId,
            Version: VersionV1,
            HttpMethod: "POST",
            RouteTemplate: "/api/data/v1/realtime/extract",
            Summary: "Server-controlled realtime business endpoint that orchestrates 1 or 2 configured Spiders in a single customer request billed as strictly 1 API call.",
            Mode: "RealtimeInvoke",
            LinkedSpiderIds: [],
            RequiresIdempotencyKey: false,
            DefaultDailyQuota: 1000,
            DefaultMonthlyQuota: 25000,
            DefaultRateLimitPerMinute: 60),
        new(
            EndpointId: AsyncJobsEndpointId,
            Version: VersionV1,
            HttpMethod: "POST",
            RouteTemplate: "/api/data/v1/jobs",
            Summary: "Submit an asynchronous collection job under server-controlled tenant/datasource rules; returns 202 Accepted with an app-scoped requestId.",
            Mode: "AsyncRun",
            LinkedSpiderIds: [],
            RequiresIdempotencyKey: false,
            DefaultDailyQuota: 500,
            DefaultMonthlyQuota: 10000,
            DefaultRateLimitPerMinute: 30),
    ];

    public static IReadOnlyList<ApiEndpointDescriptor> All => Catalog;

    public static IReadOnlyList<OpenApiEndpointDto> ListDtos() =>
        Catalog.Select(static e => new OpenApiEndpointDto(
            e.EndpointId,
            e.Version,
            e.HttpMethod,
            e.RouteTemplate,
            e.Summary,
            e.Mode,
            e.LinkedSpiderIds,
            e.RequiresIdempotencyKey,
            e.DefaultDailyQuota,
            e.DefaultMonthlyQuota,
            e.DefaultRateLimitPerMinute)).ToArray();

    public static ApiEndpointDescriptor? Find(string endpointId, string version) =>
        Catalog.FirstOrDefault(e =>
            string.Equals(e.EndpointId, endpointId, StringComparison.Ordinal) &&
            string.Equals(e.Version, version, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Builds a customer-isolated OpenAPI 3.1.0 document containing strictly <c>/api/data/v1/*</c> operations.
    /// Admin management paths (<c>/api/platform/v1/*</c>) and real API keys are structurally excluded.
    /// </summary>
    public static string BuildCustomerOpenApiJson(
        IReadOnlyCollection<ApiGrant>? appGrants,
        string? appLabel = null)
    {
        HashSet<string>? allowedIds = null;
        if (appGrants is not null)
        {
            allowedIds = appGrants
                .Where(static g => g.Enabled)
                .Select(static g => $"{g.EndpointId}::{g.Version}")
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }

        Dictionary<string, object> paths = new(StringComparer.Ordinal);
        bool includeJobs = false;

        foreach (ApiEndpointDescriptor ep in Catalog)
        {
            if (allowedIds is not null && !allowedIds.Contains($"{ep.EndpointId}::{ep.Version}"))
            {
                continue;
            }

            if (string.Equals(ep.EndpointId, CatalogItemsEndpointId, StringComparison.Ordinal))
            {
                paths["/api/data/v1/catalog/items"] = new Dictionary<string, object>
                {
                    ["get"] = new Dictionary<string, object>
                    {
                        ["operationId"] = "queryCatalogItems",
                        ["summary"] = ep.Summary,
                        ["tags"] = new[] { "Stored Query" },
                        ["security"] = new object[]
                        {
                            new Dictionary<string, object> { ["CustomerApiKey"] = Array.Empty<string>() },
                            new Dictionary<string, object> { ["BearerCustomerKey"] = Array.Empty<string>() },
                        },
                        ["parameters"] = new object[]
                        {
                            new Dictionary<string, object>
                            {
                                ["name"] = "limit",
                                ["in"] = "query",
                                ["required"] = false,
                                ["schema"] = new Dictionary<string, object> { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 100, ["default"] = 50 },
                            },
                            new Dictionary<string, object>
                            {
                                ["name"] = "spiderId",
                                ["in"] = "query",
                                ["required"] = false,
                                ["schema"] = new Dictionary<string, object> { ["type"] = "string" },
                            },
                        },
                        ["responses"] = StandardResponses("200", "Stored catalog query result."),
                    },
                };
            }
            else if (string.Equals(ep.EndpointId, RealtimeExtractEndpointId, StringComparison.Ordinal))
            {
                paths["/api/data/v1/realtime/extract"] = new Dictionary<string, object>
                {
                    ["post"] = new Dictionary<string, object>
                    {
                        ["operationId"] = "realtimeExtract",
                        ["summary"] = ep.Summary,
                        ["tags"] = new[] { "Realtime Invoke" },
                        ["security"] = new object[]
                        {
                            new Dictionary<string, object> { ["CustomerApiKey"] = Array.Empty<string>() },
                            new Dictionary<string, object> { ["BearerCustomerKey"] = Array.Empty<string>() },
                        },
                        ["parameters"] = new object[]
                        {
                            new Dictionary<string, object>
                            {
                                ["name"] = "Idempotency-Key",
                                ["in"] = "header",
                                ["required"] = false,
                                ["description"] = "Optional idempotency key. Replays return cached results and charge quota once.",
                                ["schema"] = new Dictionary<string, object> { ["type"] = "string", ["maxLength"] = 128 },
                            },
                        },
                        ["requestBody"] = new Dictionary<string, object>
                        {
                            ["required"] = true,
                            ["content"] = new Dictionary<string, object>
                            {
                                ["application/json"] = new Dictionary<string, object>
                                {
                                    ["schema"] = new Dictionary<string, object>
                                    {
                                        ["type"] = "object",
                                        ["required"] = new[] { "query" },
                                        ["additionalProperties"] = false,
                                        ["properties"] = new Dictionary<string, object>
                                        {
                                            ["query"] = new Dictionary<string, object> { ["type"] = "string", ["minLength"] = 1 },
                                            ["includeEnrichment"] = new Dictionary<string, object> { ["type"] = "boolean", ["default"] = true },
                                            ["category"] = new Dictionary<string, object> { ["type"] = "string" },
                                            ["maxItems"] = new Dictionary<string, object> { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 50 },
                                        },
                                    },
                                },
                            },
                        },
                        ["responses"] = StandardResponses("200", "Combined realtime extraction response (billed as 1 API call)."),
                    },
                };
            }
            else if (string.Equals(ep.EndpointId, AsyncJobsEndpointId, StringComparison.Ordinal))
            {
                includeJobs = true;
                paths["/api/data/v1/jobs"] = new Dictionary<string, object>
                {
                    ["post"] = new Dictionary<string, object>
                    {
                        ["operationId"] = "submitCollectionJob",
                        ["summary"] = ep.Summary,
                        ["tags"] = new[] { "Async Jobs" },
                        ["security"] = new object[]
                        {
                            new Dictionary<string, object> { ["CustomerApiKey"] = Array.Empty<string>() },
                            new Dictionary<string, object> { ["BearerCustomerKey"] = Array.Empty<string>() },
                        },
                        ["parameters"] = new object[]
                        {
                            new Dictionary<string, object>
                            {
                                ["name"] = "Idempotency-Key",
                                ["in"] = "header",
                                ["required"] = false,
                                ["schema"] = new Dictionary<string, object> { ["type"] = "string", ["maxLength"] = 128 },
                            },
                        },
                        ["requestBody"] = new Dictionary<string, object>
                        {
                            ["required"] = false,
                            ["content"] = new Dictionary<string, object>
                            {
                                ["application/json"] = new Dictionary<string, object>
                                {
                                    ["schema"] = new Dictionary<string, object>
                                    {
                                        ["type"] = "object",
                                        ["additionalProperties"] = false,
                                        ["properties"] = new Dictionary<string, object>
                                        {
                                            ["dataset"] = new Dictionary<string, object> { ["type"] = "string" },
                                            ["operation"] = new Dictionary<string, object> { ["type"] = "string" },
                                            ["referenceCode"] = new Dictionary<string, object> { ["type"] = "string" },
                                            ["parameters"] = new Dictionary<string, object> { ["type"] = "object" },
                                        },
                                    },
                                },
                            },
                        },
                        ["responses"] = StandardResponses("202", "Job accepted; poll status using the returned requestId."),
                    },
                };
            }
        }

        if (includeJobs)
        {
            paths["/api/data/v1/jobs/{requestId}"] = new Dictionary<string, object>
            {
                ["get"] = new Dictionary<string, object>
                {
                    ["operationId"] = "getCollectionJobStatus",
                    ["summary"] = "Check the status, progress, results, and asset references of an async job belonging to the caller app.",
                    ["tags"] = new[] { "Async Jobs" },
                    ["security"] = new object[]
                    {
                        new Dictionary<string, object> { ["CustomerApiKey"] = Array.Empty<string>() },
                        new Dictionary<string, object> { ["BearerCustomerKey"] = Array.Empty<string>() },
                    },
                    ["parameters"] = new object[]
                    {
                        new Dictionary<string, object>
                        {
                            ["name"] = "requestId",
                            ["in"] = "path",
                            ["required"] = true,
                            ["schema"] = new Dictionary<string, object> { ["type"] = "string" },
                        },
                    },
                    ["responses"] = StandardResponses("200", "Current status and outputs for the app-owned job."),
                },
            };

            paths["/api/data/v1/jobs/{requestId}/assets/{referenceId}/content"] = new Dictionary<string, object>
            {
                ["get"] = new Dictionary<string, object>
                {
                    ["operationId"] = "downloadCollectionJobAsset",
                    ["summary"] = "Download an attachment asset produced by an async job belonging to the caller app.",
                    ["tags"] = new[] { "Async Jobs" },
                    ["security"] = new object[]
                    {
                        new Dictionary<string, object> { ["CustomerApiKey"] = Array.Empty<string>() },
                        new Dictionary<string, object> { ["BearerCustomerKey"] = Array.Empty<string>() },
                    },
                    ["parameters"] = new object[]
                    {
                        new Dictionary<string, object>
                        {
                            ["name"] = "requestId",
                            ["in"] = "path",
                            ["required"] = true,
                            ["schema"] = new Dictionary<string, object> { ["type"] = "string" },
                        },
                        new Dictionary<string, object>
                        {
                            ["name"] = "referenceId",
                            ["in"] = "path",
                            ["required"] = true,
                            ["schema"] = new Dictionary<string, object> { ["type"] = "integer", ["format"] = "int64" },
                        },
                    },
                    ["responses"] = StandardResponses("200", "Streamed asset content."),
                },
            };
        }

        Dictionary<string, object> doc = new()
        {
            ["openapi"] = "3.1.0",
            ["info"] = new Dictionary<string, object>
            {
                ["title"] = string.IsNullOrWhiteSpace(appLabel)
                    ? "Maguire Customer Open Data API (v1)"
                    : $"Maguire Customer Open Data API (v1) — {appLabel}",
                ["version"] = "1.0.0",
                ["description"] = "Customer-scoped business API endpoints. Authenticate using the X-Maguire-Data-Key header or Authorization: Bearer <customer-key> issued once in the Platform console. Management routes are strictly excluded.",
            },
            ["paths"] = paths,
            ["components"] = new Dictionary<string, object>
            {
                ["securitySchemes"] = new Dictionary<string, object>
                {
                    ["CustomerApiKey"] = new Dictionary<string, object>
                    {
                        ["type"] = "apiKey",
                        ["in"] = "header",
                        ["name"] = "X-Maguire-Data-Key",
                        ["description"] = "Provide your customer key issued once in the Platform console.",
                    },
                    ["BearerCustomerKey"] = new Dictionary<string, object>
                    {
                        ["type"] = "http",
                        ["scheme"] = "bearer",
                        ["description"] = "Alternative Bearer header accepting your customer key.",
                    },
                },
            },
        };

        return JsonSerializer.Serialize(doc, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });
    }

    private static Dictionary<string, object> StandardResponses(string successStatus, string successDescription) =>
        new(StringComparer.Ordinal)
        {
            [successStatus] = new Dictionary<string, object> { ["description"] = successDescription },
            ["400"] = new Dictionary<string, object> { ["description"] = "Invalid request parameters or forbidden field override." },
            ["401"] = new Dictionary<string, object> { ["description"] = "Missing, malformed, expired, or revoked customer API key." },
            ["403"] = new Dictionary<string, object> { ["description"] = "Endpoint not granted or caller app/client disabled or cross-customer resource." },
            ["409"] = new Dictionary<string, object> { ["description"] = "Idempotency-Key reused with a different request payload." },
            ["429"] = new Dictionary<string, object> { ["description"] = "Per-minute rate limit or daily/monthly hard quota exceeded." },
        };
}
