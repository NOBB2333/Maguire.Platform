using System.Security.Cryptography;
using System.Text;
using Maguire.Platform.Application.Ports;
using Maguire.Platform.Domain.Entities;

namespace Maguire.Platform.Infrastructure.Security;

public sealed class AesGcmDataSourceSecretService : IDataSourceSecretService
{
    private const string Prefix = "v1:";
    private readonly byte[] _aesKey;
    private readonly IReadOnlyDictionary<string, string> _configuredSecrets;

    public AesGcmDataSourceSecretService(
        string signingSecret,
        IReadOnlyDictionary<string, string>? configuredSecrets = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(signingSecret);
        _aesKey = SHA256.HashData(Encoding.UTF8.GetBytes($"maguire-ds-secret::{signingSecret}"));
        _configuredSecrets = configuredSecrets is not null
            ? new Dictionary<string, string>(configuredSecrets, StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    public string ProtectSecret(string plaintext)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(plaintext);
        byte[] plainBytes = Encoding.UTF8.GetBytes(plaintext);
        byte[] nonce = RandomNumberGenerator.GetBytes(12);
        byte[] tag = new byte[16];
        byte[] cipher = new byte[plainBytes.Length];

        using AesGcm aes = new(_aesKey, 16);
        aes.Encrypt(nonce, plainBytes, cipher, tag);

        byte[] combined = new byte[12 + 16 + cipher.Length];
        nonce.CopyTo(combined, 0);
        tag.CopyTo(combined, 12);
        cipher.CopyTo(combined, 28);
        return $"{Prefix}{Convert.ToBase64String(combined)}";
    }

    public string UnprotectSecret(string protectedValue)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(protectedValue);
        if (!protectedValue.StartsWith(Prefix, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Unsupported encrypted data source secret format.");
        }

        byte[] combined = Convert.FromBase64String(protectedValue[Prefix.Length..]);
        if (combined.Length < 28)
        {
            throw new InvalidOperationException("Corrupted encrypted data source secret payload.");
        }

        ReadOnlySpan<byte> nonce = combined.AsSpan(0, 12);
        ReadOnlySpan<byte> tag = combined.AsSpan(12, 16);
        ReadOnlySpan<byte> cipher = combined.AsSpan(28);
        byte[] plainBytes = new byte[cipher.Length];

        using AesGcm aes = new(_aesKey, 16);
        aes.Decrypt(nonce, cipher, tag, plainBytes);
        return Encoding.UTF8.GetString(plainBytes);
    }

    public string? ResolveSecret(AuthorizedDataSource dataSource, string? encryptedSecret)
    {
        if (!string.IsNullOrWhiteSpace(encryptedSecret))
        {
            return UnprotectSecret(encryptedSecret);
        }

        if (!string.IsNullOrWhiteSpace(dataSource.SecretRef))
        {
            string sRef = dataSource.SecretRef.Trim();
            if (_configuredSecrets.TryGetValue(sRef, out string? directVal) && !string.IsNullOrWhiteSpace(directVal))
            {
                return directVal;
            }

            if (sRef.StartsWith("config:", StringComparison.OrdinalIgnoreCase))
            {
                string key = sRef["config:".Length..].Trim();
                if (_configuredSecrets.TryGetValue(key, out string? cfgVal) && !string.IsNullOrWhiteSpace(cfgVal))
                {
                    return cfgVal;
                }
            }
        }

        if (_configuredSecrets.TryGetValue(dataSource.DataSourceId, out string? dsVal) && !string.IsNullOrWhiteSpace(dsVal))
        {
            return dsVal;
        }

        return null;
    }
}
