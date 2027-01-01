using System.Security.Cryptography;
using EduVerse.Domain;

namespace EduVerse.Application.Identity;

/// <summary>API-owned authentication, account lifecycle and access decisions. UI never calls a repository.</summary>
public sealed class IdentityService(IIdentityStore store, IPasswordService passwords,
    IAccessTokenIssuer issuer, IPasswordResetMessenger messenger, TimeProvider clock)
{
    public static readonly TimeSpan InvitationLifetime = TimeSpan.FromHours(24);
    private static readonly SignInResult Refused = new(null, []);

    public async Task<SignInResult> LoginAsync(string? tenantSlug, string email, string password, CancellationToken ct)
    {
        var slug = tenantSlug?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrEmpty(password) ||
            email.Length > 254 || slug.Length > 80)
            return Refused;
        var account = await store.FindAccountAsync(email.Trim().ToUpperInvariant(), ct);
        if (account is null) return Refused;
        var now = clock.GetUtcNow();
        if (!account.IsActive || account.LockedUntilUtc > now.UtcDateTime)
            return Refused;
        var goodPassword = account.PasswordHash is not null &&
            passwords.Verify(account.PasswordHash, password, out _);
        // Institution names are only read, and only returned, after the password has been verified.
        IReadOnlyList<MembershipRecord> memberships = goodPassword
            ? await store.ListMembershipsAsync(account.Id, ct)
            : [];
        if (slug.Length > 0)
            memberships = memberships.Where(m => m.Code.Equals(slug, StringComparison.OrdinalIgnoreCase)).ToList();
        if (memberships.Count == 0)
        {
            await store.RegisterFailureAsync(account.Id, ct);
            await store.AuditAsync(null, account.Id, "AUTH_LOGIN_FAILED", ct);
            return Refused;
        }
        if (memberships.Count > 1)
            return new SignInResult(null, memberships.Select(m => new InstitutionOption(m.Code, m.Name)).ToList());
        var membership = memberships[0];
        await store.RegisterSuccessAsync(account.Id, ct);
        var expires = now + SessionLifetime.Idle;
        var sessionId = Guid.NewGuid();
        await store.CreateSessionAsync(sessionId, membership.TenantId, account.Id, expires.UtcDateTime, ct);
        await store.AuditAsync(membership.TenantId, account.Id, "AUTH_LOGIN", ct);
        var token = issuer.Issue(account.Id, membership.TenantId, sessionId, membership.RoleCode, expires, now);
        return new SignInResult(
            new LoginTicket(token, expires, account.Email, account.DisplayName, account.Id, membership.TenantId, membership.RoleCode), []);
    }

    /// <summary>Extends a live session. The sign-in time comes from the signed token and never moves.</summary>
    /// <returns>Null when the session has ended or reached its maximum age.</returns>
    public async Task<SessionRenewal?> RenewAsync(Guid sessionId, Guid userId, Guid tenantId, string role,
        DateTimeOffset signedIn, CancellationToken ct)
    {
        if (SessionLifetime.Extend(signedIn, clock.GetUtcNow()) is not { } expires ||
            !await store.ExtendSessionAsync(sessionId, userId, tenantId, expires.UtcDateTime, ct))
            return null;
        return new SessionRenewal(issuer.Issue(userId, tenantId, sessionId, role, expires, signedIn), expires);
    }

    public async Task LogoutAsync(Guid sessionId, Guid userId, Guid tenantId, CancellationToken ct)
    {
        await store.RevokeSessionAsync(sessionId, userId, ct);
        await store.AuditAsync(tenantId, userId, "AUTH_LOGOUT", ct);
    }

    public Task RequestResetAsync(string email, CancellationToken ct) =>
        SendPasswordLinkAsync(email, TimeSpan.FromMinutes(15), "AUTH_RESET_REQUEST",
            (to, token) => messenger.SendAsync(to, token, ct), ct);

    /// <summary>Emails a new account its "set your password" link. Throws when the email cannot be sent.</summary>
    /// <returns>False when there is no active account for the address.</returns>
    public Task<bool> SendInvitationAsync(string email, string? institutionName, string? institutionCode,
        CancellationToken ct) =>
        SendPasswordLinkAsync(email, InvitationLifetime, "AUTH_INVITATION_SENT",
            (to, token) => messenger.SendInvitationAsync(to, token, institutionName, institutionCode, ct), ct);

    private async Task<bool> SendPasswordLinkAsync(string email, TimeSpan lifetime, string auditCode,
        Func<string, string, Task> send, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(email) || email.Length > 254) return false;
        var user = await store.FindAccountAsync(email.Trim().ToUpperInvariant(), ct);
        if (user is null || !user.IsActive) return false;
        // Never return the token to the browser or persist it in plaintext.
        var token = Base64Url(RandomNumberGenerator.GetBytes(32));
        await store.SaveResetTokenAsync(user.Id, SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token)),
            clock.GetUtcNow().Add(lifetime).UtcDateTime, ct);
        await send(user.Email, token);
        await store.AuditAsync(null, user.Id, auditCode, ct);
        return true;
    }

    public async Task<bool> ConfirmResetAsync(string token, string newPassword, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 128 || !StrongPassword(newPassword))
            return false;
        var hash = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token));
        var userId = await store.ConsumeResetTokenAsync(hash, ct);
        if (userId is null) return false;
        await store.SetPasswordAsync(userId.Value, passwords.Hash(newPassword), ct);
        await store.AuditAsync(null, userId, "AUTH_PASSWORD_CHANGED", ct);
        return true;
    }

    public async Task<bool> DeactivateMemberAsync(TenantIdentity admin, Guid userId, CancellationToken ct)
    {
        await RequireAdminAsync(admin, ct);
        // Prevent an administrator from removing their own last active management session.
        if (userId == Guid.Empty || admin.SubjectId == userId.ToString("D"))
            return false;
        var updated = await store.DeactivateMembershipAsync(admin.TenantId, userId, ct);
        if (updated)
            await store.AuditAsync(admin.TenantId, Guid.Parse(admin.SubjectId), "IDENTITY_MEMBER_DEACTIVATED", ct);
        return updated;
    }

    public async Task<IReadOnlyList<AccountSummary>> UsersAsync(TenantIdentity admin, CancellationToken ct)
    {
        await RequireAdminAsync(admin, ct);
        return await store.ListUsersAsync(admin.TenantId, ct);
    }

    /// <returns>False when the account was created but the activation email could not be sent.</returns>
    public async Task<bool> InviteAsync(TenantIdentity admin, string email, string displayName, string role, CancellationToken ct)
    {
        await RequireAdminAsync(admin, ct);
        if (string.IsNullOrWhiteSpace(email) || email.Length > 254 || !email.Contains('@') ||
            string.IsNullOrWhiteSpace(displayName) || displayName.Length > 160 ||
            role is not ("MEMBER" or "ADMIN"))
            throw new ArgumentException("Invalid user details.");
        // Random unusable initial password; new user activates through one-time reset email.
        var disabledPassword = passwords.Hash(Base64Url(RandomNumberGenerator.GetBytes(48)));
        await store.CreateUserMembershipAsync(admin.TenantId, email.Trim(), displayName.Trim(), disabledPassword, role, ct);
        await store.AuditAsync(admin.TenantId, Guid.Parse(admin.SubjectId), "IDENTITY_INVITE", ct);
        // The membership is committed by now, so a mail failure must not be reported as a failed invite.
        try { return await SendInvitationAsync(email, null, null, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return false; }
    }

    public async Task GrantPermissionAsync(TenantIdentity admin, string permission, CancellationToken ct)
    {
        await RequireAdminAsync(admin, ct);
        if (!KnownPermissions.All.Contains(permission))
            throw new ArgumentException("Unknown permission.", nameof(permission));
        await store.AddRolePermissionAsync(admin.TenantId, permission, ct);
        await store.AuditAsync(admin.TenantId, Guid.Parse(admin.SubjectId), "IDENTITY_PERMISSION_GRANTED", ct);
    }

    public async Task<bool> GrantCampusAsync(TenantIdentity admin, string subjectId, Guid campusId, CancellationToken ct)
    {
        await RequireAdminAsync(admin, ct);
        if (!Guid.TryParse(subjectId, out _) || campusId == Guid.Empty)
            return false;
        var result = await store.GrantCampusAsync(admin.TenantId, subjectId, campusId, ct);
        if (result)
            await store.AuditAsync(admin.TenantId, Guid.Parse(admin.SubjectId), "IDENTITY_CAMPUS_GRANTED", ct);
        return result;
    }

    public Task<bool> AllowedAsync(TenantIdentity identity, string permission, Guid? campusId, CancellationToken ct)
        => store.HasPermissionAsync(identity, permission, campusId, ct);

    private async Task RequireAdminAsync(TenantIdentity identity, CancellationToken ct)
    {
        if (!Guid.TryParse(identity.SubjectId, out _) || !await store.IsAdminAsync(identity, ct))
            throw new UnauthorizedAccessException("Tenant administrator access required.");
    }

    public static bool StrongPassword(string? value) =>
        value is { Length: >= 12 and <= 128 } &&
        value.Any(char.IsUpper) && value.Any(char.IsLower) &&
        value.Any(char.IsDigit) && value.Any(ch => !char.IsLetterOrDigit(ch));

    private static string Base64Url(byte[] value) =>
        Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
