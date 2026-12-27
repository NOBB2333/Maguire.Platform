// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.ComponentModel.DataAnnotations;
using System.Text.Json;

namespace XiHan.BasicApp.Maguire.Operations.MgResults;

/// <summary>
/// 采集结果列表查询请求
/// </summary>
/// <param name="RunId">目标运行标识</param>
/// <param name="RuntimeCode">可选运行时编码</param>
/// <param name="ItemType">保留字段（运行时不支持按数据类型服务端筛选）</param>
/// <param name="Cursor">游标分页令牌</param>
/// <param name="Limit">单页条数（1–200）</param>
/// <param name="TargetTenantId">可选目标租户</param>
/// <param name="BusinessKey">可选业务键过滤</param>
public sealed record MgResultsListRequest(
    [Required, StringLength(128, MinimumLength = 1)] string RunId,
    [StringLength(64)] string? RuntimeCode = null,
    [StringLength(128)] string? ItemType = null,
    [StringLength(256)] string? Cursor = null,
    [Range(1, 200)] int Limit = 50,
    [StringLength(64)] string? TargetTenantId = null,
    [StringLength(256)] string? BusinessKey = null);

/// <summary>
/// 采集结果列表响应
/// </summary>
/// <param name="RuntimeCode">运行时编码</param>
/// <param name="RunId">运行标识</param>
/// <param name="Coverage">数据覆盖度</param>
/// <param name="HttpStatus">远端状态码</param>
/// <param name="SampledAtUtc">采样时间（UTC）</param>
/// <param name="Data">结果记录 JSON</param>
/// <param name="ErrorMessage">失败诊断信息</param>
public sealed record MgResultsListResponse(
    string RuntimeCode,
    string RunId,
    string Coverage,
    int HttpStatus,
    DateTimeOffset SampledAtUtc,
    JsonElement? Data,
    string? ErrorMessage);

/// <summary>
/// 运行关联资产查询请求
/// </summary>
/// <param name="RunId">目标运行标识</param>
/// <param name="RuntimeCode">可选运行时编码</param>
/// <param name="Cursor">游标分页令牌</param>
/// <param name="Limit">单页条数（1–200）</param>
/// <param name="TargetTenantId">可选目标租户</param>
public sealed record MgRunAssetsRequest(
    [Required, StringLength(128, MinimumLength = 1)] string RunId,
    [StringLength(64)] string? RuntimeCode = null,
    [StringLength(256)] string? Cursor = null,
    [Range(1, 200)] int Limit = 50,
    [StringLength(64)] string? TargetTenantId = null);

/// <summary>
/// 运行关联资产响应
/// </summary>
/// <param name="RuntimeCode">运行时编码</param>
/// <param name="RunId">运行标识</param>
/// <param name="Coverage">数据覆盖度</param>
/// <param name="HttpStatus">远端状态码</param>
/// <param name="SampledAtUtc">采样时间（UTC）</param>
/// <param name="Data">脱敏后的资产引用列表 JSON</param>
/// <param name="ErrorMessage">失败诊断信息</param>
public sealed record MgRunAssetsResponse(
    string RuntimeCode,
    string RunId,
    string Coverage,
    int HttpStatus,
    DateTimeOffset SampledAtUtc,
    JsonElement? Data,
    string? ErrorMessage);
