using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using EduVerse.Contracts;
using EduVerse.Infrastructure.Messaging;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MySqlConnector;
using Xunit;

namespace EduVerse.Api.Tests;

/// <summary>Announcement audiences and email copies of notifications, against real MySQL with a fake sender.</summary>
public sealed class MessagingTests : IAsyncLifetime
{
    private readonly string? connection = Environment.GetEnvironmentVariable("EDUVERSE_TEST_MYSQL");
    private const string Password = "Messaging-Secure-Password-2026!";
    private readonly Guid tenant = Guid.NewGuid(), campus = Guid.NewGuid();
    private readonly string slug = "msg-" + Guid.NewGuid().ToString("N");

    private sealed record Account(Guid Id, string Email);
    private Account admin = null!, employee = null!, parent = null!, plain = null!;

    private sealed class FakeEmail : IMessageChannel
    {
        public List<OutboundMessage> Sent { get; } = [];
        public bool Fail { get; set; }
        public string Channel => "EMAIL";
        public Task SendAsync(OutboundMessage message, CancellationToken ct)
        {
            if (Fail) throw new TimeoutException("The mail server did not respond in time.");
            lock (Sent) Sent.Add(message);
            return Task.CompletedTask;
        }
    }

    private async Task Execute(string sql, params (string Key, object Value)[] args)
    {
        await using var db = new MySqlConnection(connection);
        await db.OpenAsync();
        await using var cmd = new MySqlCommand(sql, db);
        foreach (var (key, value) in args) cmd.Parameters.AddWithValue(key, value);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task InitializeAsync()
    {
        if (string.IsNullOrWhiteSpace(connection)) return;
        var t = tenant.ToString("D");
        await Execute("INSERT INTO tenants(id,slug,display_name,kind) VALUES(@t,@slug,'Message School','School')",
            ("@t", t), ("@slug", slug));
        await Execute("INSERT INTO institution_subscriptions(tenant_id,plan_code) VALUES(@t,'PILOT')", ("@t", t));
        await Execute("INSERT INTO campuses(id,tenant_id,code,display_name) VALUES(@c,@t,'MAIN','Main')",
            ("@c", campus.ToString("D")), ("@t", t));
        var hash = new PasswordHasher<object>().HashPassword(new object(), Password);
        async Task<Account> User(string role)
        {
            var account = new Account(Guid.NewGuid(), Guid.NewGuid().ToString("N") + "@example.org");
            await Execute("INSERT INTO identity_users(id,email,email_normalized,display_name,password_hash) VALUES(@id,@email,@normal,'Message User',@hash)",
                ("@id", account.Id.ToString("D")), ("@email", account.Email),
                ("@normal", account.Email.ToUpperInvariant()), ("@hash", hash));
            await Execute("INSERT INTO tenant_memberships(tenant_id,subject_id,role_code) VALUES(@t,@u,@role)",
                ("@t", t), ("@u", account.Id.ToString("D")), ("@role", role));
            return account;
        }
        admin = await User("ADMIN");
        employee = await User("MEMBER");
        parent = await User("MEMBER");
        plain = await User("MEMBER");
        await Execute("INSERT INTO hr_employees(id,tenant_id,campus_id,employee_number,user_subject_id,given_name,family_name,joined_on,employee_type,status) VALUES(UUID(),@t,@c,'E1',@u,'Office','Staff','2026-06-01','STAFF','ACTIVE')",
            ("@t", t), ("@c", campus.ToString("D")), ("@u", employee.Id.ToString("D")));
    }

    private WebApplicationFactory<Program> Host(string mode, FakeEmail email) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(web =>
        {
            web.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["ConnectionStrings:EduVerse"] = connection,
                    ["Messaging:Mode"] = mode,
                    ["Messaging:WorkerEnabled"] = "false"
                }));
            web.ConfigureTestServices(services =>
            {
                services.RemoveAll<IMessageChannel>();
                services.AddSingleton<IMessageChannel>(email);
            });
        });

    private async Task<HttpClient> SignIn(WebApplicationFactory<Program> host, Account account)
    {
        var client = host.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        using var response = await client.PostAsJsonAsync("/api/v1/identity/login",
            new LoginRequest(slug, account.Email, Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var token = await response.Content.ReadFromJsonAsync<LoginResponse>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token!.AccessToken);
        return client;
    }

    private static async Task Post(HttpClient client, string path, object payload)
    {
        using var response = await client.PostAsJsonAsync(path, payload);
        Assert.True(response.IsSuccessStatusCode, path + " returned " + (int)response.StatusCode);
    }

    private Task Announce(HttpClient office, string title, string audience) => Post(office,
        "/api/v1/learning/announcements", new AnnouncementCreate(campus, title, "Body of " + title, audience));

    private static async Task<string[]> Titles(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement>("/api/v1/notifications")).GetProperty("items")
            .EnumerateArray().Select(x => x.GetProperty("title").GetString()!).Order().ToArray();

    // The queue is shared with other tests' institutions, so drain well past one batch.
    private static Task Dispatch(WebApplicationFactory<Program> host) =>
        host.Services.GetRequiredService<MessageDispatcher>().RunOnceAsync(500, CancellationToken.None);

    private static async Task<(string Subject, string Status)[]> Log(HttpClient office) =>
        (await office.GetFromJsonAsync<JsonElement>("/api/v1/messaging")).GetProperty("recent").EnumerateArray()
            .Select(x => (x.GetProperty("subject").GetString()!, x.GetProperty("status").GetString()!)).ToArray();

    [Fact]
    public async Task StaffAndParentAnnouncementsReachOnlyThoseGroups()
    {
        if (connection is null) return;
        using var host = Host("Test", new FakeEmail());
        using var office = await SignIn(host, admin);
        var student = Guid.NewGuid();
        var created = await office.PostAsJsonAsync("/api/v1/students",
            new StudentCreate(campus, null, "Message", "Student", new DateOnly(2013, 4, 1)));
        student = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await Post(office, $"/api/v1/students/{student:D}/guardians?campusId={campus:D}",
            new GuardianCreate("Guardian", "MOTHER", null, parent.Email, true));
        await Post(office, "/api/v1/ownership/links",
            new { campusId = campus, studentId = student, userId = parent.Id, relationship = "PARENT" });

        await Announce(office, "Staff meeting", "STAFF");
        await Announce(office, "Parents evening", "GUARDIANS");

        using var staff = await SignIn(host, employee);
        using var family = await SignIn(host, parent);
        using var other = await SignIn(host, plain);
        Assert.Equal(["Staff meeting"], await Titles(staff));
        Assert.Equal(["Parents evening"], await Titles(family));
        Assert.Empty(await Titles(other));
        Assert.Equal(["Parents evening", "Staff meeting"], await Titles(office));
    }

    [Fact]
    public async Task EmailCopiesFollowTheSchoolSwitchAndEachPersonsChoice()
    {
        if (connection is null) return;
        var email = new FakeEmail();
        using var host = Host("Live", email);
        using var office = await SignIn(host, admin);
        using var member = await SignIn(host, plain);
        bool Mine(OutboundMessage m) => m.Address == plain.Email;

        // Off by default: nothing is queued, and turning it on later does not send history.
        await Announce(office, "Before switching on", "ALL");
        await Dispatch(host);
        Assert.Empty(await Log(office));
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync("/api/v1/messaging")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await member.PostAsJsonAsync("/api/v1/messaging/email", new { enabled = true })).StatusCode);

        await Post(office, "/api/v1/messaging/email", new { enabled = true });
        await Announce(office, "Holiday", "ALL");
        await Dispatch(host);
        await Dispatch(host);
        var received = Assert.Single(email.Sent, Mine);
        Assert.Equal("Message School: Holiday", received.Subject);
        Assert.Contains("Body of Holiday", received.Body);
        Assert.Equal(4, (await Log(office)).Count(x => x == ("Holiday", "SENT")));

        await Post(member, "/api/v1/notifications/email", new { enabled = false });
        Assert.False((await member.GetFromJsonAsync<JsonElement>("/api/v1/notifications"))
            .GetProperty("emailCopies").GetBoolean());
        await Announce(office, "Exam dates", "ALL");
        await Dispatch(host);
        Assert.Single(email.Sent, Mine);

        // A failing mail server leaves the message waiting for another attempt.
        email.Fail = true;
        await Announce(office, "Bus timings", "ALL");
        await Dispatch(host);
        Assert.Equal(3, (await Log(office)).Count(x => x == ("Bus timings", "PENDING")));
    }

    [Fact]
    public async Task TestModeRecordsMessagesWithoutSendingThem()
    {
        if (connection is null) return;
        var email = new FakeEmail();
        using var host = Host("Test", email);
        using var office = await SignIn(host, admin);
        await Post(office, "/api/v1/messaging/email", new { enabled = true });
        await Announce(office, "Library week", "ALL");
        await Dispatch(host);
        Assert.Equal(4, (await Log(office)).Count(x => x == ("Library week", "TEST")));
        Assert.DoesNotContain(email.Sent, m => m.Address == plain.Email);
    }

    public Task DisposeAsync() => Task.CompletedTask;
}
