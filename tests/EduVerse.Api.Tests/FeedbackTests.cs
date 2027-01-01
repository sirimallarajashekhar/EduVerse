using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using EduVerse.Api.Security;
using EduVerse.Contracts;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;
using Xunit;

namespace EduVerse.Api.Tests;

public sealed class FeedbackTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("eduverse-feedback-").FullName;
    private static readonly FeedbackSender Sender =
        new(Guid.NewGuid(), "user-1", "Green Valley School", "Asha", "asha@example.org");

    public void Dispose() => Directory.Delete(folder, recursive: true);

    private static readonly FeedbackMailAccount Account =
        new("owner@example.org", "sender@example.org", "mail.example.org", 587, "placeholder");

    private Dictionary<string, string?> Settings() => new()
    {
        ["PasswordReset:Url"] = "http://localhost:5002/account/reset",
        ["Feedback:PickupDirectory"] = folder,
        ["Encryption:Key"] = NewKey()
    };

    private static string NewKey() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    private static IConfiguration Config(Dictionary<string, string?> settings) =>
        new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
    private static FeedbackMailer Mailer(Dictionary<string, string?> settings) => new(Config(settings));
    private static SecretBox Box(string? key) => new(Config(new() { ["Encryption:Key"] = key }));

    [Fact]
    public async Task EmailUsesTheFeedbackAccountSubjectAndReplyAddress()
    {
        using var mailer = Mailer(Settings());
        Assert.Equal(FeedbackAccepted.Folder, await mailer.Send(Account,
            FeedbackMailer.Compose(Account.To, Sender, "Problem", "The report is blank."), default));
        var mail = await File.ReadAllTextAsync(Assert.Single(Directory.GetFiles(folder, "*.eml")));
        Assert.Contains("Subject: Feedback from EDUVERSE - Green Valley School", mail);
        Assert.Contains("From: sender@example.org", mail);
        Assert.Contains("To: owner@example.org", mail);
        Assert.Contains("Reply-To: asha@example.org", mail);
        Assert.Contains("The report is blank.", mail);
    }

    [Fact]
    public async Task TheTestFolderIsRefusedOnARealInstallation()
    {
        var settings = Settings();
        settings["PasswordReset:Url"] = "https://school.example.org/account/reset";
        using var mailer = Mailer(settings);
        await Assert.ThrowsAsync<InvalidOperationException>(() => mailer.Send(Account,
            FeedbackMailer.Compose(Account.To, Sender, "Problem", "Hi"), default));
        Assert.Empty(Directory.GetFiles(folder));
    }

    [Fact]
    public void EncryptedValuesNeedTheSameKeyAndPurposeAndRejectChanges()
    {
        var key = NewKey();
        var box = Box(key);
        var sealedValue = box.Seal(Account, "mail");
        Assert.Equal(Account, Box(key).Open<FeedbackMailAccount>(sealedValue, "mail"));
        Assert.DoesNotContain("placeholder", Encoding.Latin1.GetString(sealedValue));
        Assert.NotEqual(sealedValue, box.Seal(Account, "mail"));
        Assert.ThrowsAny<CryptographicException>(() => Box(NewKey()).Open<FeedbackMailAccount>(sealedValue, "mail"));
        Assert.ThrowsAny<CryptographicException>(() => box.Open<FeedbackMailAccount>(sealedValue, "other"));
        sealedValue[^1] ^= 1;
        Assert.ThrowsAny<CryptographicException>(() => box.Open<FeedbackMailAccount>(sealedValue, "mail"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not base64!")]
    [InlineData("c2hvcnQ=")]
    public void AMissingOrWeakKeyIsNotUsed(string? key)
    {
        Assert.False(Box(key).Ready);
        Assert.Throws<InvalidOperationException>(() => Box(key).Seal("x", "mail"));
    }

    [Fact]
    public void LineBreaksInAnInstitutionNameCannotAddHeaders()
    {
        var mail = FeedbackMailer.Compose("owner@example.org",
            Sender with { Institution = "Green\r\nBcc: x@example.org" }, "Other", "Hi");
        Assert.Equal("Feedback from EDUVERSE - Green Bcc: x@example.org", mail.Subject);
    }

    [Fact]
    public void TheHourlyLimitIsPerPerson()
    {
        using var mailer = Mailer(Settings());
        for (var i = 0; i < FeedbackMailer.HourlyLimit; i++) Assert.True(mailer.TryTake(Sender));
        Assert.False(mailer.TryTake(Sender));
        Assert.True(mailer.TryTake(Sender with { SubjectId = "user-2" }));
    }

    [Fact]
    public async Task ApiRequiresSignIn()
    {
        using var factory = new WebApplicationFactory<Program>();
        using var client = factory.CreateClient();
        using var response = await client.PostAsJsonAsync("/api/v1/feedback", new FeedbackRequest("Problem", "Hi"));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await client.GetAsync("/api/v1/platform-admin/feedback/messages")).StatusCode);
    }

    /// <summary>Against real MySQL, like the other integration tests: does nothing without EDUVERSE_TEST_MYSQL.</summary>
    [Fact]
    public async Task FeedbackIsStoredEncryptedAndEmailedWithTheSavedAccount()
    {
        var connection = Environment.GetEnvironmentVariable("EDUVERSE_TEST_MYSQL");
        if (string.IsNullOrWhiteSpace(connection)) return;
        const string password = "Feedback-Secure-Password-2026!", mailPassword = "abcd efgh ijkl mnop";
        string tenant = Guid.NewGuid().ToString("D"), member = Guid.NewGuid().ToString("D"), owner = Guid.NewGuid().ToString("D");
        string slug = "feedback-" + Guid.NewGuid().ToString("N"), email = Guid.NewGuid().ToString("N") + "@example.org",
            ownerEmail = Guid.NewGuid().ToString("N") + "@example.org";
        await using var db = new MySqlConnection(connection);
        await db.OpenAsync();
        await using (var seed = new MySqlCommand("""
            INSERT INTO tenants(id,slug,display_name,kind) VALUES(@t,@slug,'Real School','School');
            INSERT INTO institution_subscriptions(tenant_id,plan_code) VALUES(@t,'PILOT');
            INSERT INTO identity_users(id,email,email_normalized,display_name,password_hash) VALUES
              (@u,@email,UPPER(@email),'Asha',@hash),(@o,@ownerEmail,UPPER(@ownerEmail),'Operator',@hash);
            INSERT INTO tenant_memberships(tenant_id,subject_id,role_code) VALUES(@t,@u,'ADMIN');
            INSERT INTO platform_operators(user_id) VALUES(@o);
            DELETE FROM platform_feedback_mail;
            """, db))
        {
            foreach (var (name, value) in new[] { ("@t", tenant), ("@u", member), ("@o", owner), ("@slug", slug),
                         ("@email", email), ("@ownerEmail", ownerEmail),
                         ("@hash", new PasswordHasher<object>().HashPassword(new object(), password)) })
                seed.Parameters.AddWithValue(name, value);
            await seed.ExecuteNonQueryAsync();
        }
        async Task<byte[]> Cipher(string sql)
        {
            await using var query = new MySqlCommand(sql, db);
            query.Parameters.AddWithValue("@t", tenant);
            return (byte[])(await query.ExecuteScalarAsync())!;
        }
        WebApplicationFactory<Program> Api(Dictionary<string, string?> settings)
        {
            settings["ConnectionStrings:EduVerse"] = connection;
            return new WebApplicationFactory<Program>().WithWebHostBuilder(web =>
                web.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(settings)));
        }
        async Task<HttpClient> SignIn(WebApplicationFactory<Program> api, string path, object credentials)
        {
            var client = api.CreateClient();
            using var login = await client.PostAsJsonAsync(path, credentials);
            var token = await login.Content.ReadFromJsonAsync<LoginResponse>();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token!.AccessToken);
            return client;
        }
        Task<HttpClient> Operator(WebApplicationFactory<Program> api) =>
            SignIn(api, "/api/v1/platform-auth/login", new { email = ownerEmail, password });
        const string admin = "/api/v1/platform-admin/feedback/";

        using var factory = Api(Settings());
        using var school = await SignIn(factory, "/api/v1/identity/login", new LoginRequest(slug, email, password));
        using var platform = await Operator(factory);
        async Task<HttpStatusCode> SaveMail(FeedbackMailSave save) =>
            (await platform.PostAsJsonAsync(admin + "mail", save)).StatusCode;
        async Task<string> Submit(string message)
        {
            using var response = await school.PostAsJsonAsync("/api/v1/feedback",
                new { category = "Problem", message, institution = "Forged School" });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<FeedbackAccepted>())!.Delivery;
        }

        // An institution administrator is not a platform operator.
        Assert.Equal(HttpStatusCode.Forbidden, (await school.GetAsync(admin + "messages")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await school.GetAsync(admin + "mail")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await school.PostAsJsonAsync(admin + "mail",
            new FeedbackMailSave("a@example.org", "b@example.org", "mail.example.org", 587, "x"))).StatusCode);

        // Kept even before any mail account exists.
        Assert.Equal(HttpStatusCode.Conflict, (await platform.PostAsync(admin + "mail/test", null)).StatusCode);
        Assert.Equal(FeedbackAccepted.Stored, await Submit("Before mail is set up"));
        Assert.Empty(Directory.GetFiles(folder));

        var gmail = new FeedbackMailSave("owner@example.org", "sender@example.org", "smtp.gmail.com", 587, mailPassword);
        foreach (var invalid in new[] { gmail with { Password = "" }, gmail with { To = "nobody" },
                     gmail with { Sender = "A <a@example.org>" }, gmail with { Host = "bad host" }, gmail with { Port = 465 } })
            Assert.Equal(HttpStatusCode.BadRequest, await SaveMail(invalid));
        Assert.Equal(HttpStatusCode.NoContent, await SaveMail(gmail));
        // A blank password is kept for a new recipient, but never follows the account to another server or sender.
        Assert.Equal(HttpStatusCode.NoContent, await SaveMail(gmail with { To = "new-owner@example.org", Password = null }));
        Assert.Equal(HttpStatusCode.BadRequest, await SaveMail(gmail with { Host = "evil.example.org", Password = null }));
        Assert.Equal(HttpStatusCode.BadRequest, await SaveMail(gmail with { Sender = "other@example.org", Password = null }));
        Assert.Equal(HttpStatusCode.BadRequest, await SaveMail(gmail with { Port = 25, Password = null }));
        var shown = await platform.GetStringAsync(admin + "mail");
        Assert.Contains("new-owner@example.org", shown);
        Assert.DoesNotContain("abcd", shown);
        var key = factory.Services.GetRequiredService<SecretBox>();
        var mailCipher = await Cipher("SELECT settings_cipher FROM platform_feedback_mail WHERE id=1");
        Assert.DoesNotContain("new-owner", Encoding.Latin1.GetString(mailCipher));
        Assert.Equal("abcdefghijklmnop", key.Open<FeedbackMailAccount>(mailCipher, "feedback-mail").Password);

        Assert.Equal(FeedbackAccepted.Folder, await Submit("Private words"));
        var mail = await File.ReadAllTextAsync(Assert.Single(Directory.GetFiles(folder, "*.eml")));
        Assert.Contains("Subject: Feedback from EDUVERSE - Real School", mail);
        Assert.Contains("To: new-owner@example.org", mail);
        Assert.Contains("Reply-To: " + email, mail);
        Assert.DoesNotContain("Forged", mail);
        var messageCipher = Encoding.Latin1.GetString(await Cipher(
            "SELECT content_cipher FROM feedback_messages WHERE tenant_id=@t ORDER BY created_utc DESC LIMIT 1"));
        foreach (var secret in new[] { "Private words", email, "Real School" }) Assert.DoesNotContain(secret, messageCipher);
        var listed = (await platform.GetFromJsonAsync<List<FeedbackMessageView>>(admin + "messages"))!
            .Where(x => x.Email == email).ToList();
        Assert.Equal(["Private words", "Before mail is set up"], listed.Select(x => x.Message));
        Assert.Equal([FeedbackAccepted.Folder, FeedbackAccepted.Stored], listed.Select(x => x.Delivery));
        Assert.Equal("Real School", listed[0].Institution);

        foreach (var invalid in new[] { new FeedbackRequest("Spam", "Hi"), new FeedbackRequest("Problem", "  "),
                     new FeedbackRequest("Problem", new string('x', FeedbackRequest.MaxMessageLength + 1)) })
            Assert.Equal(HttpStatusCode.BadRequest, (await school.PostAsJsonAsync("/api/v1/feedback", invalid)).StatusCode);
        for (var i = 2; i < FeedbackMailer.HourlyLimit; i++) await Submit("Again");
        Assert.Equal(HttpStatusCode.TooManyRequests,
            (await school.PostAsJsonAsync("/api/v1/feedback", new FeedbackRequest("Problem", "Hi"))).StatusCode);

        // With another key nothing is readable, and the page still loads.
        using var otherKey = Api(Settings());
        using var otherPlatform = await Operator(otherKey);
        var unreadable = (await otherPlatform.GetFromJsonAsync<FeedbackMailView>(admin + "mail"))!;
        Assert.True(unreadable is { KeyReady: true, Unreadable: true, HasPassword: false, To: null });
        Assert.DoesNotContain("Private words", await otherPlatform.GetStringAsync(admin + "messages"));

        // Without a key nothing is saved.
        var keyless = Settings();
        keyless["Encryption:Key"] = "";
        using var noKey = Api(keyless);
        using var lockedSchool = await SignIn(noKey, "/api/v1/identity/login", new LoginRequest(slug, email, password));
        Assert.Equal(HttpStatusCode.ServiceUnavailable,
            (await lockedSchool.PostAsJsonAsync("/api/v1/feedback", new FeedbackRequest("Problem", "Hi"))).StatusCode);
        using var lockedPlatform = await Operator(noKey);
        Assert.Equal(HttpStatusCode.ServiceUnavailable,
            (await lockedPlatform.PostAsJsonAsync(admin + "mail", gmail)).StatusCode);
    }
}
