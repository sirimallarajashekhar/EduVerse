namespace EduVerse.Contracts;

/// <summary>TenantSlug is optional: it is only needed when the account belongs to several institutions.</summary>
public sealed record LoginRequest(string TenantSlug, string Email, string Password);
public sealed record InstitutionChoice(string Code, string Name);
public sealed record InstitutionSelection(IReadOnlyList<InstitutionChoice> Institutions);
public sealed record LoginResponse(string AccessToken, DateTimeOffset ExpiresUtc,
    string DisplayName, string Email, string SubjectId, Guid TenantId, string RoleCode);
public sealed record SessionRenewed(string AccessToken, DateTimeOffset ExpiresUtc);
public sealed record PasswordResetRequest(string Email);
/// <summary>How password links leave this installation. Never says whether the account exists.</summary>
public sealed record PasswordResetAccepted(string Delivery)
{
    public const string Email = "EMAIL";
    /// <summary>Local testing: saved as files on the computer that runs the API.</summary>
    public const string Folder = "FOLDER";
    public const string NotConfigured = "NOT_CONFIGURED";
}
public sealed record PasswordResetConfirm(string Token, string Password);
public sealed record UserCreateRequest(string Email, string DisplayName, string RoleCode);
public sealed record UserSummary(string Id, string Email, string DisplayName, string RoleCode);
public sealed record PermissionGrantRequest(string RoleCode, string PermissionCode);
public sealed record CampusGrantRequest(string UserId, Guid CampusId);
public sealed record IdentityProfile(string SubjectId, Guid TenantId, string Email, string DisplayName, string RoleCode);
