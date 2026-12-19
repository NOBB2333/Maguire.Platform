using System.Collections.Concurrent;
using Maguire.Platform.Application.Contracts;
using Maguire.Platform.Application.Ports;
using Maguire.Platform.Domain.Entities;
using Maguire.Platform.Domain.Exceptions;
using Maguire.Platform.Domain.Security;

namespace Maguire.Platform.Application.Services;

public sealed class PlatformAuthService(
    IPlatformRepository repository,
    IPasswordHasher passwordHasher,
    ITokenService tokenService,
    TimeProvider? timeProvider = null,
    TimeSpan? userStateCacheTtl = null)
{
    private const string DummyPasswordSalt = "AAAAAAAAAAAAAAAAAAAAAA==";
    private const string DummyPasswordHash = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=";

    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private readonly TimeSpan _userStateCacheTtl = userStateCacheTtl ?? TimeSpan.FromSeconds(5);
    private readonly ConcurrentDictionary<string, CachedUserState> _userStateCache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, long> _userInvalidationVersions = new(StringComparer.Ordinal);

    private sealed record CachedUserState(PlatformUser? User, DateTimeOffset ExpiresAtUtc, long Version);

    public async Task<PlatformPrincipal?> ResolveActivePrincipalAsync(
        PlatformPrincipal tokenPrincipal,
        CancellationToken ct = default)
    {
        DateTimeOffset now = _timeProvider.GetUtcNow();
        long currentVersion = _userInvalidationVersions.GetValueOrDefault(tokenPrincipal.UserId, 0L);
        PlatformUser? user;
        if (_userStateCache.TryGetValue(tokenPrincipal.UserId, out CachedUserState? cached) &&
            cached.Version == currentVersion &&
            now < cached.ExpiresAtUtc)
        {
            user = cached.User;
        }
        else
        {
            long versionBeforeRead = _userInvalidationVersions.GetValueOrDefault(tokenPrincipal.UserId, 0L);
            user = await repository.GetUserByIdAsync(tokenPrincipal.UserId, ct).ConfigureAwait(false);
            long versionAfterRead = _userInvalidationVersions.GetValueOrDefault(tokenPrincipal.UserId, 0L);
            if (versionAfterRead == versionBeforeRead)
            {
                _userStateCache[tokenPrincipal.UserId] = new CachedUserState(
                    user,
                    _timeProvider.GetUtcNow().Add(_userStateCacheTtl),
                    versionBeforeRead);
            }
            else
            {
                // An invalidation raced with our DB read — re-read once so this caller gets fresh state without caching a stale snapshot!
                long retryVersion = _userInvalidationVersions.GetValueOrDefault(tokenPrincipal.UserId, 0L);
                user = await repository.GetUserByIdAsync(tokenPrincipal.UserId, ct).ConfigureAwait(false);
                if (_userInvalidationVersions.GetValueOrDefault(tokenPrincipal.UserId, 0L) == retryVersion)
                {
                    _userStateCache[tokenPrincipal.UserId] = new CachedUserState(
                        user,
                        _timeProvider.GetUtcNow().Add(_userStateCacheTtl),
                        retryVersion);
                }
            }
        }

        if (user is null || !user.IsActive)
        {
            return null;
        }

        IReadOnlySet<string> livePermissions = PlatformRolePermissions.GetPermissions(user.Role);
        return new PlatformPrincipal(
            user.UserId,
            user.Username,
            user.Role,
            user.TenantId,
            livePermissions,
            user.DisplayName);
    }

    public void InvalidateUserCache(string userId)
    {
        if (!string.IsNullOrWhiteSpace(userId))
        {
            string normalized = userId.Trim();
            _userInvalidationVersions.AddOrUpdate(normalized, 1L, static (_, current) => current + 1L);
            _userStateCache.TryRemove(normalized, out _);
        }
    }

    public async Task<IssuedTokenResult> LoginAsync(LoginRequest request, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.Username) || string.IsNullOrWhiteSpace(request.Password))
        {
            throw new PlatformValidationException("Username and password are required.");
        }

        PlatformUser? user = await repository.GetUserByUsernameAsync(request.Username.Trim(), ct).ConfigureAwait(false);
        string targetHash = user?.PasswordHash ?? DummyPasswordHash;
        string targetSalt = user?.PasswordSalt ?? DummyPasswordSalt;
        bool passwordValid = passwordHasher.VerifyPassword(request.Password, targetHash, targetSalt);
        if (user is null || !user.IsActive || !passwordValid)
        {
            throw new PlatformUnauthorizedException("Invalid username or password.");
        }

        IReadOnlySet<string> perms = PlatformRolePermissions.GetPermissions(user.Role);
        PlatformPrincipal principal = new(user.UserId, user.Username, user.Role, user.TenantId, perms, user.DisplayName);
        return tokenService.IssueToken(principal, TimeSpan.FromHours(8));
    }

    public async Task<PlatformUserSummary> GetCurrentUserAsync(PlatformPrincipal principal, CancellationToken ct = default)
    {
        PlatformUser? user = await repository.GetUserByIdAsync(principal.UserId, ct).ConfigureAwait(false);
        if (user is null || !user.IsActive)
        {
            throw new PlatformUnauthorizedException("User account is no longer active.");
        }

        return ToSummary(user);
    }

    public async Task<PlatformUserSummary> CreateUserAsync(
        PlatformPrincipal actor,
        CreateUserRequest request,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.UsersManage);

        if (string.IsNullOrWhiteSpace(request.Username) ||
            string.IsNullOrWhiteSpace(request.Password) ||
            string.IsNullOrWhiteSpace(request.TenantId))
        {
            throw new PlatformValidationException("Username, password, and tenantId are required.");
        }

        string username = request.Username.Trim();
        PlatformUser? existing = await repository.GetUserByUsernameAsync(username, ct).ConfigureAwait(false);
        if (existing is not null)
        {
            throw new PlatformConflictException($"User '{username}' already exists.");
        }

        string tenantId = PlatformAuthorization.ResolveAuthorizedTenant(actor, request.TenantId);
        (string hash, string salt) = passwordHasher.HashPassword(request.Password);
        PlatformUser created = new(
            UserId: $"usr-{Guid.NewGuid():N}",
            Username: username,
            DisplayName: string.IsNullOrWhiteSpace(request.DisplayName) ? username : request.DisplayName.Trim(),
            PasswordHash: hash,
            PasswordSalt: salt,
            Role: request.Role,
            TenantId: tenantId,
            IsActive: true,
            CreatedAtUtc: DateTimeOffset.UtcNow);

        await repository.UpsertUserAsync(created, ct).ConfigureAwait(false);
        InvalidateUserCache(created.UserId);
        await PlatformAuthorization.WriteAuditAsync(
            repository,
            actor,
            tenantId,
            action: "user.create",
            resourceType: "platform_user",
            resourceId: created.UserId,
            detail: new { created.Username, Role = created.Role.ToString(), created.TenantId },
            ct: ct).ConfigureAwait(false);

        return ToSummary(created);
    }

    public async Task<IReadOnlyList<PlatformUserSummary>> ListUsersAsync(
        PlatformPrincipal actor,
        string? tenantId = null,
        CancellationToken ct = default)
    {
        PlatformAuthorization.EnsurePermission(actor, PlatformPermission.UsersManage);
        string? filterTenant = actor.IsPlatformAdmin
            ? (string.IsNullOrWhiteSpace(tenantId) ? null : tenantId.Trim())
            : actor.TenantId;

        IReadOnlyList<PlatformUser> users = await repository.ListUsersAsync(filterTenant, ct).ConfigureAwait(false);
        return users.Select(ToSummary).ToArray();
    }

    public async Task SeedUserIfMissingAsync(
        string username,
        string displayName,
        string password,
        PlatformRole role,
        string tenantId,
        CancellationToken ct = default)
    {
        PlatformUser? existing = await repository.GetUserByUsernameAsync(username, ct).ConfigureAwait(false);
        if (existing is not null)
        {
            return;
        }

        (string hash, string salt) = passwordHasher.HashPassword(password);
        PlatformUser user = new(
            UserId: $"usr-{username.ToLowerInvariant()}",
            Username: username,
            DisplayName: displayName,
            PasswordHash: hash,
            PasswordSalt: salt,
            Role: role,
            TenantId: tenantId,
            IsActive: true,
            CreatedAtUtc: DateTimeOffset.UtcNow);
        try
        {
            await repository.UpsertUserAsync(user, ct).ConfigureAwait(false);
            InvalidateUserCache(user.UserId);
        }
        catch (PlatformConflictException)
        {
            // Concurrent seed race on the same username: idempotently verify user now exists.
            if (await repository.GetUserByUsernameAsync(username, ct).ConfigureAwait(false) is null)
            {
                throw;
            }
        }
    }

    public static PlatformUserSummary ToSummary(PlatformUser user) =>
        new(
            user.UserId,
            user.Username,
            user.DisplayName,
            user.Role.ToString(),
            user.TenantId,
            PlatformRolePermissions.GetPermissions(user.Role).OrderBy(static p => p, StringComparer.Ordinal).ToArray(),
            user.IsActive);
}
