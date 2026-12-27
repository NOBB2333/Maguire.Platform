// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.ComponentModel.DataAnnotations;
using XiHan.BasicApp.Maguire.Domain.Entities;

namespace XiHan.BasicApp.Maguire.Operations.MgClients;

/// <summary>
/// 开放服务客户响应
/// </summary>
/// <param name="Id">主键</param>
/// <param name="ClientCode">客户编码</param>
/// <param name="Name">客户名称</param>
/// <param name="ContactEmail">联系邮箱</param>
/// <param name="BillingPlan">计费套餐</param>
/// <param name="IsActive">是否启用</param>
/// <param name="Notes">备注</param>
/// <param name="ConcurrencyStamp">并发戳</param>
/// <param name="CreatedAt">创建时间</param>
/// <param name="ModifiedAt">修改时间</param>
public sealed record MgApiClientResponse(
    Guid Id,
    string ClientCode,
    string Name,
    string? ContactEmail,
    string BillingPlan,
    bool IsActive,
    string? Notes,
    string ConcurrencyStamp,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ModifiedAt)
{
    /// <summary>
    /// 从实体投影客户响应
    /// </summary>
    /// <param name="entity">客户实体</param>
    /// <returns>客户响应</returns>
    public static MgApiClientResponse From(MgApiClient entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        return new MgApiClientResponse(
            entity.Id,
            entity.ClientCode,
            entity.Name,
            entity.ContactEmail,
            entity.BillingPlan,
            entity.IsActive,
            entity.Notes,
            entity.ConcurrencyStamp,
            entity.CreatedAt,
            entity.ModifiedAt);
    }
}

/// <summary>
/// 新建客户请求
/// </summary>
/// <param name="ClientCode">客户唯一编码</param>
/// <param name="Name">客户名称</param>
/// <param name="ContactEmail">联系邮箱</param>
/// <param name="BillingPlan">计费套餐</param>
/// <param name="IsActive">是否启用</param>
/// <param name="Notes">备注</param>
public sealed record CreateMgApiClientRequest(
    [Required, StringLength(64, MinimumLength = 1)] string ClientCode,
    [Required, StringLength(128, MinimumLength = 1)] string Name,
    [StringLength(256)] string? ContactEmail = null,
    [StringLength(64)] string BillingPlan = "standard",
    bool IsActive = true,
    [StringLength(512)] string? Notes = null);

/// <summary>
/// 更新客户请求
/// </summary>
/// <param name="Id">客户主键</param>
/// <param name="Name">客户名称</param>
/// <param name="ContactEmail">联系邮箱</param>
/// <param name="BillingPlan">计费套餐</param>
/// <param name="IsActive">是否启用</param>
/// <param name="Notes">备注</param>
public sealed record UpdateMgApiClientRequest(
    Guid Id,
    [Required, StringLength(128, MinimumLength = 1)] string Name,
    [StringLength(256)] string? ContactEmail = null,
    [StringLength(64)] string BillingPlan = "standard",
    bool IsActive = true,
    [StringLength(512)] string? Notes = null);

/// <summary>
/// 客户应用查询请求
/// </summary>
/// <param name="ClientId">可选客户主键过滤</param>
/// <param name="RuntimeCode">可选运行时编码过滤</param>
public sealed record MgApiAppsListRequest(
    Guid? ClientId = null,
    [StringLength(64)] string? RuntimeCode = null);

/// <summary>
/// 客户应用响应
/// </summary>
/// <param name="Id">应用主键</param>
/// <param name="ClientId">所属客户主键</param>
/// <param name="AppCode">应用编码</param>
/// <param name="Name">应用名称</param>
/// <param name="RuntimeCode">默认运行时编码</param>
/// <param name="TargetTenantId">目标运行时租户</param>
/// <param name="CallbackWebhookUrl">异步回调地址</param>
/// <param name="IsActive">是否启用</param>
/// <param name="ConcurrencyStamp">并发戳</param>
/// <param name="CreatedAt">创建时间</param>
/// <param name="ModifiedAt">修改时间</param>
public sealed record MgApiAppResponse(
    Guid Id,
    Guid ClientId,
    string AppCode,
    string Name,
    string RuntimeCode,
    string TargetTenantId,
    string? CallbackWebhookUrl,
    bool IsActive,
    string ConcurrencyStamp,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ModifiedAt)
{
    /// <summary>
    /// 从实体投影应用响应
    /// </summary>
    /// <param name="entity">应用实体</param>
    /// <returns>应用响应</returns>
    public static MgApiAppResponse From(MgApiApplication entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        return new MgApiAppResponse(
            entity.Id,
            entity.ClientId,
            entity.AppCode,
            entity.Name,
            entity.RuntimeCode,
            entity.TargetTenantId,
            entity.CallbackWebhookUrl,
            entity.IsActive,
            entity.ConcurrencyStamp,
            entity.CreatedAt,
            entity.ModifiedAt);
    }
}

