using EduVerse.Application.Identity;
using EduVerse.Application.Tenancy;
using EduVerse.Domain;
using EduVerse.Infrastructure.Messaging;
using MySqlConnector;

namespace EduVerse.Api.Security;

public sealed record DeliveryRecord(string Recipient,string Address,string Subject,string Status,string? Error,DateTime CreatedUtc);
public sealed record MessagingOverview(bool EmailEnabled,bool Live,IReadOnlyList<DeliveryRecord> Recent);

/// <summary>An institution administrator's email switch and delivery log, for their own institution only.</summary>
public sealed class MessagingStore(string connectionString,ITenantContext tenant,IIdentityStore identities,
    MessageDispatcher dispatcher)
{
    public async Task<MessagingOverview> Overview(CancellationToken ct)
    {
        var actor=await Admin(ct);
        await using var db=new MySqlConnection(connectionString);
        await db.OpenAsync(ct);
        bool enabled;
        await using(var setting=new MySqlCommand(
            "SELECT COALESCE((SELECT email_enabled FROM messaging_settings WHERE tenant_id=@t),0)",db))
        {
            setting.Parameters.AddWithValue("@t",actor.TenantId.ToString("D"));
            enabled=Convert.ToInt32(await setting.ExecuteScalarAsync(ct))==1;
        }
        var recent=new List<DeliveryRecord>();
        await using var list=new MySqlCommand("""
            SELECT COALESCE(u.display_name,'Former member'),q.recipient_address,q.subject,q.status,q.last_error,q.created_utc
            FROM outbound_messages q LEFT JOIN identity_users u ON u.id=q.recipient_subject
            WHERE q.tenant_id=@t ORDER BY q.created_utc DESC LIMIT 50
            """,db);
        list.Parameters.AddWithValue("@t",actor.TenantId.ToString("D"));
        await using var reader=await list.ExecuteReaderAsync(ct);
        while(await reader.ReadAsync(ct))
            recent.Add(new DeliveryRecord(reader.GetString(0),reader.GetString(1),reader.GetString(2),reader.GetString(3),
                reader.IsDBNull(4)?null:reader.GetString(4),DateTime.SpecifyKind(reader.GetDateTime(5),DateTimeKind.Utc)));
        return new MessagingOverview(enabled,dispatcher.Live,recent);
    }

    public async Task SetEmailEnabled(bool enabled,CancellationToken ct)
    {
        var actor=await Admin(ct);
        await using var db=new MySqlConnection(connectionString);
        await db.OpenAsync(ct);
        // The start time moves only when email goes from off to on. Assignments run left to right.
        await using var save=new MySqlCommand("""
            INSERT INTO messaging_settings(tenant_id,email_enabled,email_enabled_utc,updated_by)
            VALUES(@t,@on,IF(@on,UTC_TIMESTAMP(6),NULL),@actor)
            ON DUPLICATE KEY UPDATE
              email_enabled_utc=IF(@on AND email_enabled=0,UTC_TIMESTAMP(6),email_enabled_utc),
              email_enabled=@on,updated_by=@actor
            """,db);
        save.Parameters.AddWithValue("@t",actor.TenantId.ToString("D"));
        save.Parameters.AddWithValue("@on",enabled);
        save.Parameters.AddWithValue("@actor",actor.SubjectId);
        await save.ExecuteNonQueryAsync(ct);
    }

    private async Task<TenantIdentity> Admin(CancellationToken ct)=>
        tenant.TryGet(out var actor)&&actor is not null&&await identities.IsAdminAsync(actor,ct)
            ?actor:throw new UnauthorizedAccessException();
}
