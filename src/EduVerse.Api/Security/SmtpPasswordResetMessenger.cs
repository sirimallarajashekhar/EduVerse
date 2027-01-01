using EduVerse.Application.Identity;
using EduVerse.Infrastructure.Messaging;

namespace EduVerse.Api.Security;

/// <summary>Sends password links through configured SMTP. Never places reset secrets in logs or API responses.</summary>
public sealed class SmtpPasswordResetMessenger(IConfiguration config) : IPasswordResetMessenger
{
    public PasswordLinkDelivery Delivery
    {
        get
        {
            if (!TryGetBaseUrl(out var url) || string.IsNullOrWhiteSpace(config["PasswordReset:Smtp:From"]))
                return PasswordLinkDelivery.NotConfigured;
            if (!string.IsNullOrWhiteSpace(config["PasswordReset:Smtp:PickupDirectory"]))
                return url.IsLoopback ? PasswordLinkDelivery.Folder : PasswordLinkDelivery.NotConfigured;
            return string.IsNullOrWhiteSpace(config["PasswordReset:Smtp:Host"])
                ? PasswordLinkDelivery.NotConfigured : PasswordLinkDelivery.Email;
        }
    }

    public Task SendAsync(string email, string token, CancellationToken ct)
    {
        var link = PasswordLink(token);
        return DeliverAsync(email, "EduVerse password reset",
            "To set your EduVerse password, open this one-time link (valid for 15 minutes):\n" + link.Url, ct);
    }

    public Task SendInvitationAsync(string email, string token, string? institutionName, string? institutionCode,
        CancellationToken ct)
    {
        var link = PasswordLink(token);
        var signIn = new Uri(link.Base, "/account/login");
        var forgot = new Uri(link.Base, "/account/password-reset");
        var body = (institutionName is null
                ? "You have been given access to EduVerse."
                : $"{institutionName} is now set up on EduVerse (institution code: {institutionCode}).") +
            "\n\n1. Set your password with this one-time link (valid for 24 hours):\n" + link.Url +
            "\n\n2. Sign in with this email address and your password:\n" + signIn +
            "\n\nIf the link has expired, request a new one here:\n" + forgot +
            "\n\nIf you already have an EduVerse password, you can sign in with it straight away.";
        return DeliverAsync(email, "Your EduVerse account: set your password", body, ct);
    }

    private (Uri Base, string Url) PasswordLink(string token)
    {
        var baseUrl = config["PasswordReset:Url"]
            ?? throw new InvalidOperationException("PasswordReset:Url is not configured.");
        if (!TryGetBaseUrl(out var uri))
            throw new InvalidOperationException("PasswordReset:Url must be HTTPS.");
        return (uri, baseUrl.TrimEnd('/') + "?token=" + Uri.EscapeDataString(token));
    }

    // Plain HTTP is accepted for this computer only (local testing).
    private bool TryGetBaseUrl(out Uri url) =>
        Uri.TryCreate(config["PasswordReset:Url"], UriKind.Absolute, out url!) &&
        (url.Scheme == Uri.UriSchemeHttps || (url.Scheme == Uri.UriSchemeHttp && url.IsLoopback));

    private Task DeliverAsync(string email, string subject, string body, CancellationToken ct) =>
        new SmtpEmailSender(config).SendAsync(new OutboundMessage(email, subject, body), ct);
}
