using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Maguire.Abstractions.Models;
using Maguire.Sdk;

namespace Maguire.Platform.Solutions.Ecommerce;

/// <summary>
/// Multi-layer dynamic e-commerce catalog spider (<c>WP11</c> / <c>F09</c>):
/// 1. <c>catalog.crawl</c>: authenticates session, follows dynamic <c>nextCursor</c> pagination across pages,
///    and emits <c>product.collect</c> child operations.
/// 2. <c>product.collect</c>: executes post-admission HMAC-SHA256 signed SKU fetch, downloads specification sheet
///    as an inline verified CAS asset, emits typed <see cref="EcommerceProductDto"/> result, and emits
///    <c>ecommerce.product.collected</c> domain event for Outbox -> Platform Webhook delivery.
/// 3. <c>sku.quote</c>: ad-hoc single-SKU real-time quote operation.
/// </summary>
[Spider("ecommerce-catalog")]
public sealed class EcommerceCatalogSpider : Spider
{
    [SpiderOperation("catalog.crawl", IsOpenApi = true, IsRetryable = true, Description = "Crawls paginated category catalog and fans out product collection tasks.")]
    public async ValueTask<CatalogPageSummaryDto> CrawlCatalogAsync(
        CatalogCrawlInput input,
        SpiderContext context,
        CancellationToken ct)
    {
        string baseUri = input.BaseUri.TrimEnd('/');
        string signingSecret = await ResolveRequiredSecretAsync(context, input.SecretRef, ct).ConfigureAwait(false);
        await EnsureSessionCookieAsync(baseUri, signingSecret, context, ct).ConfigureAwait(false);
        string? sessionCookie = await context.Session.GetCookieAsync("ecom_sid", ct).ConfigureAwait(false);

        int pageSize = input.PageSize <= 0 ? 2 : input.PageSize;
        string cursorQuery = string.IsNullOrWhiteSpace(input.Cursor)
            ? string.Empty
            : $"&cursor={Uri.EscapeDataString(input.Cursor)}";
        string catalogUrl = $"{baseUri}/api/ecom/catalog?category={Uri.EscapeDataString(input.Category)}{cursorQuery}&pageSize={pageSize}";

        RequestTarget target = RequestTarget.ForSource(
            context.DefaultSourceId,
            catalogUrl,
            context.Session.Id,
            context.DefaultAuthorizationScope);

        CatalogPagePayload page;
        using (SpiderResponse resp = await context.Http.SendAsync(
            target,
            builder =>
            {
                builder.WithMethod("GET");
                if (!string.IsNullOrWhiteSpace(sessionCookie))
                {
                    builder.WithHeader("Cookie", $"ecom_sid={sessionCookie}");
                }
            },
            ct).ConfigureAwait(false))
        {
            if (resp.StatusCode != 200)
            {
                throw new HttpRequestException($"Catalog page fetch failed with HTTP {resp.StatusCode} for {catalogUrl}.");
            }

            page = await resp.ReadJsonAsync<CatalogPagePayload>(ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Catalog page payload deserialized to null.");
        }

        foreach (CatalogSkuEntry item in page.Items)
        {
            await context.EmitOperationAsync(
                "product.collect",
                new ProductCollectInput(baseUri, item.Sku, input.SecretRef),
                businessKey: item.Sku,
                retryPolicy: new RetryPolicy(2, TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(150)),
                cancellationToken: ct).ConfigureAwait(false);
        }

        if (!string.IsNullOrWhiteSpace(page.NextCursor))
        {
            await context.EmitOperationAsync(
                "catalog.crawl",
                new CatalogCrawlInput(baseUri, input.Category, pageSize, page.NextCursor, input.SecretRef),
                businessKey: $"{input.Category}:cursor:{page.NextCursor}",
                cancellationToken: ct).ConfigureAwait(false);
        }

        CatalogPageSummaryDto summary = new(
            Category: page.Category,
            Cursor: input.Cursor ?? "start",
            NextCursor: page.NextCursor,
            QueuedProducts: page.Items.Count);
        await context.EmitResultAsync(summary, businessKey: $"{input.Category}:{input.Cursor ?? "start"}", cancellationToken: ct)
            .ConfigureAwait(false);

        return summary;
    }

    [SpiderOperation("product.collect", IsOpenApi = true, IsRetryable = true, Description = "Collects signed product details and spec sheet asset, emitting result and webhook domain event.")]
    public async ValueTask<EcommerceProductDto> CollectProductAsync(
        ProductCollectInput input,
        SpiderContext context,
        CancellationToken ct)
    {
        string baseUri = input.BaseUri.TrimEnd('/');
        string signingSecret = await ResolveRequiredSecretAsync(context, input.SecretRef, ct).ConfigureAwait(false);
        await EnsureSessionCookieAsync(baseUri, signingSecret, context, ct).ConfigureAwait(false);
        string? sessionCookie = await context.Session.GetCookieAsync("ecom_sid", ct).ConfigureAwait(false);

        string itemPath = $"/api/ecom/item/{Uri.EscapeDataString(input.Sku)}";
        string itemUrl = $"{baseUri}{itemPath}";
        RequestTarget itemTarget = RequestTarget.ForSource(
            context.DefaultSourceId,
            itemUrl,
            context.Session.Id,
            context.DefaultAuthorizationScope);

        EcommerceItemPayload item;
        using (SpiderResponse itemResp = await context.Http.SendAsync(
            itemTarget,
            builder =>
            {
                // Sign strictly AFTER ResourceGovernor admission so short-lived timestamps never expire while queued!
                string ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
                string sig = ComputeHmacSha256Hex(signingSecret, ts, itemPath);
                builder.WithMethod("GET")
                    .WithRetryPolicy(RetryPolicy.None)
                    .WithHeader("X-Ecom-Timestamp", ts)
                    .WithHeader("X-Ecom-Signature", sig);
                if (!string.IsNullOrWhiteSpace(sessionCookie))
                {
                    builder.WithHeader("Cookie", $"ecom_sid={sessionCookie}");
                }
            },
            ct).ConfigureAwait(false))
        {
            if (itemResp.StatusCode != 200)
            {
                throw new HttpRequestException($"Product fetch failed for '{input.Sku}' with HTTP {itemResp.StatusCode}.");
            }

            item = await itemResp.ReadJsonAsync<EcommerceItemPayload>(ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"Product payload was empty for '{input.Sku}'.");
        }

        string specUrl = $"{baseUri}/api/ecom/spec/{Uri.EscapeDataString(input.Sku)}.txt";
        RequestTarget specTarget = RequestTarget.ForSource(
            context.DefaultSourceId,
            specUrl,
            context.Session.Id,
            context.DefaultAuthorizationScope);

        ReadOnlyMemory<byte> specBytes;
        using (SpiderResponse specResp = await context.Http.SendAsync(
            new RequestSpec("GET", new Uri(specUrl, UriKind.Absolute), specTarget),
            ct).ConfigureAwait(false))
        {
            if (specResp.StatusCode != 200)
            {
                throw new HttpRequestException($"Spec download failed for '{input.Sku}' with HTTP {specResp.StatusCode}.");
            }

            specBytes = await specResp.ReadBytesAsync(cancellationToken: ct).ConfigureAwait(false);
        }

        string specSha256 = Convert.ToHexStringLower(SHA256.HashData(specBytes.Span));
        await context.EmitAssetContentAsync(
            specBytes,
            "text/plain",
            $"{input.Sku}.txt",
            businessKey: input.Sku,
            cancellationToken: ct).ConfigureAwait(false);

        DateTimeOffset collectedAt = DateTimeOffset.UtcNow;
        EcommerceProductDto dto = new(
            Sku: item.Sku,
            Title: item.Title,
            Category: item.Category,
            Price: item.Price,
            Currency: item.Currency,
            InStock: item.InStock,
            SpecSha256: specSha256);

        await context.EmitResultAsync(dto, businessKey: item.Sku, cancellationToken: ct).ConfigureAwait(false);

        EcommerceProductCollectedEvent domainEvent = new(
            TenantId: context.TenantId.Value,
            RunId: context.RunId.ToString(),
            Sku: item.Sku,
            Title: item.Title,
            Category: item.Category,
            Price: item.Price,
            Currency: item.Currency,
            InStock: item.InStock,
            SpecSha256: specSha256,
            CollectedAtUtc: collectedAt);

        await context.EmitEventAsync("ecommerce.product.collected", domainEvent, cancellationToken: ct).ConfigureAwait(false);
        return dto;
    }

    [SpiderOperation("sku.quote", IsOpenApi = true, IsRetryable = true, Description = "Performs an ad-hoc signed real-time quote lookup for a single SKU.")]
    public async ValueTask<EcommerceProductDto> QuoteSkuAsync(
        ProductCollectInput input,
        SpiderContext context,
        CancellationToken ct)
    {
        string baseUri = input.BaseUri.TrimEnd('/');
        string signingSecret = await ResolveRequiredSecretAsync(context, input.SecretRef, ct).ConfigureAwait(false);
        await EnsureSessionCookieAsync(baseUri, signingSecret, context, ct).ConfigureAwait(false);
        string? sessionCookie = await context.Session.GetCookieAsync("ecom_sid", ct).ConfigureAwait(false);

        string itemPath = $"/api/ecom/item/{Uri.EscapeDataString(input.Sku)}";
        string itemUrl = $"{baseUri}{itemPath}";
        RequestTarget itemTarget = RequestTarget.ForSource(
            context.DefaultSourceId,
            itemUrl,
            context.Session.Id,
            context.DefaultAuthorizationScope);

        using SpiderResponse resp = await context.Http.SendAsync(
            itemTarget,
            builder =>
            {
                string ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
                string sig = ComputeHmacSha256Hex(signingSecret, ts, itemPath);
                builder.WithMethod("GET")
                    .WithRetryPolicy(RetryPolicy.None)
                    .WithHeader("X-Ecom-Timestamp", ts)
                    .WithHeader("X-Ecom-Signature", sig);
                if (!string.IsNullOrWhiteSpace(sessionCookie))
                {
                    builder.WithHeader("Cookie", $"ecom_sid={sessionCookie}");
                }
            },
            ct).ConfigureAwait(false);

        if (resp.StatusCode != 200)
        {
            throw new HttpRequestException($"Quote lookup failed for '{input.Sku}' with HTTP {resp.StatusCode}.");
        }

        EcommerceItemPayload item = await resp.ReadJsonAsync<EcommerceItemPayload>(ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Quote payload was empty for '{input.Sku}'.");

        EcommerceProductDto dto = new(item.Sku, item.Title, item.Category, item.Price, item.Currency, item.InStock, string.Empty);
        await context.EmitResultAsync(dto, businessKey: item.Sku, cancellationToken: ct).ConfigureAwait(false);
        return dto;
    }

    private static async ValueTask EnsureSessionCookieAsync(
        string baseUri,
        string signingSecret,
        SpiderContext context,
        CancellationToken ct)
    {
        string? existing = await context.Session.GetCookieAsync("ecom_sid", ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(existing))
        {
            return;
        }

        string sessionUrl = $"{baseUri}/api/ecom/session";
        RequestTarget loginTarget = RequestTarget.ForSource(
            context.DefaultSourceId,
            sessionUrl,
            context.Session.Id,
            context.DefaultAuthorizationScope);

        using SpiderResponse loginResp = await context.Http.SendAsync(
            loginTarget,
            builder =>
            {
                string ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
                string sig = ComputeHmacSha256Hex(signingSecret, ts, "/api/ecom/session");
                builder.WithMethod("POST")
                    .WithHeader("X-Ecom-Timestamp", ts)
                    .WithHeader("X-Ecom-Signature", sig)
                    .WithBody(RequestBodySpec.FromUtf8Json("{\"client\":\"ecommerce-catalog\"}"u8.ToArray()));
            },
            ct).ConfigureAwait(false);

        if (loginResp.StatusCode != 200)
        {
            throw new HttpRequestException($"Storefront session login failed with HTTP {loginResp.StatusCode}.");
        }

        if (loginResp.Headers.TryGetValue("Set-Cookie", out IReadOnlyList<string>? setCookies))
        {
            foreach (string cookie in setCookies)
            {
                string[] parts = cookie.Split(';', 2)[0].Split('=', 2);
                if (parts.Length == 2)
                {
                    await context.Session.SetCookieAsync(parts[0].Trim(), parts[1].Trim(), ct).ConfigureAwait(false);
                }
            }
        }
    }

    private static async ValueTask<string> ResolveRequiredSecretAsync(
        SpiderContext context,
        string? secretRef,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(secretRef))
        {
            throw new InvalidOperationException(
                "Storefront secretRef was not provided in task input; bind an AuthorizedDataSource with a vaulted secret.");
        }

        string? resolved = await context.ResolveSecretAsync(secretRef.Trim(), ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(resolved))
        {
            throw new InvalidOperationException(
                $"Storefront signing credential for secretRef '{secretRef}' could not be resolved from the tenant secret vault.");
        }

        return resolved;
    }

    public static string ComputeHmacSha256Hex(string secret, string timestampMs, string path)
    {
        byte[] key = Encoding.UTF8.GetBytes(secret);
        byte[] msg = Encoding.UTF8.GetBytes($"{timestampMs}:{path}");
        using IncrementalHash hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, key);
        hmac.AppendData(msg);
        Span<byte> mac = stackalloc byte[32];
        hmac.GetHashAndReset(mac);
        return Convert.ToHexStringLower(mac);
    }
}

public sealed record CatalogCrawlInput(
    string BaseUri,
    string Category,
    int PageSize = 2,
    string? Cursor = null,
    string? SecretRef = null);

public sealed record ProductCollectInput(
    string BaseUri,
    string Sku,
    string? SecretRef = null);

public sealed record CatalogSkuEntry(string Sku, string Title, string Category);

public sealed record CatalogPagePayload(
    string Category,
    IReadOnlyList<CatalogSkuEntry> Items,
    string? NextCursor);

public sealed record CatalogPageSummaryDto(
    string Category,
    string Cursor,
    string? NextCursor,
    int QueuedProducts);

public sealed record EcommerceItemPayload(
    string Sku,
    string Title,
    string Category,
    decimal Price,
    string Currency,
    bool InStock);

public sealed record EcommerceProductDto(
    string Sku,
    string Title,
    string Category,
    decimal Price,
    string Currency,
    bool InStock,
    string SpecSha256);

public sealed record EcommerceProductCollectedEvent(
    string TenantId,
    string RunId,
    string Sku,
    string Title,
    string Category,
    decimal Price,
    string Currency,
    bool InStock,
    string SpecSha256,
    DateTimeOffset CollectedAtUtc);
