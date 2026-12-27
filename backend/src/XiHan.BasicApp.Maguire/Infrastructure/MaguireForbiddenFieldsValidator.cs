// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using XiHan.Framework.Primitives;

namespace XiHan.BasicApp.Maguire.Infrastructure;

/// <summary>
/// 客户载荷禁用控制平面字段校验器
/// </summary>
/// <remarks>
/// 递归检查客户或沙盒请求 JSON，拦截试图注入控制平面路由或身份标识的字段，但不影响正常业务字段（如 <c>productUrl</c>）
/// </remarks>
public static class MaguireForbiddenFieldsValidator
{
    private static readonly HashSet<string> _forbiddenNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "targetUrl",
        "tenantId",
        "runId",
        "secretRef",
        "runtimeId",
        "spiderId",
        "spiderVersion",
        "operation",
        "authorizationScope",
        "solutionId",
    };

    /// <summary>
    /// 校验 JSON 字符串中是否包含禁用字段
    /// </summary>
    /// <param name="payloadJson">客户输入的 JSON 文本</param>
    /// <returns>合法返回成功，命中禁用字段或 JSON 非法返回校验失败</returns>
    public static Result ValidateJson(string? payloadJson)
    {
        if (string.IsNullOrWhiteSpace(payloadJson))
        {
            return Result.Success();
        }

        try
        {
            using var document = JsonDocument.Parse(payloadJson);
            return ValidateElement(document.RootElement);
        }
        catch (JsonException)
        {
            return Error.Validation(MaguireErrors.JsonInvalid, MaguireMessages.JsonInvalid, MessageArguments.Of(("field", "payloadJson")));
        }
    }

    /// <summary>
    /// 递归校验 JSON 元素是否包含禁用字段
    /// </summary>
    /// <param name="element">待校验的 JSON 节点</param>
    /// <returns>合法返回成功，命中禁用字段返回校验失败</returns>
    public static Result ValidateElement(JsonElement element)
    {
        var hit = FindForbiddenPath(element, "$");
        if (hit is null)
        {
            return Result.Success();
        }

        return Error.Validation(
            MaguireErrors.ForbiddenCustomerField,
            MaguireMessages.ForbiddenCustomerField,
            MessageArguments.Of(("field", hit)));
    }

    /// <summary>
    /// 深度优先查找首个命中的禁用字段路径
    /// </summary>
    /// <param name="element">当前 JSON 节点</param>
    /// <param name="path">当前节点 JSONPath</param>
    /// <returns>命中时返回完整路径，未命中返回空</returns>
    private static string? FindForbiddenPath(JsonElement element, string path)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    var childPath = $"{path}.{property.Name}";
                    if (_forbiddenNames.Contains(property.Name))
                    {
                        return childPath;
                    }

                    var nested = FindForbiddenPath(property.Value, childPath);
                    if (nested is not null)
                    {
                        return nested;
                    }
                }

                break;

            case JsonValueKind.Array:
                var index = 0;
                foreach (var item in element.EnumerateArray())
                {
                    var nested = FindForbiddenPath(item, $"{path}[{index}]");
                    if (nested is not null)
                    {
                        return nested;
                    }

                    index++;
                }

                break;
        }

        return null;
    }
}
