// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using XiHan.BasicApp.Maguire.Domain.Entities;
using XiHan.Framework.Persistence.SqlSugar;
using XiHan.Framework.Primitives;

namespace XiHan.BasicApp.Maguire.Infrastructure;

/// <summary>
/// Maguire 运行时覆盖度枚举常量
/// </summary>
public static class MaguireCoverage
{
    /// <summary>
    /// 全部目标运行时均正常响应
    /// </summary>
    public const string Complete = "complete";

    /// <summary>
    /// 部分运行时可达或部分接口受限
    /// </summary>
    public const string Partial = "partial";

    /// <summary>
    /// 目标运行时不可达或未配置启用连接
    /// </summary>
    public const string Unreachable = "unreachable";
}

/// <summary>
/// 单次运行时网关调用的返回包装
/// </summary>
/// <param name="RuntimeCode">目标运行时编码</param>
/// <param name="Coverage">数据覆盖度（complete、partial、unreachable）</param>
/// <param name="HttpStatus">远端 HTTP 状态码（不可达时为 0）</param>
/// <param name="DurationMs">调用耗时毫秒</param>
/// <param name="SampledAtUtc">采样时间（UTC）</param>
/// <param name="Payload">成功时的 JSON 响应体</param>
/// <param name="ErrorMessage">失败或不可达时的诊断信息</param>
public sealed record RuntimeGatewayResponse(
    string RuntimeCode,
    string Coverage,
    int HttpStatus,
    long DurationMs,
    DateTimeOffset SampledAtUtc,
    JsonElement? Payload,
    string? ErrorMessage)
{
    /// <summary>
    /// 远端是否返回 2xx 成功状态
    /// </summary>
    public bool IsSuccess => HttpStatus is >= 200 and < 300;
}

/// <summary>
/// 单次运行时文本或导出响应的包装
/// </summary>
/// <param name="RuntimeCode">目标运行时编码</param>
/// <param name="Coverage">数据覆盖度（complete、partial、unreachable）</param>
/// <param name="HttpStatus">远端 HTTP 状态码（不可达时为 0）</param>
/// <param name="DurationMs">调用耗时毫秒</param>
/// <param name="SampledAtUtc">采样时间（UTC）</param>
/// <param name="ContentType">响应内容类型</param>
/// <param name="FileName">建议下载文件名</param>
/// <param name="Content">文本响应内容</param>
/// <param name="ErrorMessage">失败或不可达时的诊断信息</param>
public sealed record RuntimeGatewayTextResponse(
    string RuntimeCode,
    string Coverage,
    int HttpStatus,
    long DurationMs,
    DateTimeOffset SampledAtUtc,
    string ContentType,
    string? FileName,
    string Content,
    string? ErrorMessage)
{
    /// <summary>
    /// 远端是否返回 2xx 成功状态
    /// </summary>
    public bool IsSuccess => HttpStatus is >= 200 and < 300;
}

/// <summary>
/// 单次运行时二进制响应的包装
/// </summary>
/// <param name="RuntimeCode">目标运行时编码</param>
/// <param name="Coverage">数据覆盖度（complete、partial、unreachable）</param>
/// <param name="HttpStatus">远端 HTTP 状态码（不可达时为 0）</param>
/// <param name="DurationMs">调用耗时毫秒</param>
/// <param name="SampledAtUtc">采样时间（UTC）</param>
/// <param name="ContentType">响应内容类型</param>
/// <param name="FileName">建议下载文件名</param>
/// <param name="Content">二进制响应内容</param>
/// <param name="ErrorMessage">失败或不可达时的诊断信息</param>
public sealed record RuntimeGatewayBinaryResponse(
    string RuntimeCode,
    string Coverage,
    int HttpStatus,
    long DurationMs,
    DateTimeOffset SampledAtUtc,
    string ContentType,
    string? FileName,
    byte[] Content,
    string? ErrorMessage)
{
    /// <summary>
    /// 远端是否返回 2xx 成功状态
    /// </summary>
    public bool IsSuccess => HttpStatus is >= 200 and < 300;
}

