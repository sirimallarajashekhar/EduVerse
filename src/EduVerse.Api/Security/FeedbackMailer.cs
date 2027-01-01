using System.Threading.RateLimiting;
using EduVerse.Application.Tenancy;
using EduVerse.Contracts;
using EduVerse.Infrastructure.Messaging;
using MySqlConnector;

namespace EduVerse.Api.Security;

public sealed record FeedbackSender(Guid TenantId,string SubjectId,string Institution,string Name,string Email);

/// <summary>The signed-in account and its institution, from the validated token only.</summary>
public sealed class FeedbackSenderStore(string connectionString,ITenantContext tenant)
{
    public async Task<FeedbackSender> Read(CancellationToken ct)
    {
        if(!tenant.TryGet(out var actor)||actor is null)throw new UnauthorizedAccessException();
        await using var db=new MySqlConnection(connectionString);
        await db.OpenAsync(ct);
        await using var query=new MySqlCommand("""
            SELECT t.display_name,u.display_name,u.email
            FROM tenants t JOIN identity_users u ON u.id=@actor WHERE t.id=@t
            """,db);
        query.Parameters.AddWithValue("@t",actor.TenantId.ToString("D"));
        query.Parameters.AddWithValue("@actor",actor.SubjectId);
        await using var reader=await query.ExecuteReaderAsync(ct);
        if(!await reader.ReadAsync(ct))throw new UnauthorizedAccessException();
        return new FeedbackSender(actor.TenantId,actor.SubjectId,
            reader.GetString(0),reader.GetString(1),reader.GetString(2));
    }
}

/// <summary>Emails feedback to the EduVerse owner from the mail account saved by a platform operator.</summary>
public sealed class FeedbackMailer(IConfiguration config):IDisposable
{
    public const int HourlyLimit=5;

    private readonly PartitionedRateLimiter<FeedbackSender> limiter=
        PartitionedRateLimiter.Create<FeedbackSender,(Guid,string)>(sender=>
            RateLimitPartition.GetFixedWindowLimiter((sender.TenantId,sender.SubjectId),_=>
                new FixedWindowRateLimiterOptions{PermitLimit=HourlyLimit,Window=TimeSpan.FromHours(1),QueueLimit=0}));

    /// <summary>False once this person has used up the hourly limit.</summary>
    public bool TryTake(FeedbackSender sender)
    {
        using var lease=limiter.AttemptAcquire(sender);
        return lease.IsAcquired;
    }

    /// <summary>Returns EMAIL, or FOLDER when a local test installation saves mail as files
    /// (<c>Feedback:PickupDirectory</c>).</summary>
    public async Task<string> Send(FeedbackMailAccount account,OutboundMessage message,CancellationToken ct)
    {
        var folder=config["Feedback:PickupDirectory"];
        var testing=!string.IsNullOrWhiteSpace(folder);
        if(testing&&!SmtpMail.PickupAllowed(config))
            throw new InvalidOperationException("Feedback:PickupDirectory is for local testing only.");
        await SmtpMail.SendAsync(new SmtpSettings(account.Sender,account.Host,account.Port,
            account.Sender,account.Password,testing?folder:null),message,ct);
        return testing?FeedbackAccepted.Folder:FeedbackAccepted.Email;
    }

    public static OutboundMessage Compose(string to,FeedbackSender sender,string category,string message)=>
        new(to,"Feedback from EDUVERSE - "+OneLine(sender.Institution),
            $"Institution: {OneLine(sender.Institution)}\nFrom: {OneLine(sender.Name)} <{sender.Email}>\nType: {category}\n\n{message}",
            sender.Email);

    // A subject with a line break is rejected by the mail client, and could forge headers in others.
    private static string OneLine(string text)=>
        string.Join(' ',string.Concat(text.Select(x=>char.IsControl(x)?' ':x))
            .Split(' ',StringSplitOptions.RemoveEmptyEntries));

    public void Dispose()=>limiter.Dispose();
}
