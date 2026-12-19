using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Maguire.Platform.Application.Contracts;
using Maguire.Platform.Application.Ports;
using Maguire.Platform.Application.Services;
using Maguire.Platform.Domain.Entities;
using Maguire.Platform.Domain.Exceptions;
using Maguire.Platform.Domain.Security;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Scalar.AspNetCore;

namespace Maguire.Platform.Api;

public static class PlatformApiEndpoints
{
    private const string PrincipalItemKey = "Maguire.Platform.Principal";
    private const string RuntimeIdHeader = "X-Maguire-Runtime-Id";
    private const int MaxStrictJsonPayloadBytes = 16 * 1024 * 1024;
    private const long MaxPackageUploadBytes = 256L * 1024L * 1024L;
    private static readonly JsonSerializerOptions JsonOptions = CreateStrictJsonOptions();

    private static JsonSerializerOptions CreateStrictJsonOptions()
    {
        JsonSerializerOptions options = new(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }

    public static IApplicationBuilder UsePlatformRuntimeContext(this IApplicationBuilder app)
    {
        return app.Use(async (ctx, next) =>
        {
            string? runtimeId = ctx.Request.Headers[RuntimeIdHeader].FirstOrDefault();
            if (string.IsNullOrWhiteSpace(runtimeId))
            {
                runtimeId = ctx.Request.Query["runtimeId"].FirstOrDefault();
            }

            if (string.IsNullOrWhiteSpace(runtimeId))
            {
                runtimeId = PlatformRuntimeContext.DefaultRuntimeId;
            }

            using IDisposable _ = PlatformRuntimeContext.Push(runtimeId.Trim());
            await next(ctx).ConfigureAwait(false);
        });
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

            bool isBinaryOrWebhookExempt =
                string.Equals(path, "/api/platform/v1/webhooks/maguire", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(path, "/api/platform/v1/packages/upload", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(path, "/api/platform/v1/packages/preview", StringComparison.OrdinalIgnoreCase);

            bool isApiMutation = !isBinaryOrWebhookExempt &&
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

                var tokenService = ctx.RequestServices.GetRequiredService<ITokenService>();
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

                PlatformAuthService? authService = ctx.RequestServices.GetService<PlatformAuthService>();
                if (authService is not null)
                {
                    PlatformPrincipal? livePrincipal = await authService
                        .ResolveActivePrincipalAsync(principal, ctx.RequestAborted)
                        .ConfigureAwait(false);
                    if (livePrincipal is null)
                    {
                        await WriteProblemAsync(
                            ctx,
                            StatusCodes.Status401Unauthorized,
                            "Unauthorized",
                            "User account is inactive or no longer valid.").ConfigureAwait(false);
                        return;
                    }

                    principal = livePrincipal;
                }

                ctx.Items[PrincipalItemKey] = principal;
            }

            await next(ctx).ConfigureAwait(false);
        });
    }