/// <summary>
/// 客户应用列表响应
/// </summary>
/// <param name="Items">应用列表</param>
public sealed record MgApiAppsListResponse(IReadOnlyList<MgApiAppResponse> Items);

/// <summary>
/// 新建客户应用请求
/// </summary>
/// <param name="ClientId">所属客户主键</param>
/// <param name="AppCode">应用编码</param>
/// <param name="Name">应用名称</param>
/// <param name="RuntimeCode">默认运行时编码</param>
/// <param name="TargetTenantId">目标租户标识</param>
/// <param name="CallbackWebhookUrl">可选异步回调地址</param>
/// <param name="IsActive">是否启用</param>
public sealed record CreateMgApiAppRequest(
    Guid ClientId,
    [Required, StringLength(64, MinimumLength = 1)] string AppCode,
    [Required, StringLength(128, MinimumLength = 1)] string Name,
    [Required, StringLength(64, MinimumLength = 1)] string RuntimeCode,
    [StringLength(64)] string TargetTenantId = "default",
    [StringLength(512)] string? CallbackWebhookUrl = null,
    bool IsActive = true);

/// <summary>
/// 更新客户应用请求
/// </summary>
/// <param name="Id">应用主键</param>
/// <param name="Name">应用名称</param>
/// <param name="RuntimeCode">默认运行时编码</param>
/// <param name="TargetTenantId">目标租户标识</param>
/// <param name="CallbackWebhookUrl">可选异步回调地址</param>
/// <param name="IsActive">是否启用</param>
public sealed record UpdateMgApiAppRequest(
    Guid Id,
    [Required, StringLength(128, MinimumLength = 1)] string Name,
    [Required, StringLength(64, MinimumLength = 1)] string RuntimeCode,
    [StringLength(64)] string TargetTenantId = "default",
    [StringLength(512)] string? CallbackWebhookUrl = null,
    bool IsActive = true);

/// <summary>
/// API 密钥列表查询请求
/// </summary>
/// <param name="AppId">可选应用主键过滤</param>
/// <param name="IncludeRevoked">是否包含已吊销密钥</param>
public sealed record MgApiKeysListRequest(Guid? AppId = null, bool IncludeRevoked = true);

/// <summary>
/// API 密钥脱敏元数据响应
/// </summary>
/// <param name="Id">密钥主键</param>
/// <param name="AppId">所属应用主键</param>
/// <param name="Name">密钥名称</param>
/// <param name="KeyPrefix">可见前缀</param>
/// <param name="ExpiresAtUtc">过期时间</param>
/// <param name="RevokedAtUtc">吊销时间</param>
/// <param name="RotatedFromKeyId">轮换来源密钥主键</param>
/// <param name="LastUsedAtUtc">最近使用时间</param>
/// <param name="IsActive">当前是否有效</param>
/// <param name="CreatedAt">创建时间</param>
public sealed record MgApiKeyResponse(
    Guid Id,
    Guid AppId,
    string Name,
    string KeyPrefix,
    DateTimeOffset? ExpiresAtUtc,
    DateTimeOffset? RevokedAtUtc,
    Guid? RotatedFromKeyId,
    DateTimeOffset? LastUsedAtUtc,
    bool IsActive,
    DateTimeOffset CreatedAt)
{
    /// <summary>
    /// 从实体投影脱敏密钥响应
    /// </summary>
    /// <param name="entity">密钥实体</param>
    /// <param name="nowUtc">当前 UTC 时间</param>
    /// <returns>不含明文与哈希的密钥响应</returns>
    public static MgApiKeyResponse From(MgApiKey entity, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(entity);
        var active = entity.RevokedAtUtc is null && (entity.ExpiresAtUtc is null || entity.ExpiresAtUtc > nowUtc);
        return new MgApiKeyResponse(
            entity.Id,
            entity.AppId,
            entity.Name,
            entity.KeyPrefix,
            entity.ExpiresAtUtc,
            entity.RevokedAtUtc,
            entity.RotatedFromKeyId,
            entity.LastUsedAtUtc,
            active,
            entity.CreatedAt);
    }
}

/// <summary>
/// API 密钥列表响应
/// </summary>
/// <param name="Items">密钥列表</param>
public sealed record MgApiKeysListResponse(IReadOnlyList<MgApiKeyResponse> Items);

