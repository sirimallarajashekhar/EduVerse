using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using EduVerse.Contracts;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using MySqlConnector;
using Xunit;

namespace EduVerse.Api.Tests;

/// <summary>Own-inbox isolation and who is told about a parent-teacher message, against real MySQL.</summary>
public sealed class NotificationInboxTests : IAsyncLifetime
{
    private readonly string? connection = Environment.GetEnvironmentVariable("EDUVERSE_TEST_MYSQL");
    private const string Password = "Inbox-Secure-Password-2026!";
    private readonly Guid tenant = Guid.NewGuid(), foreignTenant = Guid.NewGuid(), campus = Guid.NewGuid();
    private WebApplicationFactory<Program>? factory;

    private sealed record Account(Guid Id, string Slug, string Email);
    private Account admin = null!, teacher = null!, parent = null!, otherParent = null!, outsider = null!;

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
        var slug = "inbox-" + Guid.NewGuid().ToString("N");
        var foreignSlug = "inbox-" + Guid.NewGuid().ToString("N");
        foreach (var (id, code) in new[] { (tenant, slug), (foreignTenant, foreignSlug) })
        {
            await Execute("INSERT INTO tenants(id,slug,display_name,kind) VALUES(@id,@slug,'Inbox School','School')",
                ("@id", id.ToString("D")), ("@slug", code));
            await Execute("INSERT INTO institution_subscriptions(tenant_id,plan_code) VALUES(@id,'PILOT')",
                ("@id", id.ToString("D")));
        }
        await Execute("INSERT INTO campuses(id,tenant_id,code,display_name) VALUES(@c,@t,'MAIN','Main')",
            ("@c", campus.ToString("D")), ("@t", tenant.ToString("D")));
        var hash = new PasswordHasher<object>().HashPassword(new object(), Password);
        async Task<Account> User(Guid owner, string ownerSlug, string role)
        {
            var account = new Account(Guid.NewGuid(), ownerSlug, Guid.NewGuid().ToString("N") + "@example.org");
            await Execute("INSERT INTO identity_users(id,email,email_normalized,display_name,password_hash) VALUES(@id,@email,@normal,'Inbox User',@hash)",
                ("@id", account.Id.ToString("D")), ("@email", account.Email),
                ("@normal", account.Email.ToUpperInvariant()), ("@hash", hash));
            await Execute("INSERT INTO tenant_memberships(tenant_id,subject_id,role_code) VALUES(@t,@u,@role)",
                ("@t", owner.ToString("D")), ("@u", account.Id.ToString("D")), ("@role", role));
            return account;
        }
        admin = await User(tenant, slug, "ADMIN");
        teacher = await User(tenant, slug, "MEMBER");
        parent = await User(tenant, slug, "MEMBER");
        otherParent = await User(tenant, slug, "MEMBER");
        outsider = await User(foreignTenant, foreignSlug, "ADMIN");
        factory = new WebApplicationFactory<Program>().WithWebHostBuilder(web =>
            web.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
                new Dictionary<string, string?> { ["ConnectionStrings:EduVerse"] = connection })));
    }

    private async Task<HttpClient> SignIn(Account account)
    {
        var client = factory!.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        using var response = await client.PostAsJsonAsync("/api/v1/identity/login",
            new LoginRequest(account.Slug, account.Email, Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var token = await response.Content.ReadFromJsonAsync<LoginResponse>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token!.AccessToken);
        return client;
    }

    private static async Task<JsonElement> Send(HttpClient client, string path, object payload)
    {
        using var response = await client.PostAsJsonAsync(path, payload);
        Assert.True(response.IsSuccessStatusCode, path + " returned " + (int)response.StatusCode);
        return response.StatusCode == HttpStatusCode.NoContent
            ? default : await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<JsonElement> Inbox(HttpClient client) =>
        await client.GetFromJsonAsync<JsonElement>("/api/v1/notifications");

    /// <summary>Titles of the unread notifications, which are then marked read.</summary>
    private static async Task<string[]> Take(HttpClient client)
    {
        var titles = (await Inbox(client)).GetProperty("items").EnumerateArray()
            .Where(x => !x.GetProperty("read").GetBoolean())
            .Select(x => x.GetProperty("title").GetString()!).ToArray();
        using var marked = await client.PostAsync("/api/v1/notifications/read-all", null);
        Assert.Equal(HttpStatusCode.NoContent, marked.StatusCode);
        Assert.Equal(0, (await Inbox(client)).GetProperty("unread").GetInt32());
        return titles;
    }

    [Fact]
    public async Task EachAccountReadsAndMarksOnlyItsOwnInbox()
    {
        if (factory is null) return;
        using var office = await SignIn(admin);
        using var family = await SignIn(parent);
        using var foreign = await SignIn(outsider);
        await Send(office, "/api/v1/learning/announcements",
            new AnnouncementCreate(campus, "Sports day", "Friday on the main ground", "ALL"));

        var inbox = await Inbox(family);
        Assert.Equal(1, inbox.GetProperty("unread").GetInt32());
        var id = inbox.GetProperty("items")[0].GetProperty("id").GetGuid();
        Assert.Equal(0, (await Inbox(foreign)).GetProperty("unread").GetInt32());
        Assert.Equal(HttpStatusCode.NotFound,
            (await foreign.PostAsync($"/api/v1/notifications/{id:D}/read", null)).StatusCode);
        Assert.Equal(1, (await Inbox(family)).GetProperty("unread").GetInt32());

        Assert.Equal(HttpStatusCode.NoContent,
            (await family.PostAsync($"/api/v1/notifications/{id:D}/read", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent,
            (await family.PostAsync($"/api/v1/notifications/{id:D}/read", null)).StatusCode);
        Assert.Equal(0, (await Inbox(family)).GetProperty("unread").GetInt32());
        using var anonymous = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/notifications")).StatusCode);
    }

    [Fact]
    public async Task ConversationMessagesReachEveryoneElseInIt()
    {
        if (factory is null) return;
        using var office = await SignIn(admin);
        var c = campus.ToString("D");
        var year = (await Send(office, "/api/v1/academic/years", new AcademicYearCreate(campus, "2026-27",
            "Academic 2026-27", new DateOnly(2026, 6, 1), new DateOnly(2027, 5, 31)))).GetProperty("id").GetGuid();
        async Task<Guid> Catalog(string kind, string code) => (await Send(office, "/api/v1/academic/catalog",
            new AcademicItemCreate(campus, kind, code, code, null, null, null, null, null))).GetProperty("id").GetGuid();
        var classroom = await Catalog("CLASS", "NINTH");
        var subject = await Catalog("SUBJECT", "SCIENCE");
        var student = (await Send(office, "/api/v1/students",
            new StudentCreate(campus, null, "Inbox", "Student", new DateOnly(2013, 4, 1)))).GetProperty("id").GetGuid();
        await Send(office, $"/api/v1/students/{student:D}/enrollments?campusId={c}", new EnrollmentCreate(year, classroom));
        // Two guardians with accounts; the conversation is with the primary one only.
        foreach (var (account, primary) in new[] { (parent, true), (otherParent, false) })
        {
            await Send(office, $"/api/v1/students/{student:D}/guardians?campusId={c}",
                new GuardianCreate("Guardian", primary ? "MOTHER" : "FATHER", null, account.Email, primary));
            await Send(office, "/api/v1/ownership/links",
                new { campusId = campus, studentId = student, userId = account.Id, relationship = "PARENT" });
        }
        var period = (await Send(office, "/api/v1/attendance/periods",
            new PeriodCreate(campus, "P1", "Period one", new TimeOnly(9, 0), new TimeOnly(10, 0)))).GetProperty("id").GetGuid();
        await Execute("INSERT INTO academic_faculty_assignments(id,tenant_id,campus_id,subject_id,academic_year_id,faculty_subject_id) VALUES(UUID(),@t,@c,@s,@y,@u)",
            ("@t", tenant.ToString("D")), ("@c", c), ("@s", subject.ToString("D")),
            ("@y", year.ToString("D")), ("@u", teacher.Id.ToString("D")));
        await Send(office, "/api/v1/attendance/timetable",
            new TimetableCreate(campus, year, classroom, subject, period, teacher.Id, 1));

        using var staff = await SignIn(teacher);
        using var family = await SignIn(parent);
        using var otherFamily = await SignIn(otherParent);
        var thread = (await Send(family, "/api/v1/role-learning/parent/conversations",
            new { campusId = campus, studentId = student, subject = "Homework", body = "A question" })).GetProperty("id").GetGuid();
        Assert.Equal(["Parent message"], await Take(staff));
        Assert.Empty(await Take(family));

        Task Reply(HttpClient from) => Send(from, "/api/v1/role-learning/conversations/reply",
            new { campusId = campus, threadId = thread, body = "A reply" });

        await Reply(staff);
        Assert.Equal(["Conversation reply"], await Take(family));
        Assert.Empty(await Take(staff));

        await Reply(family);
        Assert.Equal(["Conversation reply"], await Take(staff));
        Assert.Empty(await Take(family));
        Assert.Empty(await Take(office));

        await Send(office, "/api/v1/learning/messages", new ParentMessageCreate(campus, thread, "From the office"));
        Assert.Equal(["Conversation reply"], await Take(family));
        Assert.Equal(["Conversation reply"], await Take(staff));
        Assert.Empty(await Take(office));

        await Reply(family);
        Assert.Equal(["Conversation reply"], await Take(office));
        Assert.Empty(await Take(otherFamily));
    }

    public Task DisposeAsync()
    {
        factory?.Dispose();
        return Task.CompletedTask;
    }
}