    public static IEndpointRouteBuilder MapPlatformApiEndpoints(this IEndpointRouteBuilder endpoints, bool ecommerceEnabled = false)
    {
        endpoints.MapOpenApi("/openapi/platform-v1.json");

        endpoints.MapGet("/health/live", () => Results.Ok(new
        {
            status = "live",
            service = "Maguire.Platform.Api",
            utc = DateTimeOffset.UtcNow,
        }));

        endpoints.MapGet("/health/ready", async (
            IPlatformRepository repo,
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
                catch (PlatformRateLimitedException ex)
                {
                    return ProblemResult(StatusCodes.Status429TooManyRequests, "Too Many Requests", ex.Message, efiContext.HttpContext.Request.Path);
                }
                catch (PlatformServiceUnavailableException ex)
                {
                    return ProblemResult(StatusCodes.Status503ServiceUnavailable, "Service Unavailable", ex.Message, efiContext.HttpContext.Request.Path);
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

        // Auth & Users (P13)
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

        api.MapPatch("/users/{id}", async (HttpContext ctx, string id, UpdateUserRequest req, PlatformSettingsService settings, CancellationToken ct) =>
            Results.Ok(await settings.UpdateUserAsync(GetPrincipal(ctx), id, req, ct).ConfigureAwait(false)));

        // DataSources & Governance (P08)
        api.MapGet("/data-sources", async (HttpContext ctx, string? tenantId, DataSourceGovernanceService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.ListDataSourcesAsync(GetPrincipal(ctx), tenantId, ct).ConfigureAwait(false) }));

        api.MapPost("/data-sources", async (HttpContext ctx, RegisterDataSourceRequest req, DataSourceGovernanceService svc, CancellationToken ct) =>
        {
            AuthorizedDataSource saved = await svc.RegisterOrUpdateDataSourceAsync(GetPrincipal(ctx), req, ct).ConfigureAwait(false);
            return Results.Ok(saved);
        });

        // P01: Dashboard Overview & Trends
        api.MapGet("/dashboard/overview", async (HttpContext ctx, string? tenantId, ClusterObservabilityService svc, CancellationToken ct) =>
            Results.Ok(await svc.GetDashboardOverviewAsync(GetPrincipal(ctx), tenantId, ct).ConfigureAwait(false)));

        api.MapGet("/dashboard/trends", async (HttpContext ctx, DateTimeOffset? fromUtc, DateTimeOffset? toUtc, string? tenantId, string? metrics, ClusterObservabilityService svc, CancellationToken ct) =>
        {
            string[]? metricNames = string.IsNullOrWhiteSpace(metrics)
                ? null
                : metrics.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return Results.Ok(await svc.GetDashboardTrendsAsync(GetPrincipal(ctx), fromUtc, toUtc, tenantId, metricNames, ct).ConfigureAwait(false));
        });

        // P02: Logical Spider Catalog & Spider Operations
        api.MapGet("/spiders/catalog", async (HttpContext ctx, string? tenantId, SpiderArtifactService svc, CancellationToken ct) =>
            Results.Ok(await svc.GetLogicalSpiderCatalogAsync(GetPrincipal(ctx), tenantId, ct).ConfigureAwait(false)));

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

        // P03: Package Matrix, Preview & Streaming Upload (exempt from strict JSON middleware)
        api.MapGet("/packages", async (HttpContext ctx, string? packageId, SpiderArtifactService svc, CancellationToken ct) =>
            Results.Ok(await svc.GetPackagesMatrixAsync(GetPrincipal(ctx), packageId, ct).ConfigureAwait(false)));

        api.MapPost("/packages/preview", async (HttpContext ctx, SpiderArtifactService svc, CancellationToken ct) =>
        {
            (Stream stream, string fileName, IDisposable? cleanup) = await OpenPackageUploadStreamAsync(ctx, ct).ConfigureAwait(false);
            using (cleanup)
            {
                PackagePreviewDto preview = await svc.PreviewPackageAsync(GetPrincipal(ctx), stream, fileName, ct).ConfigureAwait(false);
                return Results.Ok(preview);
            }
        }).DisableAntiforgery();

        api.MapPost("/packages/upload", async (HttpContext ctx, bool? activate, string? tenantId, string? activationMode, SpiderArtifactService svc, CancellationToken ct) =>
        {
            (Stream stream, string fileName, IDisposable? cleanup) = await OpenPackageUploadStreamAsync(ctx, ct).ConfigureAwait(false);
            using (cleanup)
            {
                SpiderArtifactRegistration uploaded = await svc.UploadPackageAsync(
                    GetPrincipal(ctx),
                    stream,
                    fileName,
                    tenantId,
                    activate ?? false,
                    activationMode,
                    ct).ConfigureAwait(false);
                return Results.Created($"/api/platform/v1/spiders/{uploaded.PackageId}", uploaded);
            }
        }).DisableAntiforgery();

        // P04: Runs & P05: Plans & P06: Failures
        api.MapGet("/runs", async (
            HttpContext ctx,
            string? tenantId,
            string? spiderId,
            string? spiderVersion,
            string? state,
            string? sourceKind,
            string? planId,
            DateTimeOffset? createdFromUtc,
            DateTimeOffset? createdToUtc,
            DateTimeOffset? fromUtc,
            DateTimeOffset? toUtc,
            string? timeField,
            string? cursor,
            int? limit,
            RunAndPlanManagementService svc,
            CancellationToken ct) =>
            Results.Ok(await svc.QueryManagedRunsAsync(
                GetPrincipal(ctx),
                tenantId,
                spiderId,
                spiderVersion,
                state,
                sourceKind,
                planId,
                createdFromUtc ?? fromUtc,
                createdToUtc ?? toUtc,
                cursor,
                limit ?? 50,
                ct,
                timeField).ConfigureAwait(false)));

        api.MapPost("/runs", async (HttpContext ctx, LaunchRunRequest req, RunAndPlanManagementService svc, CancellationToken ct) =>
        {
            ManagedRunSummaryDto created = await svc.LaunchRunAsync(GetPrincipal(ctx), req, ct).ConfigureAwait(false);
            return Results.Created($"/api/platform/v1/runs/{created.Binding.RunId}", created);
        });

        api.MapGet("/runs/{id}", async (HttpContext ctx, string id, RunAndPlanManagementService svc, CancellationToken ct) =>
            Results.Ok(await svc.GetRunDetailAsync(GetPrincipal(ctx), id, ct).ConfigureAwait(false)));

        api.MapPost("/runs/{id}/rerun", async (HttpContext ctx, string id, RerunRunRequest? req, RunAndPlanManagementService svc, CancellationToken ct) =>
        {
            ManagedRunSummaryDto created = await svc.RerunRunAsync(GetPrincipal(ctx), id, req, ct).ConfigureAwait(false);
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

        // P10: Generic Results & Re-Authenticated Assets (ResultsRead only)
        api.MapGet("/runs/{id}/results", async (HttpContext ctx, string id, string? cursor, int? limit, string? businessKey, RunAndPlanManagementService svc, CancellationToken ct) =>
            Results.Ok(await svc.GetRunResultsAsync(GetPrincipal(ctx), id, cursor, limit ?? 50, businessKey, ct).ConfigureAwait(false)));

        api.MapGet("/runs/{id}/assets", async (HttpContext ctx, string id, string? cursor, int? limit, RunAndPlanManagementService svc, CancellationToken ct) =>
            Results.Ok(await svc.GetRunAssetsAsync(GetPrincipal(ctx), id, cursor, limit ?? 50, ct).ConfigureAwait(false)));

        api.MapGet("/runs/{id}/assets/{referenceId:long}/content", async (HttpContext ctx, string id, long referenceId, RunAndPlanManagementService svc, CancellationToken ct) =>
        {
            RuntimeAssetContentHandle? handle = await svc.OpenRunAssetContentAsync(GetPrincipal(ctx), id, referenceId, ct).ConfigureAwait(false);
            if (handle is null)
            {
                return ProblemResult(StatusCodes.Status404NotFound, "Not Found", $"Asset reference '{referenceId}' was not found in Run '{id}'.", ctx.Request.Path);
            }

            await using (handle)
            {
                string safeName = SanitizeDownloadFileName(handle.FileName ?? $"asset-{referenceId}.bin");
                ctx.Response.StatusCode = StatusCodes.Status200OK;
                ctx.Response.ContentType = string.IsNullOrWhiteSpace(handle.ContentType) ? "application/octet-stream" : handle.ContentType;
                ctx.Response.Headers.ContentDisposition = $"attachment; filename=\"{safeName}\"";
                ctx.Response.Headers.XContentTypeOptions = "nosniff";
                ctx.Response.Headers.CacheControl = "no-store";
                if (handle.ContentLength.HasValue)
                {
                    ctx.Response.ContentLength = handle.ContentLength.Value;
                }

                await handle.Stream.CopyToAsync(ctx.Response.Body, ct).ConfigureAwait(false);
                return Results.Empty;
            }
        });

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

        api.MapGet("/runs/{id}/workers", async (HttpContext ctx, string id, string? stage, string? spiderId, ClusterObservabilityService svc, CancellationToken ct) =>
            Results.Ok(await svc.GetRunWorkersAsync(GetPrincipal(ctx), id, stage, spiderId, ct).ConfigureAwait(false)));

        // P06: Cross-Run Failures & Batch Replay
        api.MapGet("/failures", async (
            HttpContext ctx,
            string? mode,
            string? tenantId,
            string? runId,
            string? spiderId,
            string? businessKey,
            string? eventKind,
            DateTimeOffset? fromUtc,
            DateTimeOffset? toUtc,
            string? cursor,
            int? limit,
            bool? includeSummary,
            RunAndPlanManagementService svc,
            CancellationToken ct) =>
            Results.Ok(await svc.QueryFailuresAsync(
                GetPrincipal(ctx),
                mode ?? "current",
                tenantId,
                runId,
                spiderId,
                businessKey,
                eventKind,
                fromUtc,
                toUtc,
                cursor,
                limit ?? 50,
                includeSummary ?? true,
                ct).ConfigureAwait(false)));

        api.MapPost("/failures/batch-replay", async (HttpContext ctx, BatchReplayRequest req, RunAndPlanManagementService svc, CancellationToken ct) =>
            Results.Ok(await svc.BatchReplayFailuresAsync(GetPrincipal(ctx), req, ct).ConfigureAwait(false)));

        api.MapGet("/tasks/{id}/attempts", async (HttpContext ctx, string id, RunAndPlanManagementService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.GetTaskAttemptsAsync(GetPrincipal(ctx), id, ct).ConfigureAwait(false) }));

        api.MapPost("/tasks/{id}/replay", async (HttpContext ctx, string id, ReplayTaskRequest? req, RunAndPlanManagementService svc, CancellationToken ct) =>
            Results.Ok(await svc.ReplayTaskAsync(GetPrincipal(ctx), id, req, ct).ConfigureAwait(false)));

        // P05: Scheduled Plans & Execution History
        api.MapGet("/plans", async (HttpContext ctx, string? tenantId, string? spiderId, bool? enabled, string? cursor, int? limit, RunAndPlanManagementService svc, CancellationToken ct) =>
            Results.Ok(await svc.QueryPlansAsync(GetPrincipal(ctx), tenantId, spiderId, enabled, cursor, limit ?? 50, ct).ConfigureAwait(false)));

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

        api.MapGet("/plans/{id}/executions", async (HttpContext ctx, string id, DateTimeOffset? fromUtc, DateTimeOffset? toUtc, string? cursor, int? limit, RunAndPlanManagementService svc, CancellationToken ct) =>
            Results.Ok(await svc.GetPlanExecutionsAsync(GetPrincipal(ctx), id, fromUtc, toUtc, cursor, limit ?? 50, ct).ConfigureAwait(false)));

        api.MapPost("/plans/{id}/trigger", async (HttpContext ctx, string id, TriggerPlanRequest? req, RunAndPlanManagementService svc, CancellationToken ct) =>
        {
            ManagedRunSummaryDto created = await svc.TriggerPlanNowAsync(GetPrincipal(ctx), id, req, ct).ConfigureAwait(false);
            return Results.Created($"/api/platform/v1/runs/{created.Binding.RunId}", created);
        });

        // P07/P08/P09: Cluster Monitoring, Activity, Quotas & Drain Preview
        api.MapGet("/monitoring/overview", async (HttpContext ctx, ClusterObservabilityService svc, CancellationToken ct) =>
            Results.Ok(await svc.GetOverviewAsync(GetPrincipal(ctx), ct).ConfigureAwait(false)));

        api.MapGet("/cluster/topology", async (HttpContext ctx, ClusterObservabilityService svc, CancellationToken ct) =>
            Results.Ok(await svc.GetClusterTopologyAsync(GetPrincipal(ctx), ct).ConfigureAwait(false)));

        api.MapGet("/workers/{id}/activity", async (HttpContext ctx, string id, string? stage, string? spiderId, ClusterObservabilityService svc, CancellationToken ct) =>
            Results.Ok(await svc.GetWorkerActivityAsync(GetPrincipal(ctx), id, stage, spiderId, ct).ConfigureAwait(false)));

        api.MapGet("/workers/{id}/drain-preview", async (HttpContext ctx, string id, ClusterObservabilityService svc, CancellationToken ct) =>
            Results.Ok(await svc.GetWorkerDrainPreviewAsync(GetPrincipal(ctx), id, ct).ConfigureAwait(false)));

        api.MapPost("/workers/{id}/drain", async (HttpContext ctx, string id, ClusterObservabilityService svc, CancellationToken ct) =>
            Results.Ok(await svc.DrainWorkerAsync(GetPrincipal(ctx), id, ct).ConfigureAwait(false)));

        api.MapGet("/resources/snapshot", async (
            HttpContext ctx,
            string? scope,
            string? scopeId,
            string? tenantId,
            string? workerId,
            string? runId,
            string? stage,
            ClusterObservabilityService svc,
            CancellationToken ct) =>
            Results.Ok(await svc.GetResourcesSnapshotAsync(GetPrincipal(ctx), scope, scopeId, tenantId, workerId, runId, stage, ct).ConfigureAwait(false)));

        api.MapPatch("/resource-policies/{scope}/{id}", async (
            HttpContext ctx,
            string scope,
            string id,
            PatchResourcePolicyRequest req,
            ClusterObservabilityService svc,
            CancellationToken ct) =>
            Results.Ok(await svc.PatchResourcePolicyAsync(GetPrincipal(ctx), scope, id, req, ct).ConfigureAwait(false)));

        // P12: Subscriptions, Typed Alerts, Incident Lifecycle & HMAC Webhook Receiver
        api.MapPost("/subscriptions", async (HttpContext ctx, CreatePlatformSubscriptionRequest req, AlertAndWebhookIngestionService svc, CancellationToken ct) =>
            Results.Ok(await svc.RegisterSubscriptionAsync(GetPrincipal(ctx), req, ct).ConfigureAwait(false)));

        api.MapGet("/alerts/rules", async (HttpContext ctx, string? tenantId, AlertAndWebhookIngestionService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.ListAlertRulesAsync(GetPrincipal(ctx), tenantId, ct).ConfigureAwait(false) }));

        api.MapPost("/alerts/rules", async (HttpContext ctx, CreateAlertRuleRequest req, AlertAndWebhookIngestionService svc, CancellationToken ct) =>
            Results.Ok(await svc.CreateAlertRuleAsync(GetPrincipal(ctx), req, ct).ConfigureAwait(false)));

        api.MapGet("/alerts/incidents", async (HttpContext ctx, string? tenantId, int? limit, AlertAndWebhookIngestionService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.ListAlertIncidentsAsync(GetPrincipal(ctx), tenantId, limit ?? 100, ct).ConfigureAwait(false) }));

        api.MapPost("/alerts/incidents/{id}/ack", async (HttpContext ctx, string id, AckAlertIncidentRequest? req, AlertAndWebhookIngestionService svc, CancellationToken ct) =>
            Results.Ok(await svc.AcknowledgeIncidentAsync(GetPrincipal(ctx), id, req, ct).ConfigureAwait(false)));

        api.MapPost("/alerts/incidents/{id}/resolve", async (HttpContext ctx, string id, ResolveAlertIncidentRequest? req, AlertAndWebhookIngestionService svc, CancellationToken ct) =>
            Results.Ok(await svc.ResolveIncidentAsync(GetPrincipal(ctx), id, req, ct).ConfigureAwait(false)));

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

        // P13: System Settings (Runtimes, Roles, Monitoring)
        api.MapGet("/settings/runtimes", async (HttpContext ctx, PlatformRuntimeRegistryService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.ListRuntimesAsync(GetPrincipal(ctx), ct).ConfigureAwait(false) }));

        api.MapPost("/settings/runtimes", async (HttpContext ctx, CreateRuntimeConnectionRequest req, PlatformRuntimeRegistryService svc, CancellationToken ct) =>
        {
            RuntimeConnectionSummaryDto created = await svc.CreateRuntimeAsync(GetPrincipal(ctx), req, ct).ConfigureAwait(false);
            return Results.Created($"/api/platform/v1/settings/runtimes/{created.RuntimeId}", created);
        });

        api.MapPatch("/settings/runtimes/{id}", async (HttpContext ctx, string id, PatchRuntimeConnectionRequest req, PlatformRuntimeRegistryService svc, CancellationToken ct) =>
            Results.Ok(await svc.PatchRuntimeAsync(GetPrincipal(ctx), id, req, ct).ConfigureAwait(false)));

        api.MapPost("/settings/runtimes/{id}/test", async (HttpContext ctx, string id, PlatformRuntimeRegistryService svc, CancellationToken ct) =>
            Results.Ok(await svc.TestRuntimeAsync(GetPrincipal(ctx), id, ct).ConfigureAwait(false)));

        api.MapGet("/settings/roles", async (HttpContext ctx, PlatformSettingsService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.ListRolesAsync(GetPrincipal(ctx), ct).ConfigureAwait(false) }));