/// <summary>
/// 签发新 API 密钥请求
/// </summary>
/// <param name="AppId">所属应用主键</param>
/// <param name="Name">密钥显示名称</param>
/// <param name="ExpiresInDays">有效天数（为空表示永不过期）</param>
public sealed record CreateMgApiKeyRequest(
    Guid AppId,
    [Required, StringLength(128, MinimumLength = 1)] string Name,
    [Range(1, 3650)] int? ExpiresInDays = null);

/// <summary>
/// 轮换 API 密钥请求
/// </summary>
/// <param name="KeyId">待轮换的旧密钥主键</param>
/// <param name="NewName">新密钥名称（为空则沿用旧名）</param>
/// <param name="ExpiresInDays">新密钥有效天数</param>
public sealed record RotateMgApiKeyRequest(
    Guid KeyId,
    [StringLength(128)] string? NewName = null,
    [Range(1, 3650)] int? ExpiresInDays = null);

/// <summary>
/// 密钥主键请求
/// </summary>
/// <param name="KeyId">密钥主键</param>
public sealed record MgApiKeyIdRequest(Guid KeyId);

/// <summary>
/// 密钥签发或轮换响应（一次性返回明文密钥）
/// </summary>
/// <param name="Key">新签发的密钥元数据</param>
/// <param name="PlaintextKey">一次性明文密钥，关闭后无法再次查看</param>
public sealed record MgApiKeyIssuedResponse(MgApiKeyResponse Key, string PlaintextKey);

/// <summary>
/// 应用服务授权查询请求
/// </summary>
/// <param name="AppId">可选应用主键过滤</param>
/// <param name="ServiceBindingId">可选服务绑定主键过滤</param>
public sealed record MgApiGrantsListRequest(Guid? AppId = null, Guid? ServiceBindingId = null);

/// <summary>
/// 应用服务授权与配额响应
/// </summary>
/// <param name="Id">授权主键</param>
/// <param name="AppId">应用主键</param>
/// <param name="ServiceBindingId">服务绑定主键</param>
/// <param name="RpmLimit">每分钟请求限制</param>
/// <param name="DailyQuota">日配额上限</param>
/// <param name="MonthlyQuota">月配额上限</param>
/// <param name="QuotaTimeZone">配额时区</param>
/// <param name="BillOnFailure">失败是否计费</param>
/// <param name="AllowedTenantsJson">允许租户 JSON 数组</param>
/// <param name="IsEnabled">是否启用</param>
/// <param name="CreatedAt">创建时间</param>
/// <param name="ModifiedAt">修改时间</param>
public sealed record MgApiGrantResponse(
    Guid Id,
    Guid AppId,
    Guid ServiceBindingId,
    int RpmLimit,
    long DailyQuota,
    long MonthlyQuota,
    string QuotaTimeZone,
    bool BillOnFailure,
    string AllowedTenantsJson,
    bool IsEnabled,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ModifiedAt)
{
    /// <summary>
    /// 从实体投影授权响应
    /// </summary>
    /// <param name="entity">授权实体</param>
    /// <returns>授权响应</returns>
    public static MgApiGrantResponse From(MgApiGrant entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        return new MgApiGrantResponse(
            entity.Id,
            entity.AppId,
            entity.ServiceBindingId,
            entity.RpmLimit,
            entity.DailyQuota,
            entity.MonthlyQuota,
            entity.QuotaTimeZone,
            entity.BillOnFailure,
            entity.AllowedTenantsJson,
            entity.IsEnabled,
            entity.CreatedAt,
            entity.ModifiedAt);
    }
}

/// <summary>
/// 授权列表响应
/// </summary>
/// <param name="Items">授权列表</param>
public sealed record MgApiGrantsListResponse(IReadOnlyList<MgApiGrantResponse> Items);

/// <summary>
/// 新增或更新应用服务授权请求
/// </summary>
/// <param name="AppId">应用主键</param>
/// <param name="ServiceBindingId">服务绑定主键</param>
/// <param name="RpmLimit">每分钟请求限制</param>
/// <param name="DailyQuota">日配额上限</param>
/// <param name="MonthlyQuota">月配额上限</param>
/// <param name="QuotaTimeZone">配额时区</param>
/// <param name="BillOnFailure">失败是否计费</param>
/// <param name="AllowedTenantsJson">允许租户 JSON 数组</param>
/// <param name="IsEnabled">是否启用</param>
public sealed record UpsertMgApiGrantRequest(
    Guid AppId,
    Guid ServiceBindingId,
    [Range(1, 1000000)] int RpmLimit = 60,
    [Range(1, long.MaxValue)] long DailyQuota = 10_000,
    [Range(1, long.MaxValue)] long MonthlyQuota = 200_000,
    [StringLength(64)] string QuotaTimeZone = "UTC",
    bool BillOnFailure = false,
    string AllowedTenantsJson = "[]",
    bool IsEnabled = true);
