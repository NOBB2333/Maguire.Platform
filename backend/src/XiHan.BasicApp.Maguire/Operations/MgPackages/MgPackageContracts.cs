// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using XiHan.BasicApp.Maguire.Domain.Entities;

namespace XiHan.BasicApp.Maguire.Operations.MgPackages;

/// <summary>
/// 爬虫包版本响应
/// </summary>
/// <param name="Id">主键</param>
/// <param name="RuntimeCode">运行时编码</param>
/// <param name="PackageCode">爬虫包编码</param>
/// <param name="Version">版本号</param>
/// <param name="ContentHash">内容摘要哈希</param>
/// <param name="SpiderIdsJson">爬虫标识列表 JSON</param>
/// <param name="EntryAssembly">入口程序集</param>
/// <param name="SdkVersion">SDK 版本</param>
/// <param name="LifecycleState">生命周期状态</param>
/// <param name="IsDefaultActive">是否默认激活</param>
/// <param name="ArtifactPath">制品路径</param>
/// <param name="CreatedAt">创建时间</param>
/// <param name="ModifiedAt">修改时间</param>
public sealed record MgSpiderPackageResponse(
    Guid Id,
    string RuntimeCode,
    string PackageCode,
    string Version,
    string ContentHash,
    string SpiderIdsJson,
    string EntryAssembly,
    string SdkVersion,
    string LifecycleState,
    bool IsDefaultActive,
    string? ArtifactPath,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ModifiedAt)
{
    /// <summary>
    /// 从实体投影爬虫包响应
    /// </summary>
    /// <param name="entity">爬虫包实体</param>
    /// <returns>爬虫包响应</returns>
    public static MgSpiderPackageResponse From(MgSpiderPackage entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        return new MgSpiderPackageResponse(
            entity.Id,
            entity.RuntimeCode,
            entity.PackageCode,
            entity.Version,
            entity.ContentHash,
            entity.SpiderIdsJson,
            entity.EntryAssembly,
            entity.SdkVersion,
            entity.LifecycleState,
            entity.IsDefaultActive,
            entity.ArtifactPath,
            entity.CreatedAt,
            entity.ModifiedAt);
    }
}

/// <summary>
/// 集群插件部署矩阵查询请求
/// </summary>
/// <param name="RuntimeCode">可选运行时编码</param>
public sealed record MgPackageMatrixRequest([StringLength(64)] string? RuntimeCode = null);

/// <summary>
/// 集群插件部署矩阵响应
/// </summary>
/// <param name="RuntimeCode">运行时编码</param>
/// <param name="Coverage">数据覆盖度</param>
/// <param name="SampledAtUtc">采样时间（UTC）</param>
/// <param name="Matrix">远端集群插件矩阵 JSON</param>
/// <param name="Packages">控制平面登记的爬虫包列表</param>
/// <param name="ErrorMessage">失败或不可达诊断</param>
public sealed record MgPackageMatrixResponse(
    string RuntimeCode,
    string Coverage,
    DateTimeOffset SampledAtUtc,
    JsonElement? Matrix,
    IReadOnlyList<MgSpiderPackageResponse> Packages,
    string? ErrorMessage);

/// <summary>
/// 注册爬虫包版本请求
/// </summary>
/// <param name="RuntimeCode">运行时编码</param>
/// <param name="PackageCode">爬虫包编码</param>
/// <param name="Version">版本号</param>
/// <param name="ContentHash">内容哈希</param>
/// <param name="SpiderIdsJson">爬虫标识 JSON 数组</param>
/// <param name="EntryAssembly">入口程序集</param>
/// <param name="SdkVersion">SDK 版本</param>
/// <param name="ArtifactPath">可选制品路径</param>
/// <param name="PushToRuntime">是否同步调用运行时安装接口</param>
public sealed record RegisterMgPackageRequest(
    [Required, StringLength(64, MinimumLength = 1)] string RuntimeCode,
    [Required, StringLength(128, MinimumLength = 1)] string PackageCode,
    [Required, StringLength(64, MinimumLength = 1)] string Version,
    [Required, StringLength(128, MinimumLength = 1)] string ContentHash,
    string SpiderIdsJson,
    [Required, StringLength(256, MinimumLength = 1)] string EntryAssembly,
    [Required, StringLength(64, MinimumLength = 1)] string SdkVersion,
    [StringLength(512)] string? ArtifactPath = null,
    bool PushToRuntime = false);

/// <summary>
/// 爬虫包生命周期切换请求
/// </summary>
/// <param name="Id">爬虫包主键</param>
/// <param name="SyncRuntime">是否同步通知运行时</param>
public sealed record MgPackageLifecycleRequest(Guid Id, bool SyncRuntime = true);

/// <summary>
/// 爬虫包生命周期操作响应
/// </summary>
/// <param name="Package">更新后的爬虫包信息</param>
/// <param name="RuntimeCoverage">运行时同步覆盖度</param>
/// <param name="RuntimeResponse">运行时返回载荷</param>
/// <param name="RuntimeError">运行时同步异常信息</param>
public sealed record MgPackageActionResponse(
    MgSpiderPackageResponse Package,
    string RuntimeCoverage,
    JsonElement? RuntimeResponse,
    string? RuntimeError);

/// <summary>
/// 直接上传爬虫包制品请求
/// </summary>
/// <param name="RuntimeCode">目标运行时编码</param>
/// <param name="FileName">上传文件名（如 demo.spider）</param>
/// <param name="Base64Content">制品文件 Base64 编码内容</param>
/// <param name="Activate">上传完成后是否立即激活</param>
public sealed record UploadMgPackageRequest(
    [Required, StringLength(64, MinimumLength = 1)] string RuntimeCode,
    [Required, StringLength(256, MinimumLength = 1)] string FileName,
    [Required] string Base64Content,
    bool Activate = false);
