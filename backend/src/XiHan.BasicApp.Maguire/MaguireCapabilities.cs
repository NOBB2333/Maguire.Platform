// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.BasicApp.Contracts;

namespace XiHan.BasicApp.Maguire;

/// <summary>
/// Maguire 模块提供的能力
/// </summary>
public static class MaguireCapabilities
{
    /// <summary>
    /// Maguire 采集控制平面能力
    /// </summary>
    public const string ControlPlane = AppInfo.CapabilityPrefix + "maguire";

    /// <summary>
    /// 能力版本
    /// </summary>
    public const int Version = 1;
}