        api.MapGet("/settings/monitoring", async (HttpContext ctx, PlatformSettingsService svc, CancellationToken ct) =>
            Results.Ok(await svc.GetMonitoringSettingsAsync(GetPrincipal(ctx), ct).ConfigureAwait(false)));

        api.MapPatch("/settings/monitoring", async (HttpContext ctx, PatchMonitoringSettingsRequest req, PlatformSettingsService svc, CancellationToken ct) =>
            Results.Ok(await svc.PatchMonitoringSettingsAsync(GetPrincipal(ctx), req, ct).ConfigureAwait(false)));

        // P14: Optional E-Commerce Solution Endpoints (only mapped when Solutions:Ecommerce:Enabled == true)
        if (ecommerceEnabled)
        {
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
                PlatformPrincipal actor = GetPrincipal(ctx);
                // Enforce RBAC and tenant ownership BEFORE writing 200 / Content-Type / Content-Disposition headers!
                svc.AuthorizeExport(actor, tenantId);

                string fmt = string.Equals(format, "ndjson", StringComparison.OrdinalIgnoreCase) ? "ndjson" : "csv";
                ctx.Response.StatusCode = StatusCodes.Status200OK;
                ctx.Response.ContentType = fmt == "ndjson"
                    ? "application/x-ndjson; charset=utf-8"
                    : "text/csv; charset=utf-8";
                ctx.Response.Headers.ContentDisposition = $"attachment; filename=\"ecommerce-products.{fmt}\"";

                await svc.ExportProductsToStreamAsync(
                    actor,
                    tenantId,
                    category,
                    fmt,
                    ctx.Response.Body,
                    ct).ConfigureAwait(false);
            });
        }

        // Audit Logs
        api.MapGet("/audit-logs", async (
            HttpContext ctx,
            string? tenantId,
            int? limit,
            BusinessResultQueryAndExportService svc,
            CancellationToken ct) =>
            Results.Ok(new { items = await svc.ListAuditLogsAsync(GetPrincipal(ctx), tenantId, limit ?? 100, ct).ConfigureAwait(false) }));

        // P11: Customer & Open Data API Administration (RBAC UsersManage / PlatformAdmin)
        api.MapGet("/open-api/endpoints", (HttpContext ctx, CustomerOpenApiService svc) =>
            Results.Ok(new { items = svc.ListEndpoints(GetPrincipal(ctx)) }));

        api.MapGet("/clients", async (HttpContext ctx, CustomerOpenApiService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.ListClientsAsync(GetPrincipal(ctx), ct).ConfigureAwait(false) }));

        api.MapPost("/clients", async (HttpContext ctx, CreateApiClientRequest req, CustomerOpenApiService svc, CancellationToken ct) =>
        {
            ApiClientDto created = await svc.CreateClientAsync(GetPrincipal(ctx), req, ct).ConfigureAwait(false);
            return Results.Created($"/api/platform/v1/clients/{created.ClientId}", created);
        });

        api.MapGet("/apps", async (HttpContext ctx, string? clientId, CustomerOpenApiService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.ListAppsAsync(GetPrincipal(ctx), clientId, ct).ConfigureAwait(false) }));

        api.MapPost("/apps", async (HttpContext ctx, CreateApiAppRequest req, CustomerOpenApiService svc, CancellationToken ct) =>
        {
            ApiApplicationDto created = await svc.CreateAppAsync(GetPrincipal(ctx), req, ct).ConfigureAwait(false);
            return Results.Created($"/api/platform/v1/apps/{created.AppId}", created);
        });

        api.MapGet("/apps/{id}", async (HttpContext ctx, string id, CustomerOpenApiService svc, CancellationToken ct) =>
            Results.Ok(await svc.GetAppAsync(GetPrincipal(ctx), id, ct).ConfigureAwait(false)));

        api.MapGet("/apps/{id}/keys", async (HttpContext ctx, string id, CustomerOpenApiService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.ListKeysAsync(GetPrincipal(ctx), id, ct).ConfigureAwait(false) }));

        api.MapPost("/apps/{id}/keys", async (HttpContext ctx, string id, CreateApiKeyRequest req, CustomerOpenApiService svc, CancellationToken ct) =>
        {
            CreatedApiKeyResultDto created = await svc.CreateKeyAsync(GetPrincipal(ctx), id, req, ct).ConfigureAwait(false);
            return Results.Created($"/api/platform/v1/apps/{id}/keys/{created.Key.KeyId}", created);
        });

        api.MapPost("/apps/{id}/keys/{keyId}/revoke", async (HttpContext ctx, string id, string keyId, CustomerOpenApiService svc, CancellationToken ct) =>
            Results.Ok(await svc.RevokeKeyAsync(GetPrincipal(ctx), id, keyId, ct).ConfigureAwait(false)));

        api.MapGet("/apps/{id}/grants", async (HttpContext ctx, string id, CustomerOpenApiService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.GetAppGrantsAsync(GetPrincipal(ctx), id, ct).ConfigureAwait(false) }));

        api.MapPut("/apps/{id}/grants", async (HttpContext ctx, string id, PutApiGrantsRequest req, CustomerOpenApiService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.PutAppGrantsAsync(GetPrincipal(ctx), id, req, ct).ConfigureAwait(false) }));

        api.MapGet("/calls", async (
            HttpContext ctx,
            string? tenantId,
            string? clientId,
            string? appId,
            string? endpointId,
            int? httpStatus,
            DateTimeOffset? fromUtc,
            DateTimeOffset? toUtc,
            string? cursor,
            int? limit,
            CustomerOpenApiService svc,
            CancellationToken ct) =>
        {
            string? effectiveTenant = string.IsNullOrWhiteSpace(tenantId)
                ? ctx.Request.Headers["X-Maguire-Tenant-Id"].FirstOrDefault()
                : tenantId;
            return Results.Ok(await svc.QueryCallsAsync(GetPrincipal(ctx), clientId, appId, endpointId, httpStatus, fromUtc, toUtc, cursor, limit ?? 50, ct, effectiveTenant).ConfigureAwait(false));
        });

        api.MapGet("/calls/summary", async (
            HttpContext ctx,
            string? tenantId,
            string? clientId,
            string? appId,
            string? endpointId,
            DateTimeOffset? fromUtc,
            DateTimeOffset? toUtc,
            CustomerOpenApiService svc,
            CancellationToken ct) =>
        {
            string? effectiveTenant = string.IsNullOrWhiteSpace(tenantId)
                ? ctx.Request.Headers["X-Maguire-Tenant-Id"].FirstOrDefault()
                : tenantId;
            return Results.Ok(await svc.GetCallsSummaryAsync(GetPrincipal(ctx), clientId, appId, endpointId, fromUtc, toUtc, ct, effectiveTenant).ConfigureAwait(false));
        });

        // P11: Customer Open Data API (/api/data/v1/*) — isolated from Platform Bearer auth & admin routes!
        RouteGroupBuilder dataApi = endpoints.MapGroup("/api/data/v1")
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
                catch (PlatformRateLimitedException ex)
                {
                    return ProblemResult(StatusCodes.Status429TooManyRequests, "Too Many Requests", ex.Message, efiContext.HttpContext.Request.Path);
                }
                catch (PlatformPayloadTooLargeException ex)
                {
                    return ProblemResult(StatusCodes.Status413PayloadTooLarge, "Payload Too Large", ex.Message, efiContext.HttpContext.Request.Path);
                }
                catch (PlatformServiceUnavailableException ex)
                {
                    return ProblemResult(StatusCodes.Status503ServiceUnavailable, "Service Unavailable", ex.Message, efiContext.HttpContext.Request.Path);
                }
                catch (PlatformValidationException ex)
                {
                    return ProblemResult(StatusCodes.Status400BadRequest, "Validation Error", ex.Message, efiContext.HttpContext.Request.Path);
                }
                catch (JsonException)
                {
                    return ProblemResult(StatusCodes.Status400BadRequest, "Invalid Request", "Malformed JSON request body.", efiContext.HttpContext.Request.Path);
                }
            });

        dataApi.MapGet("/catalog/items", async (HttpContext ctx, string? spiderId, int? limit, CustomerOpenApiService svc, CancellationToken ct) =>
        {
            CustomerAuthContext caller = await svc.AuthenticateCustomerKeyAsync(ExtractCustomerApiKey(ctx), ct).ConfigureAwait(false);
            return Results.Ok(await svc.ExecuteStoredCatalogQueryAsync(caller, spiderId, limit ?? 50, ct).ConfigureAwait(false));
        });

        dataApi.MapPost("/realtime/extract", async (HttpContext ctx, CustomerOpenApiService svc, CancellationToken ct) =>
        {
            CustomerAuthContext caller = await svc.AuthenticateCustomerKeyAsync(ExtractCustomerApiKey(ctx), ct).ConfigureAwait(false);
            byte[] rawBytes = await ReadBoundedCustomerBodyAsync(ctx.Request.Body, ct).ConfigureAwait(false);
            string? idempotencyKey = ctx.Request.Headers["Idempotency-Key"].FirstOrDefault();
            return Results.Ok(await svc.ExecuteRealtimeExtractAsync(caller, rawBytes, idempotencyKey, ct).ConfigureAwait(false));
        });

        dataApi.MapPost("/jobs", async (HttpContext ctx, CustomerOpenApiService svc, CancellationToken ct) =>
        {
            CustomerAuthContext caller = await svc.AuthenticateCustomerKeyAsync(ExtractCustomerApiKey(ctx), ct).ConfigureAwait(false);
            byte[] rawBytes = await ReadBoundedCustomerBodyAsync(ctx.Request.Body, ct).ConfigureAwait(false);
            string? idempotencyKey = ctx.Request.Headers["Idempotency-Key"].FirstOrDefault();
            AsyncJobAcceptedResponseDto accepted = await svc.SubmitAsyncJobAsync(caller, rawBytes, idempotencyKey, ct).ConfigureAwait(false);
            return Results.Accepted(accepted.StatusUrl, accepted);
        });

        dataApi.MapGet("/jobs/{requestId}", async (HttpContext ctx, string requestId, CustomerOpenApiService svc, CancellationToken ct) =>
        {
            CustomerAuthContext caller = await svc.AuthenticateCustomerKeyAsync(ExtractCustomerApiKey(ctx), ct).ConfigureAwait(false);
            return Results.Ok(await svc.GetAsyncJobStatusAsync(caller, requestId, ct).ConfigureAwait(false));
        });

        dataApi.MapGet("/jobs/{requestId}/assets/{referenceId:long}/content", async (HttpContext ctx, string requestId, long referenceId, CustomerOpenApiService svc, CancellationToken ct) =>
        {
            CustomerAuthContext caller = await svc.AuthenticateCustomerKeyAsync(ExtractCustomerApiKey(ctx), ct).ConfigureAwait(false);
            RuntimeAssetContentHandle? handle = await svc.OpenAsyncJobAssetContentAsync(caller, requestId, referenceId, ct).ConfigureAwait(false);
            if (handle is null)
            {
                return ProblemResult(StatusCodes.Status404NotFound, "Not Found", $"Asset reference '{referenceId}' was not found for job '{requestId}'.", ctx.Request.Path);
            }

            await using (handle)
            {
                string safeName = SanitizeDownloadFileName(handle.FileName ?? $"asset-{referenceId}.bin");
                ctx.Response.StatusCode = StatusCodes.Status200OK;
                ctx.Response.ContentType = string.IsNullOrWhiteSpace(handle.ContentType) ? "application/octet-stream" : handle.ContentType;
                ctx.Response.Headers.ContentDisposition = $"attachment; filename=\"{safeName}\"";
                ctx.Response.Headers.XContentTypeOptions = "nosniff";
                ctx.Response.Headers.CacheControl = "no-store";
                if (handle.ContentLength.HasValue)
                {
                    ctx.Response.ContentLength = handle.ContentLength.Value;
                }

                await handle.Stream.CopyToAsync(ctx.Response.Body, ct).ConfigureAwait(false);
                return Results.Empty;
            }
        });

        // P11: Customer-Scoped OpenAPI 3.1 JSON & Scalar UI (structurally excludes /api/platform/v1/* and all secret keys!)
        endpoints.MapGet("/openapi/customer-data-v1.json", async (
            HttpContext ctx,
            string? appId,
            CustomerOpenApiService svc,
            ITokenService tokenService,
            PlatformAuthService authService,
            CancellationToken ct) =>
        {
            try
            {
                string? rawKey = ctx.Request.Headers["X-Maguire-Data-Key"].FirstOrDefault()?.Trim();
                PlatformPrincipal? platformActor = null;

                if (string.IsNullOrWhiteSpace(rawKey))
                {
                    string? authHeader = ctx.Request.Headers.Authorization.FirstOrDefault();
                    if (!string.IsNullOrWhiteSpace(authHeader) &&
                        authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                    {
                        string bearer = authHeader["Bearer ".Length..].Trim();
                        if (!string.IsNullOrWhiteSpace(bearer) &&
                            tokenService.TryValidateToken(bearer, out PlatformPrincipal? parsed) &&
                            parsed is not null)
                        {
                            platformActor = await authService.ResolveActivePrincipalAsync(parsed, ct).ConfigureAwait(false);
                            if (platformActor is null)
                            {
                                return ProblemResult(StatusCodes.Status401Unauthorized, "Unauthorized", "User account is inactive or no longer valid.", ctx.Request.Path);
                            }
                        }
                        else if (!string.IsNullOrWhiteSpace(bearer))
                        {
                            rawKey = bearer;
                        }
                    }
                }

                string json = await svc.BuildCustomerOpenApiDocumentJsonAsync(appId, rawKey, platformActor, ct).ConfigureAwait(false);
                return Results.Text(json, "application/json; charset=utf-8");
            }
            catch (PlatformUnauthorizedException ex)
            {
                return ProblemResult(StatusCodes.Status401Unauthorized, "Unauthorized", ex.Message, ctx.Request.Path);
            }
            catch (PlatformForbiddenException ex)
            {
                return ProblemResult(StatusCodes.Status403Forbidden, "Forbidden", ex.Message, ctx.Request.Path);
            }
            catch (PlatformNotFoundException ex)
            {
                return ProblemResult(StatusCodes.Status404NotFound, "Not Found", ex.Message, ctx.Request.Path);
            }
        });

        endpoints.MapScalarApiReference("/scalar/customer", static (options, _) =>
        {
            options.Title = "Maguire Customer Open Data API (v1)";
            options.OpenApiRoutePattern = "/openapi/customer-data-v1.json";
        });

        return endpoints;
    }

    private static string? ExtractCustomerApiKey(HttpContext ctx)
    {
        string? directHeader = ctx.Request.Headers["X-Maguire-Data-Key"].FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(directHeader))
        {
            return directHeader.Trim();
        }

        string? authHeader = ctx.Request.Headers.Authorization.FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(authHeader) && authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return authHeader["Bearer ".Length..].Trim();
        }

        return null;
    }

    private static async ValueTask<byte[]> ReadBoundedCustomerBodyAsync(Stream body, CancellationToken ct)
    {
        const int maxCustomerBodyBytes = 1024 * 1024;
        using MemoryStream ms = new();
        byte[] buffer = ArrayPool<byte>.Shared.Rent(4096);
        try
        {
            int total = 0;
            while (true)
            {
                int read = await body.ReadAsync(buffer, ct).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                total += read;
                if (total > maxCustomerBodyBytes)
                {
                    throw new PlatformPayloadTooLargeException($"Customer API request body exceeds {maxCustomerBodyBytes} bytes.");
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

    private static async Task<(Stream Stream, string FileName, IDisposable? Cleanup)> OpenPackageUploadStreamAsync(
        HttpContext ctx,
        CancellationToken ct)
    {
        if (ctx.Request.ContentLength is > MaxPackageUploadBytes)
        {
            throw new PlatformPayloadTooLargeException($"Spider package upload exceeds maximum allowed size of {MaxPackageUploadBytes} bytes.");
        }

        if (ctx.Request.HasFormContentType)
        {
            IFormCollection form = await ctx.Request.ReadFormAsync(ct).ConfigureAwait(false);
            IFormFile? file = form.Files.GetFile("file") ?? form.Files.FirstOrDefault();
            if (file is null || file.Length == 0)
            {
                throw new PlatformValidationException("Multipart upload requires a non-empty 'file' part containing the .spider archive.");
            }

            if (file.Length > MaxPackageUploadBytes)
            {
                throw new PlatformPayloadTooLargeException($"Spider package upload exceeds maximum allowed size of {MaxPackageUploadBytes} bytes.");
            }

            Stream s = file.OpenReadStream();
            return (s, SanitizeDownloadFileName(file.FileName), s);
        }

        string headerFileName = ctx.Request.Query["fileName"].FirstOrDefault() ?? "upload.spider";
        return (ctx.Request.Body, SanitizeDownloadFileName(headerFileName), null);
    }

    private static string SanitizeDownloadFileName(string rawName)
    {
        string baseName = Path.GetFileName(rawName.Trim());
        if (string.IsNullOrWhiteSpace(baseName))
        {
            return "file.bin";
        }

        StringBuilder sb = new(baseName.Length);
        foreach (char ch in baseName)
        {
            if (char.IsAsciiLetterOrDigit(ch) || ch is '.' or '-' or '_' or ' ')
            {
                sb.Append(ch);
            }
            else
            {
                sb.Append('_');
            }
        }

        string sanitized = sb.ToString().Trim();
        return string.IsNullOrEmpty(sanitized) ? "file.bin" : sanitized;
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
