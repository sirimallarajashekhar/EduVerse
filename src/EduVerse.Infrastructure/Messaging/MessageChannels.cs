using System.Net;
using System.Net.Mail;
using Microsoft.Extensions.Configuration;

namespace EduVerse.Infrastructure.Messaging;

/// <summary>One message to one address, already composed.</summary>
public sealed record OutboundMessage(string Address, string Subject, string Body, string? ReplyTo = null);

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

/// <summary>One mail account. PickupDirectory writes .eml files to a folder instead of sending (local testing).</summary>
public sealed record SmtpSettings(string From, string? Host, int Port, string? Username, string? Password,
    string? PickupDirectory = null);

public static class SmtpMail
{
    public const int DefaultPort = 587;
    // Shorter than the portal's API timeout, so a slow mail server is reported as "not sent".
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(6);

    public static async Task SendAsync(SmtpSettings settings, OutboundMessage outbound, CancellationToken ct)
    {
        using var message = new MailMessage(settings.From, outbound.Address)
        {
            Subject = outbound.Subject, Body = outbound.Body
        };
        if (outbound.ReplyTo is not null) message.ReplyToList.Add(outbound.ReplyTo);
        using var smtp = new SmtpClient();
        if (!string.IsNullOrWhiteSpace(settings.PickupDirectory))
        {
            smtp.DeliveryMethod = SmtpDeliveryMethod.SpecifiedPickupDirectory;
            smtp.PickupDirectoryLocation = settings.PickupDirectory;
        }
        else
        {
            smtp.Host = settings.Host ?? throw new InvalidOperationException("The mail server is not configured.");
            smtp.Port = settings.Port;
            smtp.EnableSsl = true;
            smtp.Credentials = new NetworkCredential(settings.Username, settings.Password);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(SendTimeout);
        try { await smtp.SendMailAsync(message, timeout.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("The mail server did not respond in time.");
        }
    }

    /// <summary>Saving mail to a folder is only for an installation whose own address is this computer.</summary>
    public static bool PickupAllowed(IConfiguration config) =>
        Uri.TryCreate(config["PasswordReset:Url"], UriKind.Absolute, out var url) && url.IsLoopback;
}

/// <summary>
/// The configured mail server, shared by password links and notification emails
/// (settings <c>PasswordReset:Smtp:*</c>).
/// </summary>
public sealed class SmtpEmailSender(IConfiguration config) : IMessageChannel
{
    public string Channel => "EMAIL";

    public Task SendAsync(OutboundMessage outbound, CancellationToken ct)
    {
        var from = config["PasswordReset:Smtp:From"]
            ?? throw new InvalidOperationException("PasswordReset:Smtp:From is not configured.");
        var pickup = config["PasswordReset:Smtp:PickupDirectory"];
        if (!string.IsNullOrWhiteSpace(pickup) && !SmtpMail.PickupAllowed(config))
            throw new InvalidOperationException("PasswordReset:Smtp:PickupDirectory is for local testing only.");
        var host = config["PasswordReset:Smtp:Host"];
        if (string.IsNullOrWhiteSpace(pickup) && host is null)
            throw new InvalidOperationException("PasswordReset:Smtp:Host is not configured.");
        return SmtpMail.SendAsync(new SmtpSettings(from, host,
            int.TryParse(config["PasswordReset:Smtp:Port"], out var port) ? port : SmtpMail.DefaultPort,
            config["PasswordReset:Smtp:Username"], config["PasswordReset:Smtp:Password"], pickup), outbound, ct);
    }
}
