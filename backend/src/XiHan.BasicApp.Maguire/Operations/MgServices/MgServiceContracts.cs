// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;
using XiHan.BasicApp.Maguire.Domain.Entities;

namespace XiHan.BasicApp.Maguire.Operations.MgServices;

/// <summary>
/// 开放数据服务绑定响应
/// </summary>
/// <param name="Id">主键</param>
/// <param name="EndpointCode">对外端点编码</param>
/// <param name="Version">版本号</param>
/// <param name="DisplayName">显示名称</param>
/// <param name="Mode">执行模式（StoredQuery、RealtimeInvoke、AsyncJob）</param>
/// <param name="RuntimeCode">目标运行时编码</param>
/// <param name="SpiderId">爬虫标识</param>
/// <param name="SpiderVersion">爬虫版本</param>
/// <param name="OperationName">操作名称</param>
/// <param name="DataSourceCode">数据源编码</param>
/// <param name="DataScopeJson">数据范围 JSON</param>
/// <param name="FieldProjectionJson">字段投影 JSON</param>
/// <param name="InputTemplateJson">输入映射模板 JSON</param>
/// <param name="TimeoutMs">超时时间（毫秒）</param>
/// <param name="IsEnabled">是否启用</param>
/// <param name="ConcurrencyStamp">并发戳</param>
/// <param name="CreatedAt">创建时间</param>
/// <param name="ModifiedAt">修改时间</param>
public sealed record MgServiceBindingResponse(
    Guid Id,
    string EndpointCode,
    string Version,
    string DisplayName,
    string Mode,
    string RuntimeCode,
    string SpiderId,
    string? SpiderVersion,
    string OperationName,
    string? DataSourceCode,
    string DataScopeJson,
    string FieldProjectionJson,
    string InputTemplateJson,
    int TimeoutMs,
    bool IsEnabled,
    string ConcurrencyStamp,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ModifiedAt)
{
    /// <summary>
    /// 从实体投影服务绑定响应
    /// </summary>
    /// <param name="entity">服务绑定实体</param>
    /// <returns>服务绑定响应</returns>
    public static MgServiceBindingResponse From(MgServiceBinding entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        return new MgServiceBindingResponse(
            entity.Id,
            entity.EndpointCode,
            entity.Version,
            entity.DisplayName,
            entity.Mode,
            entity.RuntimeCode,
            entity.SpiderId,
            entity.SpiderVersion,
            entity.OperationName,
            entity.DataSourceCode,
            entity.DataScopeJson,
            entity.FieldProjectionJson,
            entity.InputTemplateJson,
            entity.TimeoutMs,
            entity.IsEnabled,
            entity.ConcurrencyStamp,
            entity.CreatedAt,
            entity.ModifiedAt);
    }
}

/// <summary>
/// 新建开放数据服务绑定请求
/// </summary>
/// <param name="EndpointCode">端点编码</param>
/// <param name="Version">版本号</param>
/// <param name="DisplayName">显示名称</param>
/// <param name="Mode">执行模式（StoredQuery、RealtimeInvoke、AsyncJob）</param>
/// <param name="RuntimeCode">目标运行时编码</param>
/// <param name="SpiderId">爬虫标识</param>
/// <param name="OperationName">爬虫操作名</param>
/// <param name="SpiderVersion">可选爬虫版本</param>
/// <param name="DataSourceCode">可选数据源编码</param>
/// <param name="DataScopeJson">数据范围 JSON</param>
/// <param name="FieldProjectionJson">字段投影 JSON</param>
/// <param name="InputTemplateJson">输入模板 JSON</param>
/// <param name="TimeoutMs">超时毫秒数（500–120000）</param>
/// <param name="IsEnabled">是否启用</param>
public sealed record CreateMgServiceBindingRequest(
    [Required, StringLength(128, MinimumLength = 1)] string EndpointCode,
    [Required, StringLength(32, MinimumLength = 1)] string Version,
    [Required, StringLength(128, MinimumLength = 1)] string DisplayName,
    [Required, StringLength(32, MinimumLength = 1)] string Mode,
    [Required, StringLength(64, MinimumLength = 1)] string RuntimeCode,
    [Required, StringLength(128, MinimumLength = 1)] string SpiderId,
    [Required, StringLength(128, MinimumLength = 1)] string OperationName,
    [StringLength(64)] string? SpiderVersion = null,
    [StringLength(64)] string? DataSourceCode = null,
    string DataScopeJson = "{}",
    string FieldProjectionJson = "[]",
    string InputTemplateJson = "{}",
    [Range(500, 120000)] int TimeoutMs = 15_000,
    bool IsEnabled = true);

