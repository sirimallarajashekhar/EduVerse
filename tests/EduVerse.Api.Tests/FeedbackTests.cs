using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using EduVerse.Api.Security;
using EduVerse.Contracts;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using MySqlConnector;
using Xunit;

namespace EduVerse.Api.Tests;

public sealed class FeedbackTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("eduverse-feedback-").FullName;
    private static readonly FeedbackSender Sender =
        new(Guid.NewGuid(), "user-1", "Green Valley School", "Asha", "asha@example.org");

    public void Dispose() => Directory.Delete(folder, recursive: true);

    private Dictionary<string, string?> Settings() => new()
    {
        ["PasswordReset:Url"] = "http://localhost:5002/account/reset",
        ["Feedback:To"] = "owner@example.org",
        ["Feedback:Smtp:From"] = "sender@example.org",
        ["Feedback:Smtp:PickupDirectory"] = folder
    };

    private static FeedbackMailer Mailer(Dictionary<string, string?> settings) =>
        new(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());

    [Fact]
    public async Task EmailUsesTheFeedbackAccountSubjectAndReplyAddress()
    {
        using var mailer = Mailer(Settings());
        Assert.Equal(FeedbackAccepted.Folder, mailer.Delivery);
        await mailer.Send(Sender, "Problem", "The report is blank.", default);
        var mail = await File.ReadAllTextAsync(Assert.Single(Directory.GetFiles(folder, "*.eml")));
        Assert.Contains("Subject: Feedback from EDUVERSE - Green Valley School", mail);
        Assert.Contains("From: sender@example.org", mail);
        Assert.Contains("To: owner@example.org", mail);
        Assert.Contains("Reply-To: asha@example.org", mail);
        Assert.Contains("The report is blank.", mail);
    }

    [Fact]
    public void LineBreaksInAnInstitutionNameCannotAddHeaders()
    {
        var mail = FeedbackMailer.Compose("owner@example.org",
            Sender with { Institution = "Green\r\nBcc: x@example.org" }, "Other", "Hi");
        Assert.Equal("Feedback from EDUVERSE - Green Bcc: x@example.org", mail.Subject);
    }

    [Theory]
    [InlineData("Feedback:To")]
    [InlineData("Feedback:Smtp:Host")]
    [InlineData("Feedback:Smtp:Password")]
    public void NothingIsSentUntilEverySettingIsPresent(string missing)
    {
        var settings = Settings();
        settings.Remove("Feedback:Smtp:PickupDirectory");
        settings["Feedback:Smtp:Host"] = "mail.example.org";
        settings["Feedback:Smtp:Username"] = "sender@example.org";
        settings["Feedback:Smtp:Password"] = "placeholder";
        using (var complete = Mailer(settings)) Assert.Equal(FeedbackAccepted.Email, complete.Delivery);
        settings.Remove(missing);
        using var mailer = Mailer(settings);
        Assert.Null(mailer.Delivery);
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
    }

    /// <summary>Against real MySQL, like the other integration tests: skipped without EDUVERSE_TEST_MYSQL.</summary>
    [Fact]
    public async Task InstitutionComesFromTheSignedInAccount()
    {
        var connection = Environment.GetEnvironmentVariable("EDUVERSE_TEST_MYSQL");
        if (string.IsNullOrWhiteSpace(connection)) return;
        const string password = "Feedback-Secure-Password-2026!";
        string tenant = Guid.NewGuid().ToString("D"), user = Guid.NewGuid().ToString("D");
        string slug = "feedback-" + Guid.NewGuid().ToString("N"), email = Guid.NewGuid().ToString("N") + "@example.org";
        await using (var db = new MySqlConnection(connection))
        {
            await db.OpenAsync();
            await using var seed = new MySqlCommand("""
                INSERT INTO tenants(id,slug,display_name,kind) VALUES(@t,@slug,'Real School','School');
                INSERT INTO institution_subscriptions(tenant_id,plan_code) VALUES(@t,'PILOT');
                INSERT INTO identity_users(id,email,email_normalized,display_name,password_hash) VALUES(@u,@email,@normal,'Asha',@hash);
                INSERT INTO tenant_memberships(tenant_id,subject_id,role_code) VALUES(@t,@u,'MEMBER');
                """, db);
            seed.Parameters.AddWithValue("@t", tenant);
            seed.Parameters.AddWithValue("@u", user);
            seed.Parameters.AddWithValue("@slug", slug);
            seed.Parameters.AddWithValue("@email", email);
            seed.Parameters.AddWithValue("@normal", email.ToUpperInvariant());
            seed.Parameters.AddWithValue("@hash", new PasswordHasher<object>().HashPassword(new object(), password));
            await seed.ExecuteNonQueryAsync();
        }
        var settings = Settings();
        settings["ConnectionStrings:EduVerse"] = connection;
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(web =>
            web.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(settings)));
        using var client = factory.CreateClient();
        using var login = await client.PostAsJsonAsync("/api/v1/identity/login", new LoginRequest(slug, email, password));
        var token = await login.Content.ReadFromJsonAsync<LoginResponse>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token!.AccessToken);

        foreach (var invalid in new[] { new FeedbackRequest("Spam", "Hi"), new FeedbackRequest("Problem", "  "),
                     new FeedbackRequest("Problem", new string('x', FeedbackRequest.MaxMessageLength + 1)) })
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/v1/feedback", invalid)).StatusCode);

        for (var i = 0; i < FeedbackMailer.HourlyLimit; i++)
            Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/v1/feedback",
                new { category = "Problem", message = "Hi", institution = "Forged School" })).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests,
            (await client.PostAsJsonAsync("/api/v1/feedback", new FeedbackRequest("Problem", "Hi"))).StatusCode);
        var files = Directory.GetFiles(folder, "*.eml");
        Assert.Equal(FeedbackMailer.HourlyLimit, files.Length);
        var mail = await File.ReadAllTextAsync(files[0]);
        Assert.Contains("Subject: Feedback from EDUVERSE - Real School", mail);
        Assert.Contains("Reply-To: " + email, mail);
        Assert.DoesNotContain("Forged", mail);
    }
}
