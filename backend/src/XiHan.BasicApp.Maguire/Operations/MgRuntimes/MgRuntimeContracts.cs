// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.ComponentModel.DataAnnotations;
using XiHan.BasicApp.Maguire.Domain.Entities;

namespace XiHan.BasicApp.Maguire.Operations.MgRuntimes;

/// <summary>
/// 运行时连接列表与详情响应
/// </summary>
/// <param name="Id">主键</param>
/// <param name="RuntimeCode">运行时唯一编码</param>
/// <param name="Name">显示名称</param>
/// <param name="BaseUrl">运行时基础地址</param>
/// <param name="AuthKind">鉴权方式</param>
/// <param name="HasCredential">是否已配置加密凭据</param>
/// <param name="IsEnabled">是否启用</param>
/// <param name="DbEngine">运行时数据库引擎</param>
/// <param name="SchemaVersion">架构版本</param>
/// <param name="LastHealthState">最近健康状态</param>
/// <param name="CapabilitiesJson">能力声明 JSON</param>
/// <param name="LastTestedAtUtc">最近探活时间（UTC）</param>
/// <param name="ConcurrencyStamp">并发戳</param>
/// <param name="CreatedAt">创建时间（UTC）</param>
/// <param name="ModifiedAt">修改时间（UTC）</param>
public sealed record MgRuntimeResponse(
    Guid Id,
    string RuntimeCode,
    string Name,
    string BaseUrl,
    string AuthKind,
    bool HasCredential,
    bool IsEnabled,
    string? DbEngine,
    string? SchemaVersion,
    string LastHealthState,
    string? CapabilitiesJson,
    DateTimeOffset? LastTestedAtUtc,
    string ConcurrencyStamp,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ModifiedAt)
{
    /// <summary>
    /// 从运行时实体投影响应
    /// </summary>
    /// <param name="entity">运行时连接实体</param>
    /// <returns>脱敏后的运行时响应</returns>
    public static MgRuntimeResponse From(MgRuntimeConnection entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        return new MgRuntimeResponse(
            entity.Id,
            entity.RuntimeCode,
            entity.Name,
            entity.BaseUrl,
            entity.AuthKind,
            !string.IsNullOrWhiteSpace(entity.EncryptedCredential),
            entity.IsEnabled,
            entity.DbEngine,
            entity.SchemaVersion,
            entity.LastHealthState,
            entity.CapabilitiesJson,
            entity.LastTestedAtUtc,
            entity.ConcurrencyStamp,
            entity.CreatedAt,
            entity.ModifiedAt);
    }
}

/// <summary>
/// 新建运行时连接请求
/// </summary>
/// <param name="RuntimeCode">运行时唯一编码</param>
/// <param name="Name">显示名称</param>
/// <param name="BaseUrl">运行时基础地址</param>
/// <param name="AuthKind">鉴权方式（none、bearer、apikey）</param>
/// <param name="Credential">明文凭据（落库前加密）</param>
/// <param name="IsEnabled">是否启用</param>
public sealed record CreateMgRuntimeRequest(
    [Required, StringLength(64, MinimumLength = 1)] string RuntimeCode,
    [Required, StringLength(128, MinimumLength = 1)] string Name,
    [Required, StringLength(512, MinimumLength = 1)] string BaseUrl,
    [StringLength(32)] string AuthKind = "none",
    [StringLength(2048)] string? Credential = null,
    bool IsEnabled = true);

/// <summary>
/// 更新运行时连接请求
/// </summary>
/// <param name="Id">运行时主键</param>
/// <param name="Name">显示名称</param>
/// <param name="BaseUrl">运行时基础地址</param>
/// <param name="AuthKind">鉴权方式（none、bearer、apikey）</param>
/// <param name="Credential">新凭据明文（为空且未清除时保留原凭据）</param>
/// <param name="ClearCredential">是否清除已保存的凭据</param>
/// <param name="IsEnabled">是否启用</param>
public sealed record UpdateMgRuntimeRequest(
    Guid Id,
    [Required, StringLength(128, MinimumLength = 1)] string Name,
    [Required, StringLength(512, MinimumLength = 1)] string BaseUrl,
    [StringLength(32)] string AuthKind = "none",
    [StringLength(2048)] string? Credential = null,
    bool ClearCredential = false,
    bool IsEnabled = true);

/// <summary>
/// 运行时主键请求
/// </summary>
/// <param name="Id">运行时主键</param>
public sealed record MgRuntimeIdRequest(Guid Id);

/// <summary>
/// 运行时删除响应
/// </summary>
/// <param name="Id">已删除的运行时主键</param>
/// <param name="Deleted">是否成功删除</param>
public sealed record MgRuntimeDeleteResponse(Guid Id, bool Deleted);

/// <summary>
/// 运行时连通性测试响应
/// </summary>
/// <param name="Id">运行时主键</param>
/// <param name="RuntimeCode">运行时编码</param>
/// <param name="HealthState">探活健康状态</param>
/// <param name="Coverage">探活覆盖度</param>
/// <param name="HttpStatus">远端 HTTP 状态码</param>
/// <param name="LatencyMs">探活耗时毫秒</param>
/// <param name="DbEngine">探测到的数据库引擎</param>
/// <param name="SchemaVersion">探测到的架构版本</param>
/// <param name="CapabilitiesJson">能力声明 JSON</param>
/// <param name="ErrorMessage">探活失败诊断信息</param>
/// <param name="TestedAtUtc">探活时间（UTC）</param>
public sealed record MgRuntimeTestResponse(
    Guid Id,
    string RuntimeCode,
    string HealthState,
    string Coverage,
    int HttpStatus,
    long LatencyMs,
    string? DbEngine,
    string? SchemaVersion,
    string? CapabilitiesJson,
    string? ErrorMessage,
    DateTimeOffset TestedAtUtc);
