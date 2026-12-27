// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.ComponentModel.DataAnnotations;
using XiHan.BasicApp.Maguire.Domain.Entities;

namespace XiHan.BasicApp.Maguire.Operations.MgDatasources;

/// <summary>
/// 数据源与白名单策略响应
/// </summary>
/// <param name="Id">主键</param>
/// <param name="RuntimeCode">所属运行时编码</param>
/// <param name="SourceCode">数据源编码</param>
/// <param name="Name">数据源名称</param>
/// <param name="AllowedDomainsJson">域名白名单 JSON 数组</param>
/// <param name="SecretRef">运行时密钥引用</param>
/// <param name="MaxConcurrency">最大并发度</param>
/// <param name="PolicyRevision">策略修订版本号</param>
/// <param name="IsActive">是否启用</param>
/// <param name="ConcurrencyStamp">并发戳</param>
/// <param name="CreatedAt">创建时间</param>
/// <param name="ModifiedAt">修改时间</param>
public sealed record MgDataSourceResponse(
    Guid Id,
    string RuntimeCode,
    string SourceCode,
    string Name,
    string AllowedDomainsJson,
    string? SecretRef,
    int MaxConcurrency,
    int PolicyRevision,
    bool IsActive,
    string ConcurrencyStamp,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ModifiedAt)
{
    /// <summary>
    /// 从实体投影数据源响应
    /// </summary>
    /// <param name="entity">数据源实体</param>
    /// <returns>数据源响应</returns>
    public static MgDataSourceResponse From(MgDataSource entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        return new MgDataSourceResponse(
            entity.Id,
            entity.RuntimeCode,
            entity.SourceCode,
            entity.Name,
            entity.AllowedDomainsJson,
            entity.SecretRef,
            entity.MaxConcurrency,
            entity.PolicyRevision,
            entity.IsActive,
            entity.ConcurrencyStamp,
            entity.CreatedAt,
            entity.ModifiedAt);
    }
}

/// <summary>
/// 新建数据源请求
/// </summary>
/// <param name="RuntimeCode">运行时编码</param>
/// <param name="SourceCode">数据源编码</param>
/// <param name="Name">显示名称</param>
/// <param name="AllowedDomainsJson">域名白名单 JSON 数组</param>
/// <param name="SecretRef">运行时密钥引用</param>
/// <param name="MaxConcurrency">最大并发度（1–10000）</param>
/// <param name="IsActive">是否启用</param>
public sealed record CreateMgDataSourceRequest(
    [Required, StringLength(64, MinimumLength = 1)] string RuntimeCode,
    [Required, StringLength(64, MinimumLength = 1)] string SourceCode,
    [Required, StringLength(128, MinimumLength = 1)] string Name,
    string AllowedDomainsJson = "[]",
    [StringLength(128)] string? SecretRef = null,
    [Range(1, 10000)] int MaxConcurrency = 8,
    bool IsActive = true);

/// <summary>
/// 更新数据源请求
/// </summary>
/// <param name="Id">数据源主键</param>
/// <param name="Name">显示名称</param>
/// <param name="AllowedDomainsJson">域名白名单 JSON 数组</param>
/// <param name="SecretRef">运行时密钥引用</param>
/// <param name="MaxConcurrency">最大并发度（1–10000）</param>
/// <param name="IsActive">是否启用</param>
public sealed record UpdateMgDataSourceRequest(
    Guid Id,
    [Required, StringLength(128, MinimumLength = 1)] string Name,
    string AllowedDomainsJson = "[]",
    [StringLength(128)] string? SecretRef = null,
    [Range(1, 10000)] int MaxConcurrency = 8,
    bool IsActive = true);

/// <summary>
/// 数据源主键请求
/// </summary>
/// <param name="Id">数据源主键</param>
public sealed record MgDataSourceIdRequest(Guid Id);

/// <summary>
/// 数据源删除响应
/// </summary>
/// <param name="Id">已删除的数据源主键</param>
/// <param name="Deleted">是否删除成功</param>
public sealed record MgDataSourceDeleteResponse(Guid Id, bool Deleted);
