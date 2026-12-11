using EduVerse.Application.Administration;
using MySqlConnector;

namespace EduVerse.Infrastructure.MySql;

public sealed partial class MySqlInstitutionAdminStore
{
    public async Task<InstitutionLogo?> LogoAsync(Guid tenantId, CancellationToken ct)
    {
        await using var db=Connection();
        await db.OpenAsync(ct);
        await using var command=new MySqlCommand(
            "SELECT content_type,content FROM institution_logos WHERE tenant_id=@tenant",db);
        Add(command,("@tenant",tenantId.ToString("D")));
        await using var reader=await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct)
            ? new InstitutionLogo(reader.GetString(0),(byte[])reader.GetValue(1))
            : null;
    }

    public async Task SaveLogoAsync(Guid tenantId, InstitutionLogo logo, string subjectId, CancellationToken ct)
    {
        await using var db=Connection();
        await db.OpenAsync(ct);
        await using var command=new MySqlCommand("""
            INSERT INTO institution_logos(tenant_id,content_type,content,updated_by)
            VALUES (@tenant,@type,@content,@subject)
            ON DUPLICATE KEY UPDATE content_type=@type,content=@content,updated_by=@subject
            """,db);
        Add(command,("@tenant",tenantId.ToString("D")),("@type",logo.ContentType),
            ("@content",logo.Content),("@subject",subjectId));
        await command.ExecuteNonQueryAsync(ct);
    }

    public async Task DeleteLogoAsync(Guid tenantId, CancellationToken ct)
    {
        await using var db=Connection();
        await db.OpenAsync(ct);
        await using var command=new MySqlCommand("DELETE FROM institution_logos WHERE tenant_id=@tenant",db);
        Add(command,("@tenant",tenantId.ToString("D")));
        await command.ExecuteNonQueryAsync(ct);
    }
}