/// <summary>
/// 更新开放数据服务绑定请求
/// </summary>
/// <param name="Id">服务绑定主键</param>
/// <param name="DisplayName">显示名称</param>
/// <param name="Mode">执行模式</param>
/// <param name="RuntimeCode">目标运行时编码</param>
/// <param name="SpiderId">爬虫标识</param>
/// <param name="OperationName">爬虫操作名</param>
/// <param name="SpiderVersion">可选爬虫版本</param>
/// <param name="DataSourceCode">可选数据源编码</param>
/// <param name="DataScopeJson">数据范围 JSON</param>
/// <param name="FieldProjectionJson">字段投影 JSON</param>
/// <param name="InputTemplateJson">输入模板 JSON</param>
/// <param name="TimeoutMs">超时毫秒数（500–120000）</param>
/// <param name="IsEnabled">是否启用</param>
public sealed record UpdateMgServiceBindingRequest(
    Guid Id,
    [Required, StringLength(128, MinimumLength = 1)] string DisplayName,
    [Required, StringLength(32, MinimumLength = 1)] string Mode,
    [Required, StringLength(64, MinimumLength = 1)] string RuntimeCode,
    [Required, StringLength(128, MinimumLength = 1)] string SpiderId,
    [Required, StringLength(128, MinimumLength = 1)] string OperationName,
    [StringLength(64)] string? SpiderVersion = null,
    [StringLength(64)] string? DataSourceCode = null,
    string DataScopeJson = "{}",
    string FieldProjectionJson = "[]",
    string InputTemplateJson = "{}",
    [Range(500, 120000)] int TimeoutMs = 15_000,
    bool IsEnabled = true);

/// <summary>
/// 服务绑定主键请求
/// </summary>
/// <param name="Id">服务绑定主键</param>
public sealed record MgServiceBindingIdRequest(Guid Id);

/// <summary>
/// 服务绑定删除响应
/// </summary>
/// <param name="Id">已删除主键</param>
/// <param name="Deleted">是否成功删除</param>
public sealed record MgServiceBindingDeleteResponse(Guid Id, bool Deleted);

/// <summary>
/// 开放服务沙盒试跑请求
/// </summary>
/// <param name="ServiceBindingId">目标服务绑定主键</param>
/// <param name="PayloadJson">客户模拟输入 JSON（将接受禁用控制字段校验）</param>
/// <param name="DryRun">是否仅干跑校验而不调用远端运行时</param>
/// <param name="TargetTenantId">可选目标租户</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SandboxTryMgServiceRequest(
    Guid ServiceBindingId,
    string PayloadJson = "{}",
    bool DryRun = true,
    [StringLength(64)] string? TargetTenantId = null);

/// <summary>
/// 沙盒调用六阶段耗时项
/// </summary>
/// <param name="Stage">阶段名称</param>
/// <param name="Status">阶段状态（ok、pending、dry-run、skipped、failed）</param>
/// <param name="DurationMs">阶段耗时（毫秒）</param>
/// <param name="Detail">阶段摘要说明</param>
public sealed record MgCallStageTiming(
    string Stage,
    string Status,
    long DurationMs,
    string Detail);

/// <summary>
/// 开放服务沙盒试跑响应
/// </summary>
/// <param name="RequestId">本次试跑生成的唯一请求标识</param>
/// <param name="EndpointCode">服务端点编码</param>
/// <param name="Mode">服务模式</param>
/// <param name="DryRun">是否为干跑模式</param>
/// <param name="HttpStatus">最终 HTTP 状态码</param>
/// <param name="BusinessStatus">业务状态</param>
/// <param name="Coverage">运行时覆盖度</param>
/// <param name="DurationMs">端到端耗时（毫秒）</param>
/// <param name="PrimaryRunId">关联主运行标识</param>
/// <param name="Stages">六阶段履约时间轴</param>
/// <param name="Result">返回数据载荷 JSON</param>
/// <param name="ErrorMessage">失败或不可达诊断</param>
public sealed record SandboxTryMgServiceResponse(
    string RequestId,
    string EndpointCode,
    string Mode,
    bool DryRun,
    int HttpStatus,
    string BusinessStatus,
    string Coverage,
    long DurationMs,
    string? PrimaryRunId,
    IReadOnlyList<MgCallStageTiming> Stages,
    JsonElement? Result,
    string? ErrorMessage);
