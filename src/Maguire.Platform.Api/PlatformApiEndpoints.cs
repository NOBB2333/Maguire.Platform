using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Maguire.Platform.Application.Contracts;
using Maguire.Platform.Application.Services;
using Maguire.Platform.Domain.Entities;
using Maguire.Platform.Domain.Exceptions;
using Maguire.Platform.Domain.Security;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Maguire.Platform.Api;

public static class PlatformApiEndpoints
{
    private const string PrincipalItemKey = "Maguire.Platform.Principal";
    private const int MaxStrictJsonPayloadBytes = 16 * 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = CreateStrictJsonOptions();

    private static JsonSerializerOptions CreateStrictJsonOptions()
    {
        JsonSerializerOptions options = new(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }

    public static IApplicationBuilder UsePlatformStrictJsonValidation(this IApplicationBuilder app)
    {
        return app.Use(async (ctx, next) =>
        {
            string path = ctx.Request.Path.Value ?? string.Empty;
            if (!path.StartsWith("/api/platform/v1/", StringComparison.OrdinalIgnoreCase))
            {
                await next(ctx).ConfigureAwait(false);
                return;
            }

            bool isApiMutation = !string.Equals(path, "/api/platform/v1/webhooks/maguire", StringComparison.OrdinalIgnoreCase) &&
                                 (HttpMethods.IsPost(ctx.Request.Method) ||
                                  HttpMethods.IsPut(ctx.Request.Method) ||
                                  HttpMethods.IsPatch(ctx.Request.Method));

            try
            {
                if (isApiMutation)
                {
                    if (ctx.Request.ContentLength is > MaxStrictJsonPayloadBytes)
                    {
                        throw new PlatformPayloadTooLargeException(
                            $"Request JSON exceeds maximum allowed size of {MaxStrictJsonPayloadBytes} bytes.");
                    }

                    ctx.Request.EnableBuffering();
                    byte[] rawBytes = await ReadRequestBodyBytesAsync(ctx.Request.Body, ctx.RequestAborted).ConfigureAwait(false);
                    ctx.Request.Body.Position = 0;

                    if (rawBytes.Length > 0)
                    {
                        ValidateRawJsonNoDuplicateProperties(rawBytes);
                    }
                }

                await next(ctx).ConfigureAwait(false);
            }
            catch (PlatformPayloadTooLargeException ex) when (!ctx.Response.HasStarted)
            {
                await WriteProblemAsync(
                    ctx,
                    StatusCodes.Status413PayloadTooLarge,
                    "Payload Too Large",
                    ex.Message).ConfigureAwait(false);
            }
            catch (BadHttpRequestException ex) when (!ctx.Response.HasStarted && ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
            {
                await WriteProblemAsync(
                    ctx,
                    StatusCodes.Status413PayloadTooLarge,
                    "Payload Too Large",
                    $"Request JSON exceeds maximum allowed size of {MaxStrictJsonPayloadBytes} bytes.").ConfigureAwait(false);
            }
            catch (BadHttpRequestException) when (!ctx.Response.HasStarted)
            {
                await WriteProblemAsync(
                    ctx,
                    StatusCodes.Status400BadRequest,
                    "Invalid Request",
                    "Malformed JSON or request body.").ConfigureAwait(false);
            }
            catch (JsonException) when (!ctx.Response.HasStarted)
            {
                await WriteProblemAsync(
                    ctx,
                    StatusCodes.Status400BadRequest,
                    "Invalid Request",
                    "Malformed JSON or request body.").ConfigureAwait(false);
            }
            catch (PlatformValidationException ex) when (!ctx.Response.HasStarted)
            {
                await WriteProblemAsync(
                    ctx,
                    StatusCodes.Status400BadRequest,
                    "Validation Error",
                    ex.Message).ConfigureAwait(false);
            }
        });
    }

    public static async ValueTask<T> ReadStrictJsonAsync<T>(HttpContext httpContext, CancellationToken ct)
    {
        if (httpContext.Request.ContentLength is > MaxStrictJsonPayloadBytes)
        {
            throw new PlatformPayloadTooLargeException(
                $"Request JSON exceeds maximum allowed size of {MaxStrictJsonPayloadBytes} bytes.");
        }

        httpContext.Request.EnableBuffering();
        httpContext.Request.Body.Position = 0;
        byte[] rawBytes = await ReadRequestBodyBytesAsync(httpContext.Request.Body, ct).ConfigureAwait(false);
        httpContext.Request.Body.Position = 0;

        if (rawBytes.Length == 0)
        {
            throw new PlatformValidationException("Request JSON body is required.");
        }

        using JsonDocument doc = ParseAndValidateStrictJson(rawBytes);
        JsonSerializerOptions options = httpContext.RequestServices
            .GetService<IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>()?.Value.SerializerOptions
            ?? JsonOptions;
        return doc.RootElement.Deserialize<T>(options)
            ?? throw new PlatformValidationException("Request JSON deserialized to null.");
    }

    internal static void ValidateRawJsonNoDuplicateProperties(ReadOnlyMemory<byte> rawJsonUtf8)
    {
        using JsonDocument _ = ParseAndValidateStrictJson(rawJsonUtf8);
    }

    private static JsonDocument ParseAndValidateStrictJson(ReadOnlyMemory<byte> rawJsonUtf8)
    {
        JsonDocument doc = JsonDocument.Parse(rawJsonUtf8);
        try
        {
            StrictJsonValidator.EnsureNoDuplicatePropertiesCaseInsensitive(doc.RootElement);
            return doc;
        }
        catch
        {
            doc.Dispose();
            throw;
        }
    }

    private static async ValueTask<byte[]> ReadRequestBodyBytesAsync(Stream body, CancellationToken ct)
    {
        using MemoryStream ms = new();
        byte[] buffer = ArrayPool<byte>.Shared.Rent(8192);
        try
        {
            long total = 0;
            while (true)
            {
                int read = await body.ReadAsync(buffer, ct).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                total += read;
                if (total > MaxStrictJsonPayloadBytes)
                {
                    throw new PlatformPayloadTooLargeException(
                        $"Request JSON exceeds maximum allowed size of {MaxStrictJsonPayloadBytes} bytes.");
                }

                ms.Write(buffer, 0, read);
            }

            return ms.ToArray();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    public static IApplicationBuilder UsePlatformBearerAuth(this IApplicationBuilder app)
    {
        return app.Use(async (ctx, next) =>
        {
            string path = ctx.Request.Path.Value ?? string.Empty;
            bool requiresAuth = path.StartsWith("/api/platform/v1/", StringComparison.OrdinalIgnoreCase) &&
                                !string.Equals(path, "/api/platform/v1/auth/login", StringComparison.OrdinalIgnoreCase) &&
                                !string.Equals(path, "/api/platform/v1/webhooks/maguire", StringComparison.OrdinalIgnoreCase);

            if (requiresAuth)
            {
                string? authHeader = ctx.Request.Headers.Authorization.FirstOrDefault();
                string? token = null;
                if (!string.IsNullOrWhiteSpace(authHeader) &&
                    authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                {
                    token = authHeader["Bearer ".Length..].Trim();
                }

                var tokenService = ctx.RequestServices.GetRequiredService<Application.Ports.ITokenService>();
                if (string.IsNullOrWhiteSpace(token) ||
                    !tokenService.TryValidateToken(token, out PlatformPrincipal? principal) ||
                    principal is null)
                {
                    await WriteProblemAsync(
                        ctx,
                        StatusCodes.Status401Unauthorized,
                        "Unauthorized",
                        "A valid Platform Bearer token is required.").ConfigureAwait(false);
                    return;
                }

                ctx.Items[PrincipalItemKey] = principal;
            }

            await next(ctx).ConfigureAwait(false);
        });
    }

    public static IEndpointRouteBuilder MapPlatformApiEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapOpenApi("/openapi/platform-v1.json");

        endpoints.MapGet("/health/live", () => Results.Ok(new
        {
            status = "live",
            service = "Maguire.Platform.Api",
            utc = DateTimeOffset.UtcNow,
        }));

        endpoints.MapGet("/health/ready", async (
            Application.Ports.IPlatformRepository repo,
            CancellationToken ct) =>
        {
            try
            {
                await repo.EnsureInitializedAsync(ct).ConfigureAwait(false);
                return Results.Ok(new
                {
                    status = "ready",
                    service = "Maguire.Platform.Api",
                    utc = DateTimeOffset.UtcNow,
                });
            }
            catch (Exception ex)
            {
                return Results.Problem(new ProblemDetails
                {
                    Status = StatusCodes.Status503ServiceUnavailable,
                    Title = "Service Unavailable",
                    Detail = $"Platform database readiness check failed: {ex.Message}",
                });
            }
        });

        RouteGroupBuilder api = endpoints.MapGroup("/api/platform/v1")
            .AddEndpointFilter(async (efiContext, next) =>
            {
                try
                {
                    return await next(efiContext).ConfigureAwait(false);
                }
                catch (PlatformUnauthorizedException ex)
                {
                    return ProblemResult(StatusCodes.Status401Unauthorized, "Unauthorized", ex.Message, efiContext.HttpContext.Request.Path);
                }
                catch (PlatformForbiddenException ex)
                {
                    return ProblemResult(StatusCodes.Status403Forbidden, "Forbidden", ex.Message, efiContext.HttpContext.Request.Path);
                }
                catch (PlatformNotFoundException ex)
                {
                    return ProblemResult(StatusCodes.Status404NotFound, "Not Found", ex.Message, efiContext.HttpContext.Request.Path);
                }
                catch (PlatformConflictException ex)
                {
                    return ProblemResult(StatusCodes.Status409Conflict, "Conflict", ex.Message, efiContext.HttpContext.Request.Path);
                }
                catch (PlatformPayloadTooLargeException ex)
                {
                    return ProblemResult(StatusCodes.Status413PayloadTooLarge, "Payload Too Large", ex.Message, efiContext.HttpContext.Request.Path);
                }
                catch (PlatformValidationException ex)
                {
                    return ProblemResult(StatusCodes.Status400BadRequest, "Validation Error", ex.Message, efiContext.HttpContext.Request.Path);
                }
                catch (JsonException)
                {
                    return ProblemResult(StatusCodes.Status400BadRequest, "Invalid Request", "Malformed JSON or request body.", efiContext.HttpContext.Request.Path);
                }
                catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
                {
                    return ProblemResult(StatusCodes.Status413PayloadTooLarge, "Payload Too Large", $"Request JSON exceeds maximum allowed size of {MaxStrictJsonPayloadBytes} bytes.", efiContext.HttpContext.Request.Path);
                }
                catch (BadHttpRequestException)
                {
                    return ProblemResult(StatusCodes.Status400BadRequest, "Invalid Request", "Malformed JSON or request body.", efiContext.HttpContext.Request.Path);
                }
            });

        // Auth & Users
        api.MapPost("/auth/login", async (LoginRequest req, PlatformAuthService auth, CancellationToken ct) =>
            Results.Ok(await auth.LoginAsync(req, ct).ConfigureAwait(false)));

        api.MapGet("/auth/me", async (HttpContext ctx, PlatformAuthService auth, CancellationToken ct) =>
            Results.Ok(await auth.GetCurrentUserAsync(GetPrincipal(ctx), ct).ConfigureAwait(false)));

        api.MapGet("/users", async (HttpContext ctx, string? tenantId, PlatformAuthService auth, CancellationToken ct) =>
            Results.Ok(new { items = await auth.ListUsersAsync(GetPrincipal(ctx), tenantId, ct).ConfigureAwait(false) }));

        api.MapPost("/users", async (HttpContext ctx, CreateUserRequest req, PlatformAuthService auth, CancellationToken ct) =>
        {
            PlatformUserSummary created = await auth.CreateUserAsync(GetPrincipal(ctx), req, ct).ConfigureAwait(false);
            return Results.Created($"/api/platform/v1/users/{created.UserId}", created);
        });

        // DataSources & Governance
        api.MapGet("/data-sources", async (HttpContext ctx, string? tenantId, DataSourceGovernanceService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.ListDataSourcesAsync(GetPrincipal(ctx), tenantId, ct).ConfigureAwait(false) }));

        api.MapPost("/data-sources", async (HttpContext ctx, RegisterDataSourceRequest req, DataSourceGovernanceService svc, CancellationToken ct) =>
        {
            AuthorizedDataSource saved = await svc.RegisterOrUpdateDataSourceAsync(GetPrincipal(ctx), req, ct).ConfigureAwait(false);
            return Results.Ok(saved);
        });

        // Spider Artifacts & Versions
        api.MapGet("/spiders", async (HttpContext ctx, string? packageId, SpiderArtifactService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.ListSpidersAsync(GetPrincipal(ctx), packageId, ct).ConfigureAwait(false) }));

        api.MapPost("/spiders", async (HttpContext ctx, DeploySpiderRequest req, SpiderArtifactService svc, CancellationToken ct) =>
        {
            SpiderArtifactRegistration created = await svc.DeploySpiderAsync(GetPrincipal(ctx), req, ct).ConfigureAwait(false);
            return Results.Created($"/api/platform/v1/spiders/{created.PackageId}", created);
        });

        api.MapGet("/spiders/{id}/operations", async (HttpContext ctx, string id, string? version, SpiderArtifactService svc, CancellationToken ct) =>
            Results.Ok(await svc.GetSpiderOperationsAsync(GetPrincipal(ctx), id, version, ct).ConfigureAwait(false)));

        api.MapPost("/spiders/{id}/versions/{version}/activate", (HttpContext ctx, string id, string version, ControlSpiderVersionRequest? req, SpiderArtifactService svc, CancellationToken ct) =>
            ControlSpiderAsync(ctx, id, version, "activate", req, svc, ct));
        api.MapPost("/spiders/{id}/versions/{version}/drain", (HttpContext ctx, string id, string version, ControlSpiderVersionRequest? req, SpiderArtifactService svc, CancellationToken ct) =>
            ControlSpiderAsync(ctx, id, version, "drain", req, svc, ct));
        api.MapPost("/spiders/{id}/versions/{version}/unload", (HttpContext ctx, string id, string version, ControlSpiderVersionRequest? req, SpiderArtifactService svc, CancellationToken ct) =>
            ControlSpiderAsync(ctx, id, version, "unload", req, svc, ct));

        // Runs & Plans
        api.MapGet("/runs", async (HttpContext ctx, string? tenantId, int? limit, RunAndPlanManagementService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.ListManagedRunsAsync(GetPrincipal(ctx), tenantId, limit ?? 50, ct).ConfigureAwait(false) }));

        api.MapPost("/runs", async (HttpContext ctx, LaunchRunRequest req, RunAndPlanManagementService svc, CancellationToken ct) =>
        {
            ManagedRunSummaryDto created = await svc.LaunchRunAsync(GetPrincipal(ctx), req, ct).ConfigureAwait(false);
            return Results.Created($"/api/platform/v1/runs/{created.Binding.RunId}", created);
        });

        api.MapPost("/runs/{id}/tasks", async (HttpContext ctx, string id, SubmitTasksRequest req, RunAndPlanManagementService svc, CancellationToken ct) =>
            Results.Ok(await svc.SubmitTasksAsync(GetPrincipal(ctx), id, req, ct).ConfigureAwait(false)));

        api.MapPost("/runs/{id}/pause", async (HttpContext ctx, string id, ControlRunRequest? req, RunAndPlanManagementService svc, CancellationToken ct) =>
            Results.Ok(await svc.ControlRunAsync(GetPrincipal(ctx), id, "pause", req, ct).ConfigureAwait(false)));

        api.MapPost("/runs/{id}/resume", async (HttpContext ctx, string id, ControlRunRequest? req, RunAndPlanManagementService svc, CancellationToken ct) =>
            Results.Ok(await svc.ControlRunAsync(GetPrincipal(ctx), id, "resume", req, ct).ConfigureAwait(false)));

        api.MapPost("/runs/{id}/cancel", async (HttpContext ctx, string id, ControlRunRequest? req, RunAndPlanManagementService svc, CancellationToken ct) =>
            Results.Ok(await svc.ControlRunAsync(GetPrincipal(ctx), id, "cancel", req, ct).ConfigureAwait(false)));

        api.MapGet("/runs/{id}/progress", async (HttpContext ctx, string id, RunAndPlanManagementService svc, CancellationToken ct) =>
            Results.Ok(await svc.GetRunProgressAsync(GetPrincipal(ctx), id, ct).ConfigureAwait(false)));

        api.MapGet("/runs/{id}/tasks", async (HttpContext ctx, string id, string? cursor, int? limit, string? state, string? businessKey, RunAndPlanManagementService svc, CancellationToken ct) =>
            Results.Ok(await svc.GetRunTasksAsync(GetPrincipal(ctx), id, cursor, limit ?? 50, state, businessKey, ct).ConfigureAwait(false)));

        api.MapGet("/runs/{id}/results", async (HttpContext ctx, string id, string? cursor, int? limit, string? businessKey, RunAndPlanManagementService svc, CancellationToken ct) =>
            Results.Ok(await svc.GetRunResultsAsync(GetPrincipal(ctx), id, cursor, limit ?? 50, businessKey, ct).ConfigureAwait(false)));

        api.MapGet("/runs/{id}/events", async (HttpContext ctx, string id, long? lastEventId, bool? once, RunAndPlanManagementService svc, CancellationToken ct) =>
        {
            PlatformPrincipal principal = GetPrincipal(ctx);
            await svc.AuthorizeRunReadAsync(principal, id, ct).ConfigureAwait(false);

            long? effectiveLastEventId = lastEventId;
            if (!effectiveLastEventId.HasValue)
            {
                string? headerVal = ctx.Request.Headers["Last-Event-ID"].FirstOrDefault();
                if (long.TryParse(headerVal, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsedHeaderId))
                {
                    effectiveLastEventId = parsedHeaderId;
                }
            }

            ctx.Response.StatusCode = StatusCodes.Status200OK;
            ctx.Response.ContentType = "text/event-stream; charset=utf-8";
            ctx.Response.Headers.CacheControl = "no-cache";

            await foreach (RuntimeSseEventDto ev in svc.StreamRunEventsAsync(principal, id, effectiveLastEventId, once ?? false, ct).ConfigureAwait(false))
            {
                StringBuilder frame = new();
                if (ev.EventSeq.HasValue)
                {
                    frame.Append("id: ").Append(ev.EventSeq.Value.ToString(CultureInfo.InvariantCulture)).Append('\n');
                }

                frame.Append("event: ").Append(ev.EventType).Append('\n');
                string[] dataLines = (ev.DataJson ?? string.Empty).Split(["\r\n", "\r", "\n"], StringSplitOptions.None);
                foreach (string line in dataLines)
                {
                    frame.Append("data: ").Append(line).Append('\n');
                }

                frame.Append('\n');
                await ctx.Response.WriteAsync(frame.ToString(), ct).ConfigureAwait(false);
                await ctx.Response.Body.FlushAsync(ct).ConfigureAwait(false);
            }
        });

        api.MapGet("/tasks/{id}/attempts", async (HttpContext ctx, string id, RunAndPlanManagementService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.GetTaskAttemptsAsync(GetPrincipal(ctx), id, ct).ConfigureAwait(false) }));

        api.MapPost("/tasks/{id}/replay", async (HttpContext ctx, string id, ReplayTaskRequest? req, RunAndPlanManagementService svc, CancellationToken ct) =>
            Results.Ok(await svc.ReplayTaskAsync(GetPrincipal(ctx), id, req, ct).ConfigureAwait(false)));

        api.MapPost("/plans", async (HttpContext ctx, CreateRuntimePlanRequest req, RunAndPlanManagementService svc, CancellationToken ct) =>
            Results.Ok(await svc.CreatePlanAsync(GetPrincipal(ctx), req, ct).ConfigureAwait(false)));

        api.MapGet("/plans/{id}", async (HttpContext ctx, string id, RunAndPlanManagementService svc, CancellationToken ct) =>
        {
            JsonElement? plan = await svc.GetPlanAsync(GetPrincipal(ctx), id, ct).ConfigureAwait(false);
            return plan is null
                ? ProblemResult(StatusCodes.Status404NotFound, "Not Found", $"Plan '{id}' was not found.", ctx.Request.Path)
                : Results.Ok(plan.Value);
        });

        api.MapPatch("/plans/{id}", async (HttpContext ctx, string id, PatchRuntimePlanRequest req, RunAndPlanManagementService svc, CancellationToken ct) =>
            Results.Ok(await svc.PatchPlanAsync(GetPrincipal(ctx), id, req, ct).ConfigureAwait(false)));

        // Cluster Monitoring
        api.MapGet("/monitoring/overview", async (HttpContext ctx, ClusterObservabilityService svc, CancellationToken ct) =>
            Results.Ok(await svc.GetOverviewAsync(GetPrincipal(ctx), ct).ConfigureAwait(false)));

        api.MapPost("/workers/{id}/drain", async (HttpContext ctx, string id, ClusterObservabilityService svc, CancellationToken ct) =>
            Results.Ok(await svc.DrainWorkerAsync(GetPrincipal(ctx), id, ct).ConfigureAwait(false)));

        // Subscriptions, Alerts & HMAC Webhook Receiver
        api.MapPost("/subscriptions", async (HttpContext ctx, CreatePlatformSubscriptionRequest req, AlertAndWebhookIngestionService svc, CancellationToken ct) =>
            Results.Ok(await svc.RegisterSubscriptionAsync(GetPrincipal(ctx), req, ct).ConfigureAwait(false)));

        api.MapGet("/alerts/rules", async (HttpContext ctx, string? tenantId, AlertAndWebhookIngestionService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.ListAlertRulesAsync(GetPrincipal(ctx), tenantId, ct).ConfigureAwait(false) }));

