// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.ComponentModel.DataAnnotations;
using System.Text.Json;

namespace XiHan.BasicApp.Maguire.Operations.MgSpiders;

/// <summary>
/// 爬虫目录查询请求
/// </summary>
/// <param name="RuntimeCode">可选运行时编码</param>
/// <param name="PackageId">可选爬虫包标识过滤</param>
/// <param name="TargetTenantId">可选目标租户</param>
public sealed record MgSpidersListRequest(
    [StringLength(64)] string? RuntimeCode = null,
    [StringLength(128)] string? PackageId = null,
    [StringLength(64)] string? TargetTenantId = null);

/// <summary>
/// 爬虫目录响应
/// </summary>
/// <param name="RuntimeCode">目标运行时编码</param>
/// <param name="Coverage">数据覆盖度</param>
/// <param name="HttpStatus">远端状态码</param>
/// <param name="SampledAtUtc">采样时间（UTC）</param>
/// <param name="Data">远端返回的爬虫列表 JSON</param>
/// <param name="ErrorMessage">失败或不可达诊断</param>
public sealed record MgSpidersListResponse(
    string RuntimeCode,
    string Coverage,
    int HttpStatus,
    DateTimeOffset SampledAtUtc,
    JsonElement? Data,
    string? ErrorMessage);

/// <summary>
/// 爬虫操作定义查询请求
/// </summary>
/// <param name="SpiderId">爬虫唯一标识</param>
/// <param name="RuntimeCode">可选运行时编码</param>
/// <param name="Version">可选爬虫版本</param>
/// <param name="TargetTenantId">可选目标租户</param>
public sealed record MgSpiderOperationsRequest(
    [Required, StringLength(128, MinimumLength = 1)] string SpiderId,
    [StringLength(64)] string? RuntimeCode = null,
    [StringLength(64)] string? Version = null,
    [StringLength(64)] string? TargetTenantId = null);

/// <summary>
/// 爬虫操作定义响应
/// </summary>
/// <param name="RuntimeCode">目标运行时编码</param>
/// <param name="SpiderId">爬虫标识</param>
/// <param name="Coverage">数据覆盖度</param>
/// <param name="HttpStatus">远端状态码</param>
/// <param name="SampledAtUtc">采样时间（UTC）</param>
/// <param name="Data">远端返回的操作列表 JSON</param>
/// <param name="ErrorMessage">失败或不可达诊断</param>
public sealed record MgSpiderOperationsResponse(
    string RuntimeCode,
    string SpiderId,
    string Coverage,
    int HttpStatus,
    DateTimeOffset SampledAtUtc,
    JsonElement? Data,
    string? ErrorMessage);
