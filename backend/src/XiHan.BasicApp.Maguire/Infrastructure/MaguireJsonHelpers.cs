// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using XiHan.Framework.Primitives;

namespace XiHan.BasicApp.Maguire.Infrastructure;

/// <summary>
/// Maguire 通用 JSON 与密钥辅助方法
/// </summary>
public static class MaguireJsonHelpers
{
    /// <summary>
    /// 校验 JSON 文本格式并返回规范化文本
    /// </summary>
    /// <param name="json">待校验 JSON</param>
    /// <param name="fieldName">字段名（用于错误定位）</param>
    /// <param name="expectedKind">期望的根节点类型（可选）</param>
    /// <returns>校验通过返回原文本（去除首尾空白），失败返回校验错误</returns>
    public static Result<string> EnsureValidJson(string? json, string fieldName, JsonValueKind? expectedKind = null)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return expectedKind == JsonValueKind.Array ? "[]" : "{}";
        }

        var trimmed = json.Trim();
        try
        {
            using var document = JsonDocument.Parse(trimmed);
            if (expectedKind is { } required && document.RootElement.ValueKind != required)
            {
                return Error.Validation(MaguireErrors.JsonInvalid, MaguireMessages.JsonInvalid, MessageArguments.Of(("field", fieldName)));
            }

            return trimmed;
        }
        catch (JsonException)
        {
            return Error.Validation(MaguireErrors.JsonInvalid, MaguireMessages.JsonInvalid, MessageArguments.Of(("field", fieldName)));
        }
    }

    /// <summary>
    /// 生成带前缀的一次性明文 API 密钥及 SHA-256 哈希
    /// </summary>
    /// <returns>明文密钥、可见前缀与小写十六进制哈希</returns>
    public static (string Plaintext, string Prefix, string Hash) GenerateApiKey()
    {
        var prefixBytes = RandomNumberGenerator.GetBytes(4);
        var secretBytes = RandomNumberGenerator.GetBytes(24);
        var prefix = "mgk_" + Convert.ToHexStringLower(prefixBytes);
        var secret = Convert.ToBase64String(secretBytes)
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
        var plaintext = $"{prefix}_{secret}";
        var hash = ComputeSha256Hex(plaintext);
        return (plaintext, prefix, hash);
    }

    /// <summary>
    /// 计算 UTF-8 字符串的 SHA-256 小写十六进制摘要
    /// </summary>
    /// <param name="input">原始字符串</param>
    /// <returns>64 位小写十六进制哈希</returns>
    public static string ComputeSha256Hex(string input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexStringLower(bytes);
    }

    /// <summary>
    /// 从 JSON 元素中按多个候选属性名读取长整数值
    /// </summary>
    /// <param name="element">源 JSON 对象</param>
    /// <param name="propertyNames">候选属性名列表</param>
    /// <returns>找到的数值，否则返回空</returns>
    public static long? ReadInt64(JsonElement? element, params string[] propertyNames)
    {
        if (element is not { ValueKind: JsonValueKind.Object } obj)
        {
            return null;
        }

        foreach (var name in propertyNames)
        {
            foreach (var prop in obj.EnumerateObject())
            {
                if (!string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (prop.Value.ValueKind == JsonValueKind.Number && prop.Value.TryGetInt64(out var val))
                {
                    return val;
                }

                if (prop.Value.ValueKind == JsonValueKind.Number && prop.Value.TryGetDouble(out var dbl))
                {
                    return (long)dbl;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// 从 JSON 元素中按多个候选属性名读取双精度浮点数
    /// </summary>
    /// <param name="element">源 JSON 对象</param>
    /// <param name="propertyNames">候选属性名列表</param>
    /// <returns>找到的数值，否则返回空</returns>
    public static double? ReadDouble(JsonElement? element, params string[] propertyNames)
    {
        if (element is not { ValueKind: JsonValueKind.Object } obj)
        {
            return null;
        }

        foreach (var name in propertyNames)
        {
            foreach (var prop in obj.EnumerateObject())
            {
                if (!string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (prop.Value.ValueKind == JsonValueKind.Number && prop.Value.TryGetDouble(out var val))
                {
                    return val;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// 从 JSON 元素中按多个候选属性名读取字符串值
    /// </summary>
    /// <param name="element">源 JSON 对象</param>
    /// <param name="propertyNames">候选属性名列表</param>
    /// <returns>找到的非空字符串，否则返回空</returns>
    public static string? ReadString(JsonElement? element, params string[] propertyNames)
    {
        if (element is not { ValueKind: JsonValueKind.Object } obj)
        {
            return null;
        }

        foreach (var name in propertyNames)
        {
            foreach (var prop in obj.EnumerateObject())
            {
                if (!string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (prop.Value.ValueKind == JsonValueKind.String)
                {
                    return prop.Value.GetString();
                }

                if (prop.Value.ValueKind == JsonValueKind.Number)
                {
                    return prop.Value.GetRawText();
                }
            }
        }

        return null;
    }

    /// <summary>
    /// 从 JSON 元素中按多个候选属性名读取布尔值
    /// </summary>
    /// <param name="element">源 JSON 对象</param>
    /// <param name="propertyNames">候选属性名列表</param>
    /// <returns>找到的布尔值，否则返回空</returns>
    public static bool? ReadBool(JsonElement? element, params string[] propertyNames)
    {
        if (element is not { ValueKind: JsonValueKind.Object } obj)
        {
            return null;
        }

        foreach (var name in propertyNames)
        {
            foreach (var prop in obj.EnumerateObject())
            {
                if (!string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (prop.Value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    return prop.Value.GetBoolean();
                }
            }
        }

        return null;
    }

    /// <summary>
    /// 从嵌套 JSON 对象属性中读取长整数值
    /// </summary>
    /// <param name="element">源 JSON 对象</param>
    /// <param name="objectProperty">嵌套对象属性名</param>
    /// <param name="propertyNames">嵌套对象内候选属性名</param>
    /// <returns>找到的数值，否则返回空</returns>
    public static long? ReadNestedInt64(JsonElement? element, string objectProperty, params string[] propertyNames)
    {
        var nested = ReadObject(element, objectProperty);
        return nested is null ? null : ReadInt64(nested, propertyNames);
    }

    /// <summary>
    /// 从嵌套 JSON 对象属性中读取字符串值
    /// </summary>
    /// <param name="element">源 JSON 对象</param>
    /// <param name="objectProperty">嵌套对象属性名</param>
    /// <param name="propertyNames">嵌套对象内候选属性名</param>
    /// <returns>找到的字符串，否则返回空</returns>
    public static string? ReadNestedString(JsonElement? element, string objectProperty, params string[] propertyNames)
    {
        var nested = ReadObject(element, objectProperty);
        return nested is null ? null : ReadString(nested, propertyNames);
    }

    /// <summary>
    /// 读取 JSON 对象中指定名称的子对象
    /// </summary>
    /// <param name="element">源 JSON 对象</param>
    /// <param name="propertyName">子对象属性名</param>
    /// <returns>匹配的子对象元素，否则返回空</returns>
    public static JsonElement? ReadObject(JsonElement? element, string propertyName)
    {
        if (element is not { ValueKind: JsonValueKind.Object } obj)
        {
            return null;
        }

        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, propertyName, StringComparison.OrdinalIgnoreCase) && prop.Value.ValueKind == JsonValueKind.Object)
            {
                return prop.Value;
            }
        }

        return null;
    }

    /// <summary>
    /// 统计 JSON 对象下某个数组属性的元素个数
    /// </summary>
    /// <param name="element">源 JSON 元素</param>
    /// <param name="propertyNames">候选数组属性名</param>
    /// <returns>数组长度；若本身为数组则直接返回长度，未找到返回空</returns>
    public static int? ReadArrayLength(JsonElement? element, params string[] propertyNames)
    {
        if (element is not { } node)
        {
            return null;
        }

        if (node.ValueKind == JsonValueKind.Array)
        {
            return node.GetArrayLength();
        }

        if (node.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (var name in propertyNames)
        {
            foreach (var prop in node.EnumerateObject())
            {
                if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase) && prop.Value.ValueKind == JsonValueKind.Array)
                {
                    return prop.Value.GetArrayLength();
                }
            }
        }

        return null;
    }

    /// <summary>
    /// 从查询字符串片段拼出带前缀的 URL 路径
    /// </summary>
    /// <param name="basePath">基础路径</param>
    /// <param name="pairs">键值对列表（空值自动跳过）</param>
    /// <returns>拼接好的相对路径</returns>
    public static string BuildPathWithQuery(string basePath, params (string Key, string? Value)[] pairs)
    {
        var items = new List<string>();
        foreach (var (key, value) in pairs)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                items.Add($"{Uri.EscapeDataString(key)}={Uri.EscapeDataString(value.Trim())}");
            }
        }

        return items.Count == 0 ? basePath : $"{basePath}?{string.Join('&', items)}";
    }
}