        api.MapPost("/alerts/rules", async (HttpContext ctx, CreateAlertRuleRequest req, AlertAndWebhookIngestionService svc, CancellationToken ct) =>
            Results.Ok(await svc.CreateAlertRuleAsync(GetPrincipal(ctx), req, ct).ConfigureAwait(false)));

        api.MapGet("/alerts/incidents", async (HttpContext ctx, string? tenantId, int? limit, AlertAndWebhookIngestionService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.ListAlertIncidentsAsync(GetPrincipal(ctx), tenantId, limit ?? 100, ct).ConfigureAwait(false) }));

        api.MapPost("/webhooks/maguire", async (HttpContext ctx, AlertAndWebhookIngestionService svc, CancellationToken ct) =>
        {
            if (ctx.Request.ContentLength is > MaxStrictJsonPayloadBytes)
            {
                throw new PlatformPayloadTooLargeException(
                    $"Request JSON exceeds maximum allowed size of {MaxStrictJsonPayloadBytes} bytes.");
            }

            byte[] rawBytes = await ReadRequestBodyBytesAsync(ctx.Request.Body, ct).ConfigureAwait(false);
            WebhookIngestionResult result = await svc.IngestSignedWebhookAsync(
                ctx.Request.Headers["X-Maguire-Event-Id"].FirstOrDefault(),
                ctx.Request.Headers["X-Maguire-Event-Type"].FirstOrDefault(),
                ctx.Request.Headers["X-Maguire-Timestamp"].FirstOrDefault(),
                ctx.Request.Headers["X-Maguire-Signature-256"].FirstOrDefault(),
                rawBytes,
                ct).ConfigureAwait(false);
            return Results.Ok(result);
        });

        // Business E-Commerce Results & Exports
        api.MapGet("/ecommerce/products", async (
            HttpContext ctx,
            string? tenantId,
            string? category,
            string? sku,
            decimal? minPrice,
            decimal? maxPrice,
            bool? inStock,
            int? page,
            int? pageSize,
            BusinessResultQueryAndExportService svc,
            CancellationToken ct) =>
        {
            PagedPlatformResult<EcommerceProductSnapshot> result = await svc.QueryProductsAsync(
                GetPrincipal(ctx),
                tenantId,
                category,
                sku,
                minPrice,
                maxPrice,
                inStock,
                page ?? 1,
                pageSize ?? 50,
                ct).ConfigureAwait(false);
            return Results.Ok(result);
        });

        api.MapGet("/ecommerce/products/{sku}/history", async (
            HttpContext ctx,
            string sku,
            string? tenantId,
            BusinessResultQueryAndExportService svc,
            CancellationToken ct) =>
            Results.Ok(new { items = await svc.ListPriceHistoryAsync(GetPrincipal(ctx), tenantId, sku, ct).ConfigureAwait(false) }));

        api.MapGet("/ecommerce/products/export", async (
            HttpContext ctx,
            string? tenantId,
            string? category,
            string? format,
            BusinessResultQueryAndExportService svc,
            CancellationToken ct) =>
        {
            string fmt = string.Equals(format, "ndjson", StringComparison.OrdinalIgnoreCase) ? "ndjson" : "csv";
            ctx.Response.StatusCode = StatusCodes.Status200OK;
            ctx.Response.ContentType = fmt == "ndjson"
                ? "application/x-ndjson; charset=utf-8"
                : "text/csv; charset=utf-8";
            ctx.Response.Headers.ContentDisposition = $"attachment; filename=\"ecommerce-products.{fmt}\"";

            await svc.ExportProductsToStreamAsync(
                GetPrincipal(ctx),
                tenantId,
                category,
                fmt,
                ctx.Response.Body,
                ct).ConfigureAwait(false);
        });

        // Audit Logs
        api.MapGet("/audit-logs", async (
            HttpContext ctx,
            string? tenantId,
            int? limit,
            BusinessResultQueryAndExportService svc,
            CancellationToken ct) =>
            Results.Ok(new { items = await svc.ListAuditLogsAsync(GetPrincipal(ctx), tenantId, limit ?? 100, ct).ConfigureAwait(false) }));

        return endpoints;
    }

    private static async Task<IResult> ControlSpiderAsync(
        HttpContext ctx,
        string id,
        string version,
        string action,
        ControlSpiderVersionRequest? req,
        SpiderArtifactService svc,
        CancellationToken ct)
    {
        RuntimeSpiderVersionControlResultDto result = await svc.ControlSpiderVersionAsync(
            GetPrincipal(ctx),
            id,
            version,
            action,
            req,
            ct).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static PlatformPrincipal GetPrincipal(HttpContext ctx) =>
        ctx.Items[PrincipalItemKey] as PlatformPrincipal
        ?? throw new PlatformUnauthorizedException("Caller is not authenticated.");

    private static IResult ProblemResult(int status, string title, string detail, PathString instance) =>
        Results.Problem(new ProblemDetails
        {
            Status = status,
            Title = title,
            Detail = detail,
            Type = $"https://maguire.dev/platform/problems/{status}",
            Instance = instance.Value,
        });

    private static async Task WriteProblemAsync(HttpContext ctx, int status, string title, string detail)
    {
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/problem+json";
        ProblemDetails problem = new()
        {
            Status = status,
            Title = title,
            Detail = detail,
            Type = $"https://maguire.dev/platform/problems/{status}",
            Instance = ctx.Request.Path.Value,
        };
        await ctx.Response.WriteAsJsonAsync(problem, JsonOptions, "application/problem+json", ctx.RequestAborted).ConfigureAwait(false);
    }
}
