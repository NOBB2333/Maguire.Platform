using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Maguire.Platform.Application.Contracts;
using Maguire.Platform.Application.Ports;
using Maguire.Platform.Application.Services;
using Maguire.Platform.Domain.Security;

namespace Maguire.Platform.Infrastructure.Security;

public sealed class PlatformAuthOptions
{
    public required string SigningSecret { get; init; }
}

public sealed class HmacBearerTokenService : ITokenService
{
    private readonly byte[] _signingKey;

    public HmacBearerTokenService(PlatformAuthOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.SigningSecret) || options.SigningSecret.Length < 16)
        {
            throw new InvalidOperationException("PlatformAuthOptions.SigningSecret must be configured with at least 16 characters.");
        }

        _signingKey = SHA256.HashData(Encoding.UTF8.GetBytes(options.SigningSecret));
    }

    public IssuedTokenResult IssueToken(PlatformPrincipal principal, TimeSpan lifetime)
    {
        DateTimeOffset expiresAt = DateTimeOffset.UtcNow.Add(lifetime);
        string displayName = string.IsNullOrWhiteSpace(principal.DisplayName)
            ? principal.Username
            : principal.DisplayName;
        TokenPayload payload = new(
            Sub: principal.UserId,
            Username: principal.Username,
            Role: principal.Role.ToString(),
            TenantId: principal.TenantId,
            Permissions: principal.Permissions.OrderBy(static p => p, StringComparer.Ordinal).ToArray(),
            ExpUnixSeconds: expiresAt.ToUnixTimeSeconds(),
            DisplayName: displayName);

        byte[] payloadBytes = JsonSerializer.SerializeToUtf8Bytes(payload);
        string payloadB64 = Base64UrlEncode(payloadBytes);
        byte[] sig = HMACSHA256.HashData(_signingKey, Encoding.ASCII.GetBytes(payloadB64));
        string token = $"{payloadB64}.{Base64UrlEncode(sig)}";

        PlatformUserSummary summary = new(
            principal.UserId,
            principal.Username,
            displayName,
            principal.Role.ToString(),
            principal.TenantId,
            payload.Permissions);

        return new IssuedTokenResult(token, "Bearer", expiresAt, summary);
    }

    public bool TryValidateToken(string token, out PlatformPrincipal? principal)
    {
        principal = null;
        if (string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        int dotIndex = token.IndexOf('.');
        if (dotIndex <= 0 || dotIndex == token.Length - 1)
        {
            return false;
        }

        string payloadB64 = token[..dotIndex];
        string sigB64 = token[(dotIndex + 1)..];

        byte[] providedSig;
        byte[] payloadBytes;
        try
        {
            providedSig = Base64UrlDecode(sigB64);
            payloadBytes = Base64UrlDecode(payloadB64);
        }
        catch (FormatException)
        {
            return false;
        }

        byte[] expectedSig = HMACSHA256.HashData(_signingKey, Encoding.ASCII.GetBytes(payloadB64));
        if (!CryptographicOperations.FixedTimeEquals(expectedSig, providedSig))
        {
            return false;
        }

        TokenPayload? payload = JsonSerializer.Deserialize<TokenPayload>(payloadBytes);
        if (payload is null ||
            payload.ExpUnixSeconds < DateTimeOffset.UtcNow.ToUnixTimeSeconds() ||
            !Enum.TryParse<PlatformRole>(payload.Role, ignoreCase: true, out PlatformRole parsedRole))
        {
            return false;
        }

        IReadOnlySet<string> perms = new HashSet<string>(payload.Permissions, StringComparer.Ordinal);
        string displayName = string.IsNullOrWhiteSpace(payload.DisplayName)
            ? payload.Username
            : payload.DisplayName;
        principal = new PlatformPrincipal(payload.Sub, payload.Username, parsedRole, payload.TenantId, perms, displayName);
        return true;
    }

    private static string Base64UrlEncode(ReadOnlySpan<byte> bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] Base64UrlDecode(string raw)
    {
        string padded = raw.Replace('-', '+').Replace('_', '/');
        int mod = padded.Length % 4;
        if (mod == 2) { padded += "=="; }
        else if (mod == 3) { padded += "="; }
        return Convert.FromBase64String(padded);
    }

    private sealed record TokenPayload(
        string Sub,
        string Username,
        string Role,
        string TenantId,
        string[] Permissions,
        long ExpUnixSeconds,
        string? DisplayName = null);
}
