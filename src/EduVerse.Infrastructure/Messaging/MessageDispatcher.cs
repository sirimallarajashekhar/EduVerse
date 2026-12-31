using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MySqlConnector;

namespace EduVerse.Infrastructure.Messaging;

/// <summary>
/// Queues an email copy of each new in-app notification and delivers the queue with retries.
/// Unless <c>Messaging:Mode</c> is <c>Live</c>, nothing leaves the server: messages are recorded as TEST.
/// At-least-once: a crash between sending and recording can send a message twice.
/// </summary>
public sealed class MessageDispatcher(IConfiguration configuration, IEnumerable<IMessageChannel> channels,
    ILogger<MessageDispatcher> logger)
{
    private const int MaxAttempts = 5;

    public bool Live => string.Equals(configuration["Messaging:Mode"], "Live", StringComparison.OrdinalIgnoreCase);

    // Only recent notifications from after the institution turned email on, so enabling it sends no history.
    private const string QueueSql = """
        INSERT IGNORE INTO outbound_messages(id,tenant_id,channel,notification_id,recipient_subject,
          recipient_address,subject,body,next_attempt_utc,created_utc)
        SELECT UUID(),n.tenant_id,'EMAIL',n.id,n.recipient_subject,u.email,n.title,
          IF(a.id IS NULL,'',n.body),UTC_TIMESTAMP(6),UTC_TIMESTAMP(6)
        FROM learning_notifications n
        JOIN messaging_settings s ON s.tenant_id=n.tenant_id AND s.email_enabled=1
          AND n.delivered_utc>=s.email_enabled_utc
        JOIN tenant_memberships m ON m.tenant_id=n.tenant_id AND m.subject_id=n.recipient_subject AND m.is_active=1
        JOIN identity_users u ON u.id=n.recipient_subject AND u.is_active=1
        LEFT JOIN learning_announcements a ON a.tenant_id=n.tenant_id AND a.id=n.source_id
        LEFT JOIN message_opt_outs o ON o.tenant_id=n.tenant_id AND o.subject_id=n.recipient_subject
          AND o.channel='EMAIL'
        WHERE n.delivered_utc>=UTC_TIMESTAMP(6)-INTERVAL 1 DAY AND n.status='DELIVERED' AND o.subject_id IS NULL
          AND NOT EXISTS(SELECT 1 FROM outbound_messages q WHERE q.notification_id=n.id AND q.channel='EMAIL')
        """;

    /// <summary>One pass: queue what is new, then work through up to <paramref name="limit"/> due messages.</summary>
    public async Task RunOnceAsync(int limit, CancellationToken ct)
    {
        var connectionString = configuration.GetConnectionString("EduVerse")
            ?? throw new InvalidOperationException("Messaging requires MySQL connection configuration.");
        await using var db = new MySqlConnection(connectionString);
        await db.OpenAsync(ct);
        await using (var queue = new MySqlCommand(QueueSql, db))
            await queue.ExecuteNonQueryAsync(ct);
        for (var i = 0; i < limit; i++)
        {
            var claimed = await ClaimAsync(db, ct);
            if (claimed is null) return;
            await DeliverAsync(db, claimed, ct);
        }
    }

    private sealed record Claimed(string Id, string Channel, string Address, string Subject, string Body,
        string Institution, int Attempts, bool StillWanted);

    private static async Task<Claimed?> ClaimAsync(MySqlConnection db, CancellationToken ct)
    {
        await using var tx = await db.BeginTransactionAsync(ct);
        Claimed claimed;
        await using (var select = new MySqlCommand("""
            SELECT q.id,q.channel,q.recipient_address,q.subject,q.body,t.display_name,q.attempts+1,
              EXISTS(SELECT 1 FROM messaging_settings s WHERE s.tenant_id=q.tenant_id AND s.email_enabled=1)
              AND NOT EXISTS(SELECT 1 FROM message_opt_outs o WHERE o.tenant_id=q.tenant_id
                AND o.subject_id=q.recipient_subject AND o.channel=q.channel)
              AND EXISTS(SELECT 1 FROM tenant_memberships m JOIN identity_users u ON u.id=m.subject_id
                WHERE m.tenant_id=q.tenant_id AND m.subject_id=q.recipient_subject AND m.is_active=1 AND u.is_active=1)
            FROM outbound_messages q JOIN tenants t ON t.id=q.tenant_id
            WHERE q.status='PENDING' AND q.next_attempt_utc<=UTC_TIMESTAMP(6)
            ORDER BY q.next_attempt_utc LIMIT 1 FOR UPDATE OF q SKIP LOCKED
            """, db, tx))
        {
            await using var reader = await select.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct)) return null;
            claimed = new Claimed(reader.GetGuid(0).ToString("D"), reader.GetString(1), reader.GetString(2),
                reader.GetString(3), reader.GetString(4), reader.GetString(5),
                Convert.ToInt32(reader.GetValue(6)), Convert.ToInt32(reader.GetValue(7)) == 1);
        }
        // Hold it back while it is being sent, without keeping a row lock open during the network call.
        await using (var hold = new MySqlCommand("""
            UPDATE outbound_messages SET attempts=attempts+1,
              next_attempt_utc=UTC_TIMESTAMP(6)+INTERVAL 5 MINUTE WHERE id=@id
            """, db, tx))
        {
            hold.Parameters.AddWithValue("@id", claimed.Id);
            await hold.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
        return claimed;
    }

    private async Task DeliverAsync(MySqlConnection db, Claimed message, CancellationToken ct)
    {
        var channel = channels.FirstOrDefault(c => c.Channel == message.Channel);
        string status;
        string? error = null;
        if (!message.StillWanted) status = "SKIPPED";
        else if (!Live) status = "TEST";
        else
        {
            try
            {
                if (channel is null) throw new InvalidOperationException("No sender for this channel.");
                await channel.SendAsync(Compose(message), ct);
                status = "SENT";
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                status = message.Attempts >= MaxAttempts ? "FAILED" : "PENDING";
                error = ex.Message.Length > 300 ? ex.Message[..300] : ex.Message;
                logger.LogWarning("Message {MessageId} was not sent; attempt {Attempt}; {Error}",
                    message.Id, message.Attempts, ex.GetType().Name);
            }
        }
        await using var update = new MySqlCommand("""
            UPDATE outbound_messages SET status=@status,last_error=@error,
              sent_utc=IF(@status='SENT',UTC_TIMESTAMP(6),NULL),
              next_attempt_utc=UTC_TIMESTAMP(6)+INTERVAL @wait MINUTE
            WHERE id=@id
            """, db);
        update.Parameters.AddWithValue("@id", message.Id);
        update.Parameters.AddWithValue("@status", status);
        update.Parameters.AddWithValue("@error", (object?)error ?? DBNull.Value);
        update.Parameters.AddWithValue("@wait", message.Attempts * message.Attempts);
        await update.ExecuteNonQueryAsync(ct);
    }

    private OutboundMessage Compose(Claimed message)
    {
        var signIn = Uri.TryCreate(configuration["PasswordReset:Url"], UriKind.Absolute, out var url)
            ? "\n\nSign in: " + new Uri(url, "/account/login") : "";
        var body = (message.Body.Length > 0 ? message.Body : "You have a new message. Sign in to EduVerse to read it.") +
            signIn + "\n\nTo stop these emails, open the notification bell and untick \"Email me a copy\".";
        var subject = (message.Institution + ": " + message.Subject).ReplaceLineEndings(" ");
        return new OutboundMessage(message.Address, subject, body);
    }
}

/// <summary>Runs the dispatcher every few seconds when <c>Messaging:WorkerEnabled</c> is true.</summary>
public sealed class MessageWorker(IConfiguration configuration, MessageDispatcher dispatcher,
    ILogger<MessageWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!(bool.TryParse(configuration["Messaging:WorkerEnabled"], out var enabled) && enabled))
        {
            logger.LogInformation("Message worker is disabled; configure Messaging:WorkerEnabled to enable.");
            return;
        }
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await dispatcher.RunOnceAsync(20, stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (MySqlException ex) { logger.LogError(ex, "Message delivery pass failed."); }
            await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
        }
    }
}
