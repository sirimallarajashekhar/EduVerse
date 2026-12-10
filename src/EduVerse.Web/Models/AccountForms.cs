namespace EduVerse.Web.Models;

public sealed class LoginForm
{
    /// <summary>Only set when the user picks one of several institutions.</summary>
    public string? TenantSlug { get; set; }
    public string? Email { get; set; }
    public string? Password { get; set; }
    public string? ReturnUrl { get; set; }
    /// <summary>Short-lived encrypted copy of the credentials, used by the institution picker.</summary>
    public string? Ticket { get; set; }
}
public sealed record ChooseInstitutionPage(
    IReadOnlyList<EduVerse.Contracts.InstitutionChoice> Institutions, string Ticket, string? ReturnUrl);
public sealed class ResetRequestForm
{
    public string Email { get; set; } = string.Empty;
}
public sealed class ResetConfirmForm
{
    public string Token { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
}
