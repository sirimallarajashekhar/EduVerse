using System.Security.Cryptography;
using EduVerse.Contracts;
using MySqlConnector;

namespace EduVerse.Api.Security;

public sealed record FeedbackMailAccount(string To,string Sender,string Host,int Port,string Password);
public sealed record SavedFeedbackMail(FeedbackMailAccount? Account,DateTime? UpdatedUtc);

/// <summary>The encrypted feedback mail account and the encrypted copy of each message.</summary>
public sealed class FeedbackStore(string connectionString,SecretBox box)
{
    private const string MailPurpose="feedback-mail";
    private sealed record Content(string Institution,string Name,string Email,string Category,string Message);

    /// <summary>A time without an account means the saved settings cannot be read with the current key.</summary>
    public async Task<SavedFeedbackMail> ReadMail(CancellationToken ct)
    {
        await using var db=await Open(ct);
        await using var query=new MySqlCommand(
            "SELECT settings_cipher,updated_utc FROM platform_feedback_mail WHERE id=1",db);
        await using var reader=await query.ExecuteReaderAsync(ct);
        if(!await reader.ReadAsync(ct))return new SavedFeedbackMail(null,null);
        return new SavedFeedbackMail(TryOpen<FeedbackMailAccount>((byte[])reader[0],MailPurpose),Utc(reader.GetDateTime(1)));
    }

    public async Task SaveMail(FeedbackMailAccount account,Guid operatorId,CancellationToken ct)
    {
        await using var db=await Open(ct);
        await using var save=new MySqlCommand("""
            INSERT INTO platform_feedback_mail(id,settings_cipher,updated_by,updated_utc)
            VALUES(1,@cipher,@operator,UTC_TIMESTAMP(6))
            ON DUPLICATE KEY UPDATE settings_cipher=@cipher,updated_by=@operator,updated_utc=UTC_TIMESTAMP(6)
            """,db);
        save.Parameters.AddWithValue("@cipher",box.Seal(account,MailPurpose));
        save.Parameters.AddWithValue("@operator",operatorId.ToString("D"));
        await save.ExecuteNonQueryAsync(ct);
    }

    public async Task<Guid> AddMessage(FeedbackSender sender,string category,string message,CancellationToken ct)
    {
        var id=Guid.NewGuid();
        await using var db=await Open(ct);
        await using var add=new MySqlCommand("""
            INSERT INTO feedback_messages(id,tenant_id,content_cipher,created_utc)
            VALUES(@id,@t,@cipher,UTC_TIMESTAMP(6))
            """,db);
        add.Parameters.AddWithValue("@id",id.ToString("D"));
        add.Parameters.AddWithValue("@t",sender.TenantId.ToString("D"));
        add.Parameters.AddWithValue("@cipher",
            box.Seal(new Content(sender.Institution,sender.Name,sender.Email,category,message),Purpose(id)));
        await add.ExecuteNonQueryAsync(ct);
        return id;
    }

    public async Task SetDelivery(Guid id,string delivery,CancellationToken ct)
    {
        await using var db=await Open(ct);
        await using var update=new MySqlCommand("UPDATE feedback_messages SET delivery=@delivery WHERE id=@id",db);
        update.Parameters.AddWithValue("@delivery",delivery);
        update.Parameters.AddWithValue("@id",id.ToString("D"));
        await update.ExecuteNonQueryAsync(ct);
    }

    /// <summary>The latest 100 messages across all institutions, for platform operators only.</summary>
    public async Task<IReadOnlyList<FeedbackMessageView>> Messages(CancellationToken ct)
    {
        await using var db=await Open(ct);
        await using var query=new MySqlCommand(
            "SELECT id,created_utc,delivery,content_cipher FROM feedback_messages ORDER BY created_utc DESC,id LIMIT 100",db);
        await using var reader=await query.ExecuteReaderAsync(ct);
        var messages=new List<FeedbackMessageView>();
        while(await reader.ReadAsync(ct))
        {
            var id=reader.GetGuid(0);
            var content=TryOpen<Content>((byte[])reader[3],Purpose(id));
            messages.Add(new FeedbackMessageView(id,Utc(reader.GetDateTime(1)),reader.GetString(2),
                content?.Institution,content?.Name,content?.Email,content?.Category,content?.Message));
        }
        return messages;
    }

    private T? TryOpen<T>(byte[] cipher,string purpose) where T:class
    {
        if(!box.Ready)return null;
        try{return box.Open<T>(cipher,purpose);}
        catch(CryptographicException){return null;}
    }

    private static string Purpose(Guid id)=>"feedback-message:"+id.ToString("D");
    private static DateTime Utc(DateTime value)=>DateTime.SpecifyKind(value,DateTimeKind.Utc);

    private async Task<MySqlConnection> Open(CancellationToken ct)
    {
        var db=new MySqlConnection(connectionString);
        await db.OpenAsync(ct);
        return db;
    }
}
