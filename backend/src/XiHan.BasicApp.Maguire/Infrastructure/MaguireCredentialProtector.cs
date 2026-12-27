// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;

namespace XiHan.BasicApp.Maguire.Infrastructure;

/// <summary>
/// 运行时凭据 AES-256-GCM 保护器
/// </summary>
/// <remarks>
/// 优先使用 <c>BasicApp:Maguire:CredentialEncryptionKey</c>，未配置时在开发环境以独立 HKDF info 标签派生 32 字节密钥；密文带版本前缀，损坏或换钥时 fail-closed
/// </remarks>
public sealed class MaguireCredentialProtector
{
    private const string Prefix = "aesgcm:v1:";
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const int KeySize = 32;

    private static readonly byte[] _configuredInfo = Encoding.UTF8.GetBytes("XiHan.BasicApp.Maguire.RuntimeCredential.v1");
    private static readonly byte[] _fallbackInfo = Encoding.UTF8.GetBytes("XiHan.BasicApp.Maguire.RuntimeCredential.DevFallback.v1");
    private static readonly byte[] _salt = Encoding.UTF8.GetBytes("XiHan.BasicApp.Maguire.CredentialSalt.v1");

    private readonly byte[] _key;

    /// <summary>
    /// 构造凭据保护器并派生主密钥
    /// </summary>
    /// <param name="options">Maguire 模块选项</param>
    /// <param name="configuration">宿主配置</param>
    public MaguireCredentialProtector(MaguireOptions options, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(configuration);
        _key = DeriveKey(options.CredentialEncryptionKey, configuration);
    }

    /// <summary>
    /// 使用 AES-256-GCM 加密运行时凭据
    /// </summary>
    /// <param name="plaintext">明文凭据</param>
    /// <returns>带版本前缀的密文字符串</returns>
    public string Protect(string plaintext)
    {
        ArgumentNullException.ThrowIfNull(plaintext);
        if (plaintext.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return plaintext;
        }

        var plainBytes = Encoding.UTF8.GetBytes(plaintext);
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var cipherBytes = new byte[plainBytes.Length];
        var tag = new byte[TagSize];

        using var aes = new AesGcm(_key, TagSize);
        aes.Encrypt(nonce, plainBytes, cipherBytes, tag);

        var payload = new byte[NonceSize + TagSize + cipherBytes.Length];
        Buffer.BlockCopy(nonce, 0, payload, 0, NonceSize);
        Buffer.BlockCopy(tag, 0, payload, NonceSize, TagSize);
        Buffer.BlockCopy(cipherBytes, 0, payload, NonceSize + TagSize, cipherBytes.Length);
        return Prefix + Convert.ToBase64String(payload);
    }

    /// <summary>
    /// 尝试解密 AES-256-GCM 凭据密文
    /// </summary>
    /// <param name="ciphertext">库内存储的密文</param>
    /// <param name="plaintext">解密成功时的明文</param>
    /// <returns>解密成功返回真，否则返回假</returns>
    public bool TryUnprotect(string? ciphertext, [NotNullWhen(true)] out string? plaintext)
    {
        plaintext = null;
        if (string.IsNullOrEmpty(ciphertext) || !ciphertext.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }

        byte[] payload;
        try
        {
            payload = Convert.FromBase64String(ciphertext[Prefix.Length..]);
        }
        catch (FormatException)
        {
            return false;
        }

        if (payload.Length < NonceSize + TagSize)
        {
            return false;
        }

        var nonce = payload.AsSpan(0, NonceSize);
        var tag = payload.AsSpan(NonceSize, TagSize);
        var cipherBytes = payload.AsSpan(NonceSize + TagSize);
        var plainBytes = new byte[cipherBytes.Length];

        try
        {
            using var aes = new AesGcm(_key, TagSize);
            aes.Decrypt(nonce, cipherBytes, tag, plainBytes);
            plaintext = Encoding.UTF8.GetString(plainBytes);
            return true;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    /// <summary>
    /// 派生 32 字节 AES-256 密钥
    /// </summary>
    /// <param name="configuredKey">显式配置的密钥文本</param>
    /// <param name="configuration">宿主配置</param>
    /// <returns>32 字节密钥字节数组</returns>
    private static byte[] DeriveKey(string? configuredKey, IConfiguration configuration)
    {
        if (!string.IsNullOrWhiteSpace(configuredKey))
        {
            // 若配置值为合法 32 字节 Base64 则直接采用，否则通过 HKDF-SHA256 派生
            try
            {
                var raw = Convert.FromBase64String(configuredKey);
                if (raw.Length == KeySize)
                {
                    return raw;
                }
            }
            catch (FormatException)
            {
                // 非 Base64 密钥走 HKDF 派生
            }

            return HKDF.DeriveKey(HashAlgorithmName.SHA256, Encoding.UTF8.GetBytes(configuredKey), KeySize, _salt, _configuredInfo);
        }

        // 未配置专用密钥时使用独立 info 标签从宿主密钥材料派生开发子密钥
        var seed = configuration["XiHan:Security:Jwt:Secret"];
        if (string.IsNullOrWhiteSpace(seed))
        {
            seed = configuration["XiHan:ObjectStorage:SignedUrls:Secret"];
        }

        if (string.IsNullOrWhiteSpace(seed))
        {
            seed = $"maguire-dev-local:{Environment.MachineName}:{AppContext.BaseDirectory}";
        }

        return HKDF.DeriveKey(HashAlgorithmName.SHA256, Encoding.UTF8.GetBytes(seed), KeySize, _salt, _fallbackInfo);
    }
}
