using System.Globalization;
using System.Text;
using System.Text.Json;
using Maguire.Platform.Application.Contracts;
using Maguire.Platform.Application.Ports;
using Maguire.Platform.Domain.Entities;
using Maguire.Platform.Domain.Security;

namespace Maguire.Platform.Application.Services;

public sealed class BusinessResultQueryAndExportService(
    IPlatformRepository repository,
    IEcommerceResultRepository ecommerceRepository)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<PagedPlatformResult<EcommerceProductSnapshot>> QueryProductsAsync(
        PlatformPrincipal actor,
        string? requestedTenantId,
        string? category,
        string? sku,
        decimal? minPrice,
        decimal? maxPrice,
        bool? inStock,
        int page = 1,
        int pageSize = 50,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.ResultsRead);
        string tenantId = PlatformAuthorization.ResolveAuthorizedTenant(actor, requestedTenantId);

        ProductQueryFilter filter = new(
            TenantId: tenantId,
            Category: string.IsNullOrWhiteSpace(category) ? null : category.Trim(),
            Sku: string.IsNullOrWhiteSpace(sku) ? null : sku.Trim(),
            MinPrice: minPrice,
            MaxPrice: maxPrice,
            InStock: inStock,
            Page: Math.Max(1, page),
            PageSize: Math.Clamp(pageSize, 1, 500));

        return await ecommerceRepository.QueryProductsAsync(filter, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<EcommercePriceHistory>> ListPriceHistoryAsync(
        PlatformPrincipal actor,
        string? requestedTenantId,
        string sku,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.ResultsRead);
        string tenantId = PlatformAuthorization.ResolveAuthorizedTenant(actor, requestedTenantId);
        return await ecommerceRepository.ListPriceHistoryAsync(tenantId, sku.Trim(), ct).ConfigureAwait(false);
    }

    public string AuthorizeExport(PlatformPrincipal actor, string? requestedTenantId)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.ResultsExport);
        return PlatformAuthorization.ResolveAuthorizedTenant(actor, requestedTenantId);
    }

    public async Task<long> ExportProductsToStreamAsync(
        PlatformPrincipal actor,
        string? requestedTenantId,
        string? category,
        string format,
        Stream destination,
        CancellationToken ct = default)
    {
        string tenantId = AuthorizeExport(actor, requestedTenantId);

        bool isNdjson = string.Equals(format, "ndjson", StringComparison.OrdinalIgnoreCase);
        ProductQueryFilter filter = new(
            TenantId: tenantId,
            Category: string.IsNullOrWhiteSpace(category) ? null : category.Trim(),
            Page: 1,
            PageSize: 500);

        await using StreamWriter writer = new(destination, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), bufferSize: 16384, leaveOpen: true);

        if (!isNdjson)
        {
            await writer.WriteLineAsync("sku,title,category,price,currency,in_stock,spec_asset_sha256,last_run_id,revision,collected_at_utc").ConfigureAwait(false);
        }

        long exportedCount = 0;
        await foreach (EcommerceProductSnapshot item in ecommerceRepository.StreamProductsForExportAsync(filter, ct).ConfigureAwait(false))
        {
            if (isNdjson)
            {
                string json = JsonSerializer.Serialize(item, JsonOptions);
                await writer.WriteLineAsync(json).ConfigureAwait(false);
            }
            else
            {
                string line = string.Join(',',
                    EscapeCsv(item.Sku),
                    EscapeCsv(item.Title),
                    EscapeCsv(item.Category),
                    item.Price.ToString("0.00", CultureInfo.InvariantCulture),
                    EscapeCsv(item.Currency),
                    item.InStock ? "true" : "false",
                    EscapeCsv(item.SpecAssetSha256),
                    EscapeCsv(item.LastRunId),
                    item.Revision.ToString(CultureInfo.InvariantCulture),
                    EscapeCsv(item.CollectedAtUtc.ToString("O", CultureInfo.InvariantCulture)));
                await writer.WriteLineAsync(line).ConfigureAwait(false);
            }

            exportedCount++;
        }

        await writer.FlushAsync(ct).ConfigureAwait(false);

        await PlatformAuthorization.WriteAuditAsync(
            repository,
            actor,
            tenantId,
            action: "ecommerce.export",
            resourceType: "ecommerce_product_snapshot",
            resourceId: category ?? "all",
            detail: new { Format = isNdjson ? "ndjson" : "csv", ExportedCount = exportedCount, Category = category },
            ct: ct).ConfigureAwait(false);

        return exportedCount;
    }

    public Task<IReadOnlyList<OperationAuditEntry>> ListAuditLogsAsync(
        PlatformPrincipal actor,
        string? requestedTenantId,
        int limit = 100,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.AuditRead);
        string? filterTenant = PlatformAuthorization.ResolveAuthorizedTenantFilter(actor, requestedTenantId);

        return repository.ListAuditEntriesAsync(filterTenant, Math.Clamp(limit, 1, 500), ct);
    }

    private static string EscapeCsv(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "\"\"";
        }

        string sanitized = value;
        string trimmedStart = value.TrimStart(' ');
        if (trimmedStart.Length > 0 &&
            trimmedStart[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
        {
            sanitized = $"'{value}";
        }
        else if (value[0] is '\t' or '\r')
        {
            sanitized = $"'{value}";
        }

        if (sanitized.Contains('"') || sanitized.Contains(',') || sanitized.Contains('\n') || sanitized.Contains('\r'))
        {
            return $"\"{sanitized.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
        }

        return sanitized;
    }
}
