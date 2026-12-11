using System.Net;
using System.Net.Mail;
using Microsoft.Extensions.Configuration;

namespace EduVerse.Infrastructure.Messaging;

/// <summary>One message to one address, already composed.</summary>
public sealed record OutboundMessage(string Address, string Subject, string Body);

/// <summary>
/// A way of delivering a message. Add an SMS or WhatsApp gateway by implementing this and registering it;
/// the queue, retries, opt-outs and delivery log stay the same.
/// </summary>
public interface IMessageChannel
{
    /// <summary>EMAIL, SMS or WHATSAPP.</summary>
    string Channel { get; }
    Task SendAsync(OutboundMessage message, CancellationToken ct);
}

/// <summary>
/// The configured mail server, shared by password links and notification emails
/// (settings <c>PasswordReset:Smtp:*</c>).
/// </summary>
public sealed class SmtpEmailSender(IConfiguration config) : IMessageChannel
{
    // Shorter than the portal's API timeout, so a slow mail server is reported as "not sent".
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(6);

    public string Channel => "EMAIL";

    public async Task SendAsync(OutboundMessage outbound, CancellationToken ct)
    {
        var from = config["PasswordReset:Smtp:From"]
            ?? throw new InvalidOperationException("PasswordReset:Smtp:From is not configured.");
        using var message = new MailMessage(from, outbound.Address) { Subject = outbound.Subject, Body = outbound.Body };
        using var smtp = new SmtpClient();

        // Local testing without a mail server: write .eml files to a folder instead of sending.
        var pickup = config["PasswordReset:Smtp:PickupDirectory"];
        if (!string.IsNullOrWhiteSpace(pickup))
        {
            if (!Uri.TryCreate(config["PasswordReset:Url"], UriKind.Absolute, out var url) || !url.IsLoopback)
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
