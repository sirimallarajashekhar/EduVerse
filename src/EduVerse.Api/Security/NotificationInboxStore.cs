using EduVerse.Application.Tenancy;
using EduVerse.Domain;
using MySqlConnector;

namespace EduVerse.Api.Security;

public sealed record InboxItem(Guid Id,string Title,string Body,bool Read,DateTime DeliveredUtc);
public sealed record Inbox(int Unread,IReadOnlyList<InboxItem> Items);

/// <summary>
/// The signed-in account's own notifications across its institution's campuses. Tenant and account come
/// only from the validated token, so no caller can name another inbox.
/// </summary>
public sealed class NotificationInboxStore(string connectionString,ITenantContext tenant)
{
    private const string Mine="""
        FROM learning_notifications n
        JOIN campuses c ON c.tenant_id=n.tenant_id AND c.id=n.campus_id AND c.is_active=1
        WHERE n.tenant_id=@t AND n.recipient_subject=@actor
        """;

    public async Task<Inbox> Read(CancellationToken ct)
    {
        var actor=Actor();
        await using var db=await Open(ct);
        int unread;
        await using(var count=Command(db,actor,"SELECT COUNT(*) "+Mine+" AND n.status='DELIVERED'"))
            unread=Convert.ToInt32(await count.ExecuteScalarAsync(ct));
        var items=new List<InboxItem>();
        await using var list=Command(db,actor,
            "SELECT n.id,n.title,n.body,n.status,n.delivered_utc "+Mine+" ORDER BY n.delivered_utc DESC LIMIT 20");
        await using var reader=await list.ExecuteReaderAsync(ct);
        while(await reader.ReadAsync(ct))
            items.Add(new InboxItem(reader.GetGuid(0),reader.GetString(1),reader.GetString(2),
                reader.GetString(3)=="READ",DateTime.SpecifyKind(reader.GetDateTime(4),DateTimeKind.Utc)));
        return new Inbox(unread,items);
    }

    /// <summary>Marks one notification, or all of them. False when the one named is not the caller's.</summary>
    public async Task<bool> MarkRead(Guid? notification,CancellationToken ct)
    {
        var actor=Actor();
        await using var db=await Open(ct);
        await using var update=Command(db,actor,"""
            UPDATE learning_notifications SET status='READ',read_utc=COALESCE(read_utc,UTC_TIMESTAMP(6))
            WHERE tenant_id=@t AND recipient_subject=@actor
            """+(notification is null?" AND status='DELIVERED'":" AND id=@id"));
        if(notification is Guid id)update.Parameters.AddWithValue("@id",id.ToString("D"));
        var found=await update.ExecuteNonQueryAsync(ct);
        return notification is null||found==1;
    }

    private TenantIdentity Actor()=>tenant.TryGet(out var actor)&&actor is not null
        ?actor:throw new UnauthorizedAccessException();

    private async Task<MySqlConnection> Open(CancellationToken ct)
    {
        var db=new MySqlConnection(connectionString);
        await db.OpenAsync(ct);
        return db;
    }

    private static MySqlCommand Command(MySqlConnection db,TenantIdentity actor,string sql)
    {
        var command=new MySqlCommand(sql,db);
        command.Parameters.AddWithValue("@t",actor.TenantId.ToString("D"));
        command.Parameters.AddWithValue("@actor",actor.SubjectId);
        return command;
    }
}
