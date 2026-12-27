// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using SqlSugar;
using XiHan.BasicApp.Contracts;
using XiHan.BasicApp.Contracts.Entities;
using XiHan.BasicApp.Runtime.Persistence;
using XiHan.Framework.Primitives;

namespace XiHan.BasicApp.Maguire.Infrastructure;

/// <summary>
/// Maguire 控制平面租户属主判定辅助
/// </summary>
public static class MaguireOwnership
{
    /// <summary>
    /// 解析当前调用的属主租户标识
    /// </summary>
    /// <param name="context">调用上下文</param>
    /// <returns>租户 ID；平台主体返回 <see cref="TenantIds.Platform"/></returns>
    public static string OwnerOf(InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var owner = SideRows.SideOf(context);
        return string.IsNullOrWhiteSpace(owner) ? TenantIds.Platform : owner;
    }

    /// <summary>
    /// 判断实体是否归属于当前调用方（写操作校验）
    /// </summary>
    /// <param name="entity">带属主租户的实体</param>
    /// <param name="context">调用上下文</param>
    /// <returns>属主完全匹配返回真</returns>
    public static bool IsOwnedBy(IOwnedByTenant entity, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(entity);
        return string.Equals(entity.OwnerTenantId, OwnerOf(context), StringComparison.Ordinal);
    }

    /// <summary>
    /// 判断实体是否可由当前调用方读取（自身或平台共享）
    /// </summary>
    /// <param name="entity">带属主租户的实体</param>
    /// <param name="context">调用上下文</param>
    /// <returns>归属于当前调用方或平台返回真</returns>
    public static bool CanRead(IOwnedByTenant entity, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(entity);
        var owner = OwnerOf(context);
        return string.Equals(entity.OwnerTenantId, owner, StringComparison.Ordinal)
            || string.Equals(entity.OwnerTenantId, TenantIds.Platform, StringComparison.Ordinal);
    }

    /// <summary>
    /// 为查询追加「当前属主或平台」的过滤条件
    /// </summary>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <param name="query">查询对象</param>
    /// <param name="ownerTenantId">可选属主租户 ID（为空时不加过滤）</param>
    /// <returns>追加过滤后的查询</returns>
    public static ISugarQueryable<TEntity> FilterReadable<TEntity>(ISugarQueryable<TEntity> query, string? ownerTenantId)
        where TEntity : class, IOwnedByTenant, new()
    {
        ArgumentNullException.ThrowIfNull(query);
        if (string.IsNullOrWhiteSpace(ownerTenantId))
        {
            return query;
        }

        var owner = ownerTenantId.Trim();
        return TenantIds.IsPlatform(owner)
            ? query.Where(e => e.OwnerTenantId == TenantIds.Platform)
            : query.Where(e => e.OwnerTenantId == TenantIds.Platform || e.OwnerTenantId == owner);
    }
}
