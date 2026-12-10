using System.Net;
using System.Net.Mail;
using EduVerse.Application.Identity;

namespace EduVerse.Api.Security;

/// <summary>Sends password links through configured SMTP. Never places reset secrets in logs or API responses.</summary>
public sealed class SmtpPasswordResetMessenger(IConfiguration config) : IPasswordResetMessenger
{
    // Shorter than the portal's API timeout, so a slow mail server is reported as "not sent".
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(6);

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
        // Plain HTTP is accepted for this computer only (local testing).
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) ||
            !(uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)))
            throw new InvalidOperationException("PasswordReset:Url must be HTTPS.");
        return (uri, baseUrl.TrimEnd('/') + "?token=" + Uri.EscapeDataString(token));
    }

    private async Task DeliverAsync(string email, string subject, string body, CancellationToken ct)
    {
        var from = config["PasswordReset:Smtp:From"]
            ?? throw new InvalidOperationException("PasswordReset:Smtp:From is not configured.");
        using var message = new MailMessage(from, email) { Subject = subject, Body = body };
        using var smtp = new SmtpClient();

        // Local testing without a mail server: write .eml files to a folder instead of sending.
        var pickup = config["PasswordReset:Smtp:PickupDirectory"];
        if (!string.IsNullOrWhiteSpace(pickup))
        {
            if (!new Uri(config["PasswordReset:Url"]!).IsLoopback)
                throw new InvalidOperationException("PasswordReset:Smtp:PickupDirectory is for local testing only.");
            smtp.DeliveryMethod = SmtpDeliveryMethod.SpecifiedPickupDirectory;
            smtp.PickupDirectoryLocation = pickup;
        }
        else
        {
            smtp.Host = config["PasswordReset:Smtp:Host"]
                ?? throw new InvalidOperationException("PasswordReset:Smtp:Host is not configured.");
            smtp.Port = int.TryParse(config["PasswordReset:Smtp:Port"], out var port) ? port : 587;
            smtp.EnableSsl = true;
            smtp.Credentials = new NetworkCredential(
                config["PasswordReset:Smtp:Username"], config["PasswordReset:Smtp:Password"]);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(SendTimeout);
        try { await smtp.SendMailAsync(message, timeout.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("The mail server did not respond in time.");
        }
    }
}