/// <summary>
/// Maguire.Host 运行时 HTTP 网关
/// </summary>
/// <remarks>
/// 统一通过具名 <c>HttpClient</c>（<see cref="HttpClientName"/>）调用 Maguire.Host <c>/v1/*</c> 与 <c>/health/ready</c> 接口，执行地址安全校验并显式上报覆盖度，绝不静默伪造零值
/// </remarks>
/// <param name="httpClientFactory">HTTP 客户端工厂</param>
/// <param name="unitOfWork">SqlSugar 工作单元</param>
/// <param name="protector">凭据加密保护器</param>
/// <param name="options">Maguire 模块选项</param>
/// <param name="clock">时间源</param>
/// <param name="logger">日志记录器</param>
public sealed partial class MaguireRuntimeGateway(
    IHttpClientFactory httpClientFactory,
    SqlSugarUnitOfWork unitOfWork,
    MaguireCredentialProtector protector,
    MaguireOptions options,
    TimeProvider clock,
    ILogger<MaguireRuntimeGateway> logger)
{
    /// <summary>
    /// 具名 HTTP 客户端名称
    /// </summary>
    public const string HttpClientName = "MaguireRuntime";

    private static readonly HashSet<string> _blockedHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "metadata.google.internal",
        "metadata.goog",
        "instance-data",
    };

    /// <summary>
    /// 校验运行时基础地址是否安全合法
    /// </summary>
    /// <param name="rawUrl">待校验的地址字符串</param>
    /// <returns>规范化后的地址；非法或命中云元数据地址时返回校验失败</returns>
    public static Result<string> ValidateBaseUrl(string? rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            return InvalidUrl("empty");
        }

        var trimmed = rawUrl.Trim().TrimEnd('/');
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            return InvalidUrl(trimmed);
        }

        // 只允许 http / https，且禁止在地址里嵌入凭据
        if ((uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) || uri.UserInfo.Length > 0)
        {
            return InvalidUrl(trimmed);
        }

        if (_blockedHosts.Contains(uri.Host))
        {
            return InvalidUrl(trimmed);
        }

        if (IPAddress.TryParse(uri.Host, out var ip) && IsBlockedAddress(ip))
        {
            return InvalidUrl(trimmed);
        }

        return trimmed;
    }

    /// <summary>
    /// 为写操作解析目标运行时连接（缺省编码直接失败）
    /// </summary>
    /// <remarks>
    /// 变更操作必须显式指定运行时编码，避免误写入首个启用实例
    /// </remarks>
    /// <param name="runtimeCode">运行时编码（必填）</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <param name="ownerTenantId">可选属主租户标识（为空时不限制）</param>
    /// <returns>匹配的启用中运行时实体；未指定编码、未找到或已停用返回失败</returns>
    public Task<Result<MgRuntimeConnection>> ResolveRuntimeForWriteAsync(string? runtimeCode, CancellationToken cancellationToken, string? ownerTenantId = null)
    {
        if (string.IsNullOrWhiteSpace(runtimeCode))
        {
            return Task.FromResult<Result<MgRuntimeConnection>>(
                Error.Validation(MaguireErrors.ArgumentInvalid, MaguireMessages.ArgumentInvalid, MessageArguments.Of(("field", "runtimeCode"))));
        }

        return ResolveRuntimeAsync(runtimeCode, cancellationToken, ownerTenantId);
    }

    /// <summary>
    /// 按需为相对路径附加 <c>tenantId</c> 查询参数
    /// </summary>
    /// <param name="relativePath">原始相对路径</param>
    /// <param name="targetTenantId">可选目标租户标识</param>
    /// <returns>附加查询参数后的相对路径</returns>
    public static string AppendTenantQuery(string relativePath, string? targetTenantId)
    {
        if (string.IsNullOrWhiteSpace(targetTenantId))
        {
            return relativePath;
        }

        var queryIndex = relativePath.IndexOf('?', StringComparison.Ordinal);
        if (queryIndex >= 0)
        {
            var existingQuery = relativePath[(queryIndex + 1)..];
            foreach (var segment in existingQuery.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var eqIndex = segment.IndexOf('=', StringComparison.Ordinal);
                var key = eqIndex >= 0 ? segment[..eqIndex] : segment;
                if (string.Equals(Uri.UnescapeDataString(key), "tenantId", StringComparison.OrdinalIgnoreCase))
                {
                    return relativePath;
                }
            }

            return $"{relativePath}&tenantId={Uri.EscapeDataString(targetTenantId.Trim())}";
        }

        return $"{relativePath}?tenantId={Uri.EscapeDataString(targetTenantId.Trim())}";
    }

    /// <summary>
    /// 查找目标运行时连接（缺省取首个启用的运行时）
    /// </summary>
    /// <param name="runtimeCode">运行时编码，为空时选取首个启用连接</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <param name="ownerTenantId">可选属主租户标识（为空时不限制）</param>
    /// <returns>匹配的运行时实体；未找到或已停用返回失败</returns>
    public async Task<Result<MgRuntimeConnection>> ResolveRuntimeAsync(string? runtimeCode, CancellationToken cancellationToken, string? ownerTenantId = null)
    {
        var query = MaguireOwnership.FilterReadable(
            unitOfWork.ConnectionFor(typeof(MgRuntimeConnection))
                .Queryable<MgRuntimeConnection>()
                .Where(r => !r.IsDeleted),
            ownerTenantId);

        MgRuntimeConnection? runtime;
        if (!string.IsNullOrWhiteSpace(runtimeCode))
        {
            var code = runtimeCode.Trim();
            runtime = await query.Where(r => r.RuntimeCode == code).FirstAsync(cancellationToken).ConfigureAwait(false);
            if (runtime is null)
            {
                return Error.NotFound(MaguireErrors.RuntimeNotFound, MaguireMessages.RuntimeNotFound, MessageArguments.Of(("code", code)));
            }

            if (!runtime.IsEnabled)
            {
                return Error.Unavailable(MaguireErrors.RuntimeDisabled, MaguireMessages.RuntimeDisabled, MessageArguments.Of(("code", code)));
            }

            return runtime;
        }

        runtime = await query.Where(r => r.IsEnabled).OrderBy(r => r.CreatedAt).FirstAsync(cancellationToken).ConfigureAwait(false);
        if (runtime is null)
        {
            return Error.NotFound(MaguireErrors.RuntimeNotFound, MaguireMessages.RuntimeNotFound, MessageArguments.Of(("code", "default")));
        }

        return runtime;
    }

    /// <summary>
    /// 获取全部启用中的运行时连接
    /// </summary>
    /// <param name="runtimeCode">可选的运行时编码过滤</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <param name="ownerTenantId">可选属主租户标识（为空时不限制）</param>
    /// <returns>启用中的运行时连接列表</returns>
    public async Task<IReadOnlyList<MgRuntimeConnection>> ListEnabledRuntimesAsync(string? runtimeCode, CancellationToken cancellationToken, string? ownerTenantId = null)
    {
        var query = MaguireOwnership.FilterReadable(
            unitOfWork.ConnectionFor(typeof(MgRuntimeConnection))
                .Queryable<MgRuntimeConnection>()
                .Where(r => !r.IsDeleted && r.IsEnabled),
            ownerTenantId);

        if (!string.IsNullOrWhiteSpace(runtimeCode))
        {
            var code = runtimeCode.Trim();
            query = query.Where(r => r.RuntimeCode == code);
        }

        return await query.OrderBy(r => r.RuntimeCode).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 向指定运行时发送纯 HTTP GET 请求
    /// </summary>
    /// <remarks>
    /// 不访问数据库，便于调用方预先解析一次运行时后安全并发发起多个读取请求
    /// </remarks>
    /// <param name="runtime">运行时连接实体</param>
    /// <param name="relativePath">相对路径（如 /v1/capabilities）</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <param name="targetTenantId">可选的目标租户查询参数</param>
    /// <returns>携带覆盖度的网关调用响应</returns>
    public Task<RuntimeGatewayResponse> GetAsync(MgRuntimeConnection runtime, string relativePath, CancellationToken cancellationToken, string? targetTenantId = null)
        => SendAsync(runtime, HttpMethod.Get, AppendTenantQuery(relativePath, targetTenantId), null, null, null, cancellationToken);

    /// <summary>
    /// 向指定运行时发送带 JSON 体的变更请求
    /// </summary>
    /// <param name="runtime">运行时连接实体</param>
    /// <param name="method">HTTP 方法</param>
    /// <param name="relativePath">相对路径</param>
    /// <param name="jsonBody">可选的 JSON 请求体文本</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <param name="targetTenantId">可选的目标租户（仅 GET 附加查询参数）</param>
    /// <param name="timeoutOverrideMs">可选的超时覆盖（毫秒）</param>
    /// <returns>携带覆盖度的网关调用响应</returns>
    public Task<RuntimeGatewayResponse> SendAsync(
        MgRuntimeConnection runtime,
        HttpMethod method,
        string relativePath,
        string? jsonBody,
        CancellationToken cancellationToken,
        string? targetTenantId = null,
        int? timeoutOverrideMs = null)
        => SendAsync(runtime, method, relativePath, jsonBody, targetTenantId, timeoutOverrideMs, cancellationToken);

    /// <summary>
    /// 按运行时编码解析并发送 GET 请求（用于只读查询操作，不伪造空结果）
    /// </summary>
    /// <param name="runtimeCode">可选的运行时编码</param>
    /// <param name="relativePath">相对路径</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <param name="targetTenantId">可选的租户请求头</param>
    /// <param name="ownerTenantId">可选属主租户标识（为空时不限制）</param>
    /// <returns>携带显式覆盖度的网关调用响应</returns>
    public async Task<RuntimeGatewayResponse> QueryRuntimeAsync(string? runtimeCode, string relativePath, CancellationToken cancellationToken, string? targetTenantId = null, string? ownerTenantId = null)
    {
        var resolved = await ResolveRuntimeAsync(runtimeCode, cancellationToken, ownerTenantId).ConfigureAwait(false);
        if (!resolved.TryGetValue(out var runtime))
        {
            return new RuntimeGatewayResponse(
                runtimeCode?.Trim() ?? "none",
                MaguireCoverage.Unreachable,
                0,
                0,
                clock.GetUtcNow(),
                null,
                resolved.Error?.Code ?? MaguireErrors.RuntimeNotFound);
        }

        return await GetAsync(runtime, relativePath, cancellationToken, targetTenantId).ConfigureAwait(false);
    }

    /// <summary>
    /// 按运行时编码解析并读取文本或导出流响应
    /// </summary>
    /// <param name="runtimeCode">可选的运行时编码</param>
    /// <param name="relativePath">相对路径</param>
    /// <param name="accept">期望的 Accept 头</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <param name="targetTenantId">可选目标租户查询参数</param>
    /// <param name="ownerTenantId">可选属主租户标识（为空时不限制）</param>
    /// <returns>文本或导出响应包装</returns>
    public async Task<RuntimeGatewayTextResponse> GetTextAsync(
        string? runtimeCode,
        string relativePath,
        string accept,
        CancellationToken cancellationToken,
        string? targetTenantId = null,
        string? ownerTenantId = null)
    {
        var sampledAt = clock.GetUtcNow();
        var resolved = await ResolveRuntimeAsync(runtimeCode, cancellationToken, ownerTenantId).ConfigureAwait(false);
        if (!resolved.TryGetValue(out var runtime))
        {
            return new RuntimeGatewayTextResponse(
                runtimeCode?.Trim() ?? "none",
                MaguireCoverage.Unreachable,
                0,
                0,
                sampledAt,
                "text/plain",
                null,
                string.Empty,
                resolved.Error?.Code ?? MaguireErrors.RuntimeNotFound);
        }

        var validated = ValidateBaseUrl(runtime.BaseUrl);
        if (!validated.TryGetValue(out var baseUrl))
        {
            return new RuntimeGatewayTextResponse(runtime.RuntimeCode, MaguireCoverage.Unreachable, 0, 0, sampledAt, "text/plain", null, string.Empty, "invalid_base_url");
        }

        var path = relativePath.StartsWith('/') ? relativePath : "/" + relativePath;
        path = AppendTenantQuery(path, targetTenantId);

        using var request = new HttpRequestMessage(HttpMethod.Get, baseUrl + path);
        if (!string.IsNullOrWhiteSpace(accept))
        {
            request.Headers.Accept.ParseAdd(accept);
        }

        if (!AttachAuthHeader(runtime, request, out var authError))
        {
            return new RuntimeGatewayTextResponse(runtime.RuntimeCode, MaguireCoverage.Unreachable, 0, 0, sampledAt, "text/plain", null, string.Empty, authError);
        }

        var timeout = TimeSpan.FromSeconds(Math.Max(options.RuntimeTimeoutSeconds, 30));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        linked.CancelAfter(timeout);

        var watch = Stopwatch.StartNew();
        try
        {
            using var response = await httpClientFactory.CreateClient(HttpClientName)
                .SendAsync(request, HttpCompletionOption.ResponseContentRead, linked.Token)
                .ConfigureAwait(false);
            watch.Stop();

            var body = await response.Content.ReadAsStringAsync(linked.Token).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            var contentType = response.Content.Headers.ContentType?.MediaType ?? "text/plain";
            var fileName = response.Content.Headers.ContentDisposition?.FileNameStar
                ?? response.Content.Headers.ContentDisposition?.FileName?.Trim('"');
            var coverage = response.IsSuccessStatusCode
                ? MaguireCoverage.Complete
                : status is 404 or 405 or 501
                    ? MaguireCoverage.Partial
                    : MaguireCoverage.Unreachable;
            var errorText = response.IsSuccessStatusCode ? null : $"HTTP {status}: {ClipText(body, 256)}";

            return new RuntimeGatewayTextResponse(runtime.RuntimeCode, coverage, status, watch.ElapsedMilliseconds, sampledAt, contentType, fileName, response.IsSuccessStatusCode ? body : string.Empty, errorText);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            watch.Stop();
            LogRuntimeTimeout(logger, runtime.RuntimeCode, path, (int)timeout.TotalMilliseconds);
            return new RuntimeGatewayTextResponse(runtime.RuntimeCode, MaguireCoverage.Unreachable, 0, watch.ElapsedMilliseconds, sampledAt, "text/plain", null, string.Empty, $"Timeout after {(int)timeout.TotalMilliseconds}ms");
        }
        catch (HttpRequestException exception)
        {
            watch.Stop();
            LogRuntimeFailed(logger, exception, runtime.RuntimeCode, path);
            return new RuntimeGatewayTextResponse(runtime.RuntimeCode, MaguireCoverage.Unreachable, 0, watch.ElapsedMilliseconds, sampledAt, "text/plain", null, string.Empty, exception.Message);
        }
    }

    /// <summary>
    /// 获取指定爬虫包版本的内嵌文档索引
    /// </summary>
    /// <param name="runtime">运行时连接实体</param>
    /// <param name="packageId">爬虫包编码</param>
    /// <param name="version">爬虫包版本号</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <param name="targetTenantId">可选目标租户查询参数</param>
    /// <returns>携带覆盖度的文档索引 JSON 响应</returns>
    public Task<RuntimeGatewayResponse> GetPackageDocsAsync(
        MgRuntimeConnection runtime,
        string packageId,
        string version,
        CancellationToken cancellationToken,
        string? targetTenantId = null)
    {
        var path = $"/v1/spiders/{Uri.EscapeDataString(packageId)}/versions/{Uri.EscapeDataString(version)}/docs";
        return GetAsync(runtime, path, cancellationToken, targetTenantId);
    }

    /// <summary>
    /// 获取指定爬虫包版本的单个内嵌文档文件字节流
    /// </summary>
    /// <param name="runtime">运行时连接实体</param>
    /// <param name="packageId">爬虫包编码</param>
    /// <param name="version">爬虫包版本号</param>
    /// <param name="docPath">文档目录内相对路径</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <param name="targetTenantId">可选目标租户查询参数</param>
    /// <returns>携带覆盖度的二进制响应</returns>
    public Task<RuntimeGatewayBinaryResponse> GetPackageDocFileAsync(
        MgRuntimeConnection runtime,
        string packageId,
        string version,
        string docPath,
        CancellationToken cancellationToken,
        string? targetTenantId = null)
    {
        var path = $"/v1/spiders/{Uri.EscapeDataString(packageId)}/versions/{Uri.EscapeDataString(version)}/docs/file?path={Uri.EscapeDataString(docPath)}";
        return GetBinaryAsync(runtime, path, "*/*", cancellationToken, targetTenantId);
    }

    /// <summary>
    /// 向指定运行时发送二进制 GET 请求
    /// </summary>
    /// <param name="runtime">运行时连接实体</param>
    /// <param name="relativePath">相对路径</param>
    /// <param name="accept">期望的 Accept 头</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <param name="targetTenantId">可选目标租户查询参数</param>
    /// <returns>二进制响应包装</returns>
    public async Task<RuntimeGatewayBinaryResponse> GetBinaryAsync(
        MgRuntimeConnection runtime,
        string relativePath,
        string? accept,
        CancellationToken cancellationToken,
        string? targetTenantId = null)
    {
        var sampledAt = clock.GetUtcNow();
        var validated = ValidateBaseUrl(runtime.BaseUrl);
        if (!validated.TryGetValue(out var baseUrl))
        {
            return new RuntimeGatewayBinaryResponse(runtime.RuntimeCode, MaguireCoverage.Unreachable, 0, 0, sampledAt, "application/octet-stream", null, [], "invalid_base_url");
        }

        var path = relativePath.StartsWith('/') ? relativePath : "/" + relativePath;
        path = AppendTenantQuery(path, targetTenantId);

        using var request = new HttpRequestMessage(HttpMethod.Get, baseUrl + path);
        if (!string.IsNullOrWhiteSpace(accept))
        {
            request.Headers.Accept.ParseAdd(accept);
        }

        if (!AttachAuthHeader(runtime, request, out var authError))
        {
            return new RuntimeGatewayBinaryResponse(runtime.RuntimeCode, MaguireCoverage.Unreachable, 0, 0, sampledAt, "application/octet-stream", null, [], authError);
        }

        var timeout = TimeSpan.FromSeconds(Math.Max(options.RuntimeTimeoutSeconds, 30));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        linked.CancelAfter(timeout);

        var watch = Stopwatch.StartNew();
        try
        {
            using var response = await httpClientFactory.CreateClient(HttpClientName)
                .SendAsync(request, HttpCompletionOption.ResponseContentRead, linked.Token)
                .ConfigureAwait(false);
            watch.Stop();

            var status = (int)response.StatusCode;
            var contentType = response.Content.Headers.ContentType?.MediaType ?? "application/octet-stream";
            var fileName = response.Content.Headers.ContentDisposition?.FileNameStar
                ?? response.Content.Headers.ContentDisposition?.FileName?.Trim('"');
            var coverage = response.IsSuccessStatusCode
                ? MaguireCoverage.Complete
                : status is 404 or 405 or 501
                    ? MaguireCoverage.Partial
                    : MaguireCoverage.Unreachable;

            if (!response.IsSuccessStatusCode)
            {
                var errorBody = await response.Content.ReadAsStringAsync(linked.Token).ConfigureAwait(false);
                return new RuntimeGatewayBinaryResponse(runtime.RuntimeCode, coverage, status, watch.ElapsedMilliseconds, sampledAt, contentType, fileName, [], $"HTTP {status}: {ClipText(errorBody, 256)}");
            }

            var bytes = await response.Content.ReadAsByteArrayAsync(linked.Token).ConfigureAwait(false);
            return new RuntimeGatewayBinaryResponse(runtime.RuntimeCode, coverage, status, watch.ElapsedMilliseconds, sampledAt, contentType, fileName, bytes, null);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            watch.Stop();
            LogRuntimeTimeout(logger, runtime.RuntimeCode, path, (int)timeout.TotalMilliseconds);
            return new RuntimeGatewayBinaryResponse(runtime.RuntimeCode, MaguireCoverage.Unreachable, 0, watch.ElapsedMilliseconds, sampledAt, "application/octet-stream", null, [], $"Timeout after {(int)timeout.TotalMilliseconds}ms");
        }
        catch (HttpRequestException exception)
        {
            watch.Stop();
            LogRuntimeFailed(logger, exception, runtime.RuntimeCode, path);
            return new RuntimeGatewayBinaryResponse(runtime.RuntimeCode, MaguireCoverage.Unreachable, 0, watch.ElapsedMilliseconds, sampledAt, "application/octet-stream", null, [], exception.Message);
        }
    }

    /// <summary>
    /// 向指定运行时上传 multipart 二进制文件
    /// </summary>
    /// <param name="runtimeCode">目标运行时编码（必填）</param>
    /// <param name="relativePath">相对路径（含查询参数）</param>
    /// <param name="fieldName">表单文件字段名</param>
    /// <param name="fileName">上传文件名</param>
    /// <param name="content">文件二进制内容</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <param name="ownerTenantId">可选属主租户标识</param>
    /// <returns>上传结果响应</returns>
    public async Task<Result<RuntimeGatewayResponse>> UploadMultipartAsync(
        string? runtimeCode,
        string relativePath,
        string fieldName,
        string fileName,
        byte[] content,
        CancellationToken cancellationToken,
        string? ownerTenantId = null)
    {
        var resolved = await ResolveRuntimeForWriteAsync(runtimeCode, cancellationToken, ownerTenantId).ConfigureAwait(false);
        if (!resolved.TryGetValue(out var runtime))
        {
            return resolved.Error!;
        }

        var sampledAt = clock.GetUtcNow();
        var validated = ValidateBaseUrl(runtime.BaseUrl);
        if (!validated.TryGetValue(out var baseUrl))
        {
            return InvalidUrl(runtime.BaseUrl);
        }

        var path = relativePath.StartsWith('/') ? relativePath : "/" + relativePath;
        using var form = new MultipartFormDataContent();
        using var fileContent = new ByteArrayContent(content);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(fileContent, fieldName, fileName);

        using var request = new HttpRequestMessage(HttpMethod.Post, baseUrl + path) { Content = form };
        request.Headers.Accept.ParseAdd("application/json");
        if (!AttachAuthHeader(runtime, request, out _))
        {
            return Error.Unavailable(MaguireErrors.CredentialUnreadable, MaguireMessages.CredentialUnreadable, MessageArguments.Of(("code", runtime.RuntimeCode)));
        }

        var timeout = TimeSpan.FromSeconds(Math.Max(options.RuntimeTimeoutSeconds, 60));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        linked.CancelAfter(timeout);

        var watch = Stopwatch.StartNew();
        try
        {
            using var response = await httpClientFactory.CreateClient(HttpClientName)
                .SendAsync(request, HttpCompletionOption.ResponseContentRead, linked.Token)
                .ConfigureAwait(false);
            watch.Stop();

            var body = await response.Content.ReadAsStringAsync(linked.Token).ConfigureAwait(false);
            var payload = TryParseJson(body);
            var status = (int)response.StatusCode;
            if (!response.IsSuccessStatusCode)
            {
                var detail = ExtractUpstreamErrorDetail(payload);
                if (!string.IsNullOrWhiteSpace(detail))
                {
                    return Error.Unavailable(
                        MaguireErrors.RuntimeRequestFailed,
                        MaguireMessages.RuntimeRequestFailedWithDetail,
                        MessageArguments.Of(("code", runtime.RuntimeCode), ("status", status), ("detail", detail)));
                }

                return Error.Unavailable(
                    MaguireErrors.RuntimeRequestFailed,
                    MaguireMessages.RuntimeRequestFailed,
                    MessageArguments.Of(("code", runtime.RuntimeCode), ("status", status)));
            }

            return new RuntimeGatewayResponse(runtime.RuntimeCode, MaguireCoverage.Complete, status, watch.ElapsedMilliseconds, sampledAt, payload, null);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            watch.Stop();
            LogRuntimeTimeout(logger, runtime.RuntimeCode, path, (int)timeout.TotalMilliseconds);
            return Error.Unavailable(
                MaguireErrors.RuntimeUnreachable,
                MaguireMessages.RuntimeUnreachable,
                MessageArguments.Of(("code", runtime.RuntimeCode), ("reason", $"Timeout after {(int)timeout.TotalMilliseconds}ms")));
        }
        catch (HttpRequestException exception)
        {
            watch.Stop();
            LogRuntimeFailed(logger, exception, runtime.RuntimeCode, path);
            return Error.Unavailable(
                MaguireErrors.RuntimeUnreachable,
                MaguireMessages.RuntimeUnreachable,
                MessageArguments.Of(("code", runtime.RuntimeCode), ("reason", exception.Message)));
        }
    }

    /// <summary>
    /// 按运行时编码解析并发送写操作请求，未指定编码时直接失败
    /// </summary>
    /// <param name="runtimeCode">目标运行时编码（必填）</param>
    /// <param name="method">HTTP 方法</param>
    /// <param name="relativePath">相对路径</param>
    /// <param name="jsonBody">可选的 JSON 请求体</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <param name="targetTenantId">可选的目标租户（仅 GET 附加查询参数）</param>
    /// <param name="ownerTenantId">可选属主租户标识（为空时不限制）</param>
    /// <returns>成功时的网关响应，失败时返回明确的校验或不可用错误</returns>
    public async Task<Result<RuntimeGatewayResponse>> MutateRuntimeAsync(
        string? runtimeCode,
        HttpMethod method,
        string relativePath,
        string? jsonBody,
        CancellationToken cancellationToken,
        string? targetTenantId = null,
        string? ownerTenantId = null)
    {
        var resolved = await ResolveRuntimeForWriteAsync(runtimeCode, cancellationToken, ownerTenantId).ConfigureAwait(false);
        if (!resolved.TryGetValue(out var runtime))
        {
            return resolved.Error!;
        }

        var response = await SendAsync(runtime, method, relativePath, jsonBody, targetTenantId, null, cancellationToken).ConfigureAwait(false);
        if (response.HttpStatus == 0)
        {
            return Error.Unavailable(
                MaguireErrors.RuntimeUnreachable,
                MaguireMessages.RuntimeUnreachable,
                MessageArguments.Of(("code", runtime.RuntimeCode), ("reason", response.ErrorMessage ?? "unreachable")));
        }

        if (!response.IsSuccess)
        {
            var detail = ExtractUpstreamErrorDetail(response.Payload);
            if (!string.IsNullOrWhiteSpace(detail))
            {
                return Error.Unavailable(
                    MaguireErrors.RuntimeRequestFailed,
                    MaguireMessages.RuntimeRequestFailedWithDetail,
                    MessageArguments.Of(("code", runtime.RuntimeCode), ("status", response.HttpStatus), ("detail", detail)));
            }

            return Error.Unavailable(
                MaguireErrors.RuntimeRequestFailed,
                MaguireMessages.RuntimeRequestFailed,
                MessageArguments.Of(("code", runtime.RuntimeCode), ("status", response.HttpStatus)));
        }

        return response;
    }

    private static string? ExtractUpstreamErrorDetail(JsonElement? payload)
    {
        if (payload is not { ValueKind: JsonValueKind.Object } obj)
        {
            return null;
        }

        var detail = MaguireJsonHelpers.ReadString(obj, "detail", "error", "message", "title");
        if (string.IsNullOrWhiteSpace(detail))
        {
            return null;
        }

        var sanitized = System.Text.RegularExpressions.Regex.Replace(
            detail.Trim(),
            @"(?:[A-Za-z]:\\|/(?:Users|home|var|tmp|opt|etc|app|private)/)[^\s'""]+",
            "<path>");
        return sanitized.Length <= 240 ? sanitized : sanitized[..240];
    }

    /// <summary>
    /// 聚合多个运行时的覆盖度结论
    /// </summary>
    /// <param name="coverages">各运行时覆盖度列表</param>
    /// <returns>聚合后的整体覆盖度</returns>
    public static string CombineCoverage(IReadOnlyCollection<string> coverages)
    {
        if (coverages.Count == 0)
        {
            return MaguireCoverage.Unreachable;
        }

        var completeCount = coverages.Count(static c => string.Equals(c, MaguireCoverage.Complete, StringComparison.Ordinal));
        if (completeCount == coverages.Count)
        {
            return MaguireCoverage.Complete;
        }

        var unreachableCount = coverages.Count(static c => string.Equals(c, MaguireCoverage.Unreachable, StringComparison.Ordinal));
        return unreachableCount == coverages.Count ? MaguireCoverage.Unreachable : MaguireCoverage.Partial;
    }

    /// <summary>
    /// 执行底层 HTTP 调用并解析 JSON 响应
    /// </summary>
    /// <param name="runtime">运行时连接实体</param>
    /// <param name="method">HTTP 方法</param>
    /// <param name="relativePath">相对路径</param>
    /// <param name="jsonBody">可选 JSON 体</param>
    /// <param name="targetTenantId">可选租户标识（仅 GET 附加查询参数）</param>
    /// <param name="timeoutOverrideMs">可选超时覆盖</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>网关调用响应</returns>
    private async Task<RuntimeGatewayResponse> SendAsync(
        MgRuntimeConnection runtime,
        HttpMethod method,
        string relativePath,
        string? jsonBody,
        string? targetTenantId,
        int? timeoutOverrideMs,
        CancellationToken cancellationToken)
    {
        var sampledAt = clock.GetUtcNow();
        var validated = ValidateBaseUrl(runtime.BaseUrl);
        if (!validated.TryGetValue(out var baseUrl))
        {
            return new RuntimeGatewayResponse(runtime.RuntimeCode, MaguireCoverage.Unreachable, 0, 0, sampledAt, null, "invalid_base_url");
        }

        var path = relativePath.StartsWith('/') ? relativePath : "/" + relativePath;
        if (method == HttpMethod.Get)
        {
            path = AppendTenantQuery(path, targetTenantId);
        }

        using var request = new HttpRequestMessage(method, baseUrl + path);
        request.Headers.Accept.ParseAdd("application/json");

        // 按连接配置的鉴权方式附加解密后的凭据，解密失败时拒绝发送
        if (!AttachAuthHeader(runtime, request, out var authError))
        {
            return new RuntimeGatewayResponse(runtime.RuntimeCode, MaguireCoverage.Unreachable, 0, 0, sampledAt, null, authError);
        }

        if (jsonBody is not null)
        {
            request.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
        }

        var timeout = timeoutOverrideMs is > 0
            ? TimeSpan.FromMilliseconds(Math.Min(timeoutOverrideMs.Value, 120_000))
            : TimeSpan.FromSeconds(options.RuntimeTimeoutSeconds);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        linked.CancelAfter(timeout);

        var watch = Stopwatch.StartNew();
        try
        {
            using var response = await httpClientFactory.CreateClient(HttpClientName)
                .SendAsync(request, HttpCompletionOption.ResponseContentRead, linked.Token)
                .ConfigureAwait(false);
            watch.Stop();

            var body = await response.Content.ReadAsStringAsync(linked.Token).ConfigureAwait(false);
            JsonElement? payload = TryParseJson(body);
            var status = (int)response.StatusCode;
            var coverage = response.IsSuccessStatusCode
                ? MaguireCoverage.Complete
                : status is 404 or 405 or 501
                    ? MaguireCoverage.Partial
                    : MaguireCoverage.Unreachable;
            var errorText = response.IsSuccessStatusCode ? null : $"HTTP {status}: {ClipText(body, 256)}";

            return new RuntimeGatewayResponse(runtime.RuntimeCode, coverage, status, watch.ElapsedMilliseconds, sampledAt, payload, errorText);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            watch.Stop();
            LogRuntimeTimeout(logger, runtime.RuntimeCode, path, (int)timeout.TotalMilliseconds);
            return new RuntimeGatewayResponse(runtime.RuntimeCode, MaguireCoverage.Unreachable, 0, watch.ElapsedMilliseconds, sampledAt, null, $"Timeout after {(int)timeout.TotalMilliseconds}ms");
        }
        catch (HttpRequestException exception)
        {
            watch.Stop();
            LogRuntimeFailed(logger, exception, runtime.RuntimeCode, path);
            return new RuntimeGatewayResponse(runtime.RuntimeCode, MaguireCoverage.Unreachable, 0, watch.ElapsedMilliseconds, sampledAt, null, exception.Message);
        }
    }

    /// <summary>
    /// 按鉴权类型附加请求头
    /// </summary>
    /// <param name="runtime">运行时连接实体</param>
    /// <param name="request">HTTP 请求消息</param>
    /// <param name="error">失败时的错误描述</param>
    /// <returns>附加成功或无需鉴权返回真</returns>
    private bool AttachAuthHeader(MgRuntimeConnection runtime, HttpRequestMessage request, out string? error)
    {
        error = null;
        if (string.Equals(runtime.AuthKind, "none", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(runtime.AuthKind))
        {
            return true;
        }

        if (!protector.TryUnprotect(runtime.EncryptedCredential, out var secret) || string.IsNullOrWhiteSpace(secret))
        {
            error = "credential_unreadable";
            return false;
        }

        if (string.Equals(runtime.AuthKind, "bearer", StringComparison.OrdinalIgnoreCase))
        {
            request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {secret}");
            return true;
        }

        if (string.Equals(runtime.AuthKind, "apikey", StringComparison.OrdinalIgnoreCase))
        {
            request.Headers.TryAddWithoutValidation("X-Maguire-Api-Key", secret);
            return true;
        }

        error = "unsupported_auth_kind";
        return false;
    }

    /// <summary>
    /// 判断 IP 地址是否命中元数据或未指定黑名单
    /// </summary>
    /// <param name="address">待检查的 IP 地址</param>
    /// <returns>禁止访问返回真</returns>
    private static bool IsBlockedAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IPAddress.Any.Equals(address) || IPAddress.IPv6Any.Equals(address) || IPAddress.None.Equals(address))
        {
            return true;
        }

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var bytes = address.GetAddressBytes();
            // 禁止 0.0.0.0/8 未指定网段与 169.254.0.0/16 云元数据/链路本地网段
            return bytes[0] == 0 || (bytes[0] == 169 && bytes[1] == 254);
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (address.IsIPv6LinkLocal)
            {
                return true;
            }

            // AWS IPv6 IMDS fd00:ec2::254
            var bytes = address.GetAddressBytes();
            return bytes[0] == 0xfd && bytes[1] == 0x00 && bytes[2] == 0x0e && bytes[3] == 0xc2;
        }

        return false;
    }

    /// <summary>
    /// 尝试解析文本为独立的 JSON 元素
    /// </summary>
    /// <param name="text">响应文本</param>
    /// <returns>成功返回克隆后的元素，失败返回空</returns>
    private static JsonElement? TryParseJson(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// 截断诊断文本至指定长度
    /// </summary>
    /// <param name="text">原始文本</param>
    /// <param name="maxLength">最大长度</param>
    /// <returns>截断后的文本</returns>
    private static string ClipText(string? text, int maxLength)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        return text.Length <= maxLength ? text : text[..maxLength];
    }

    /// <summary>
    /// 构造运行时地址非法的校验错误
    /// </summary>
    /// <param name="value">非法地址值</param>
    /// <returns>校验错误</returns>
    private static Error InvalidUrl(string value)
        => Error.Validation(MaguireErrors.RuntimeUrlInvalid, MaguireMessages.RuntimeUrlInvalid, MessageArguments.Of(("url", value)));

    /// <summary>
    /// 记录运行时请求超时日志
    /// </summary>
    /// <param name="logger">日志记录器</param>
    /// <param name="runtimeCode">运行时编码</param>
    /// <param name="path">请求路径</param>
    /// <param name="timeoutMs">超时毫秒</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Maguire runtime '{RuntimeCode}' timed out on '{Path}' after {TimeoutMs}ms.")]
    private static partial void LogRuntimeTimeout(ILogger logger, string runtimeCode, string path, int timeoutMs);

    /// <summary>
    /// 记录运行时请求异常日志
    /// </summary>
    /// <param name="logger">日志记录器</param>
    /// <param name="exception">异常实例</param>
    /// <param name="runtimeCode">运行时编码</param>
    /// <param name="path">请求路径</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Maguire runtime '{RuntimeCode}' request failed on '{Path}'.")]
    private static partial void LogRuntimeFailed(ILogger logger, Exception exception, string runtimeCode, string path);
}
