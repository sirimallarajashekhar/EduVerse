using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using EduVerse.Contracts;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using MySqlConnector;
using Xunit;

namespace EduVerse.Api.Tests;

/// <summary>Logo permissions and tenant isolation against real MySQL.</summary>
public sealed class InstitutionLogoTests : IAsyncLifetime
{
    private readonly string? connection = Environment.GetEnvironmentVariable("EDUVERSE_TEST_MYSQL");
    private const string Password = "Logo-Secure-Password-2026!";
    private WebApplicationFactory<Program>? factory;
    private (string Slug, string Email) adminA, memberA, adminB;

    // A real 1x1 PNG.
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    public async Task InitializeAsync()
    {
        if (string.IsNullOrWhiteSpace(connection)) return;
        await using var db = new MySqlConnection(connection);
        await db.OpenAsync();
        async Task Insert(string sql, params (string Key, object Value)[] args)
        {
            await using var cmd = new MySqlCommand(sql, db);
            foreach (var (key, value) in args) cmd.Parameters.AddWithValue(key, value);
            await cmd.ExecuteNonQueryAsync();
        }
        var hash = new PasswordHasher<object>().HashPassword(new object(), Password);
        async Task<(string, string)> User(Guid tenant, string slug, string role)
        {
            var id = Guid.NewGuid().ToString("D");
            var email = Guid.NewGuid().ToString("N") + "@example.org";
            await Insert("INSERT INTO identity_users(id,email,email_normalized,display_name,password_hash) VALUES (@id,@email,@normalized,'User',@hash)",
                ("@id", id), ("@email", email), ("@normalized", email.ToUpperInvariant()), ("@hash", hash));
            await Insert("INSERT INTO tenant_memberships(tenant_id,subject_id,role_code) VALUES (@tid,@uid,@role)",
                ("@tid", tenant.ToString("D")), ("@uid", id), ("@role", role));
            return (slug, email);
        }
        async Task<(Guid, string)> Tenant()
        {
            var id = Guid.NewGuid();
            var slug = "logo-" + Guid.NewGuid().ToString("N");
            await Insert("INSERT INTO tenants(id,slug,display_name,kind) VALUES (@id,@slug,'Logo School','School')",
                ("@id", id.ToString("D")), ("@slug", slug));
            return (id, slug);
        }
        var (a, slugA) = await Tenant();
        var (b, slugB) = await Tenant();
        adminA = await User(a, slugA, "ADMIN");
        memberA = await User(a, slugA, "MEMBER");
        adminB = await User(b, slugB, "ADMIN");
        factory = new WebApplicationFactory<Program>().WithWebHostBuilder(web =>
            web.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
                new Dictionary<string, string?> { ["ConnectionStrings:EduVerse"] = connection })));
    }

    private async Task<HttpClient> SignInAsync((string Slug, string Email) user)
    {
        var client = factory!.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        using var response = await client.PostAsJsonAsync("/api/v1/identity/login",
            new LoginRequest(user.Slug, user.Email, Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var token = await response.Content.ReadFromJsonAsync<LoginResponse>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token!.AccessToken);
        return client;
    }

    private static Task<HttpResponseMessage> UploadAsync(HttpClient client, byte[] bytes) =>
        client.PostAsync("/api/v1/institution-admin/logo",
            new MultipartFormDataContent { { new ByteArrayContent(bytes), "file", "logo.png" } });

    [Fact]
    public async Task AdminSetsLogoMembersSeeItAndOtherInstitutionsDoNot()
    {
        if (factory is null) return;
        using var admin = await SignInAsync(adminA);
        using var member = await SignInAsync(memberA);
        using var other = await SignInAsync(adminB);
        const string path = "/api/v1/institution-admin/logo";

        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await UploadAsync(member, Png)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await UploadAsync(admin, "<svg/>"u8.ToArray())).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await UploadAsync(admin, new byte[600_000])).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await UploadAsync(admin, Png)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await UploadAsync(admin, Png)).StatusCode); // replace
        using var seen = await member.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, seen.StatusCode);
        Assert.Equal("image/png", seen.Content.Headers.ContentType?.MediaType);
        Assert.Equal(Png, await seen.Content.ReadAsByteArrayAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync(path)).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, (await member.DeleteAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync(path)).StatusCode);
    }

    public Task DisposeAsync()
    {
        factory?.Dispose();
        return Task.CompletedTask;
    }
}
