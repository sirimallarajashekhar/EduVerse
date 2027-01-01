using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using EduVerse.Application.Identity;
using EduVerse.Contracts;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;
using Xunit;

namespace EduVerse.Api.Tests;

/// <summary>Real JWT and real MySQL integration. No mocked authentication handler.</summary>
public sealed class IdentityAuthenticationTests : IAsyncLifetime
{
    private readonly string? connection = Environment.GetEnvironmentVariable("EDUVERSE_TEST_MYSQL");
    private readonly Guid tenantId = Guid.NewGuid();
    private readonly Guid userId = Guid.NewGuid();
    private readonly string tenantSlug = "auth-" + Guid.NewGuid().ToString("N");
    private readonly string email = Guid.NewGuid().ToString("N") + "@example.org";
    private const string Password = "Test-Secure-Password-2026!";
    private WebApplicationFactory<Program>? factory;

    public async Task InitializeAsync()
    {
        if (string.IsNullOrWhiteSpace(connection)) return;
        await using var db = new MySqlConnection(connection);
        await db.OpenAsync();
        await using (var t = new MySqlCommand("""
            INSERT INTO tenants(id,slug,display_name,kind)
            VALUES (@tid,@slug,'Identity Test School','School')
            """, db))
        {
            t.Parameters.AddWithValue("@tid", tenantId.ToString("D"));
            t.Parameters.AddWithValue("@slug", tenantSlug);
            await t.ExecuteNonQueryAsync();
        }
        await using (var u = new MySqlCommand("""
            INSERT INTO identity_users(id,email,email_normalized,display_name,password_hash)
            VALUES (@uid,@email,@normalized,'Identity Test User',@hash)
            """, db))
        {
            u.Parameters.AddWithValue("@uid", userId.ToString("D"));
            u.Parameters.AddWithValue("@email", email);
            u.Parameters.AddWithValue("@normalized", email.ToUpperInvariant());
            u.Parameters.AddWithValue("@hash", new PasswordHasher<object>().HashPassword(new object(), Password));
            await u.ExecuteNonQueryAsync();
        }
        await using (var m = new MySqlCommand("""
            INSERT INTO tenant_memberships(tenant_id,subject_id,role_code)
            VALUES (@tid,@uid,'ADMIN')
            """, db))
        {
            m.Parameters.AddWithValue("@tid", tenantId.ToString("D"));
            m.Parameters.AddWithValue("@uid", userId.ToString("D"));
            await m.ExecuteNonQueryAsync();
        }
        factory = new WebApplicationFactory<Program>().WithWebHostBuilder(web =>
            web.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:EduVerse"] = connection
                })));
    }

    [Fact]
    public async Task Login_SessionAndRevocation_FollowTheSameValidatedIdentity()
    {
        if (factory is null) return;
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        using var signIn = await client.PostAsJsonAsync("/api/v1/identity/login",
            new LoginRequest(tenantSlug, email, Password));
        Assert.Equal(HttpStatusCode.OK, signIn.StatusCode);
        var ticket = await signIn.Content.ReadFromJsonAsync<LoginResponse>();
        Assert.NotNull(ticket);
        Assert.Equal(tenantId, ticket.TenantId);
        Assert.Equal(userId.ToString("D"), ticket.SubjectId);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ticket.AccessToken);

        using var valid = await client.GetAsync("/api/v1/identity/session");
        Assert.Equal(HttpStatusCode.NoContent, valid.StatusCode);
        using var profile = await client.GetAsync("/api/v1/identity/me");
        Assert.Equal(HttpStatusCode.OK, profile.StatusCode);
        using var logout = await client.PostAsync("/api/v1/identity/logout", content: null);
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        using var revoked = await client.GetAsync("/api/v1/identity/session");
        Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode);
    }

    [Fact]
    public async Task Renewal_ExtendsALiveSession_ButNotPastTheLimitOrAfterSignOut()
    {
        if (factory is null || string.IsNullOrWhiteSpace(connection)) return;
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        using (var anonymous = await client.PostAsync("/api/v1/identity/session/renew", null))
            Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        using var signIn = await client.PostAsJsonAsync("/api/v1/identity/login",
            new LoginRequest(tenantSlug, email, Password));
        var ticket = (await signIn.Content.ReadFromJsonAsync<LoginResponse>())!;
        var jwt = new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().ReadJwtToken(ticket.AccessToken);
        var session = Guid.Parse(jwt.Claims.Single(x => x.Type == "sid").Value);
        string SignedIn(string token) => new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler()
            .ReadJwtToken(token).Claims.Single(x => x.Type == "auth_time").Value;
        async Task<int> Sql(string sql)
        {
            await using var db = new MySqlConnection(connection);
            await db.OpenAsync();
            await using var command = new MySqlCommand(sql, db);
            command.Parameters.AddWithValue("@sid", session.ToString("D"));
            return Convert.ToInt32(await command.ExecuteScalarAsync());
        }
        async Task<HttpResponseMessage> Renew(string token)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return await client.PostAsync("/api/v1/identity/session/renew", null);
        }

        await Sql("UPDATE identity_sessions SET expires_utc=UTC_TIMESTAMP(6)+INTERVAL 1 MINUTE WHERE id=@sid");
        using var first = await Renew(ticket.AccessToken);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var renewed = (await first.Content.ReadFromJsonAsync<SessionRenewed>())!;
        Assert.InRange(renewed.ExpiresUtc, DateTimeOffset.UtcNow.AddMinutes(19), DateTimeOffset.UtcNow.AddMinutes(21));
        Assert.Equal(SignedIn(ticket.AccessToken), SignedIn(renewed.AccessToken));
        Assert.Equal(1, await Sql("SELECT expires_utc>UTC_TIMESTAMP(6)+INTERVAL 18 MINUTE FROM identity_sessions WHERE id=@sid"));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", renewed.AccessToken);
        using (var works = await client.GetAsync("/api/v1/identity/session"))
            Assert.Equal(HttpStatusCode.NoContent, works.StatusCode);

        // The same live session, but the password was entered longer and longer ago.
        var issuer = factory.Services.GetRequiredService<IAccessTokenIssuer>();
        string Aged(TimeSpan age) => issuer.Issue(userId, tenantId, session, "ADMIN",
            DateTimeOffset.UtcNow.AddMinutes(5), DateTimeOffset.UtcNow - age);
        using (var nearLimit = await Renew(Aged(SessionLifetime.Maximum - TimeSpan.FromMinutes(5))))
            Assert.InRange((await nearLimit.Content.ReadFromJsonAsync<SessionRenewed>())!.ExpiresUtc,
                DateTimeOffset.UtcNow.AddMinutes(4), DateTimeOffset.UtcNow.AddMinutes(6));
        using (var pastLimit = await Renew(Aged(SessionLifetime.Maximum + TimeSpan.FromMinutes(1))))
            Assert.Equal(HttpStatusCode.Unauthorized, pastLimit.StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", renewed.AccessToken);
        using (await client.PostAsync("/api/v1/identity/logout", null)) { }
        using var afterSignOut = await Renew(renewed.AccessToken);
        Assert.Equal(HttpStatusCode.Unauthorized, afterSignOut.StatusCode);
    }

    [Fact]
    public async Task InvalidPasswordOrInstitution_DoesNotIssueTokens()
    {
        if (factory is null) return;
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        using var wrongPassword = await client.PostAsJsonAsync("/api/v1/identity/login",
            new LoginRequest(tenantSlug, email, "incorrect-password"));
        Assert.Equal(HttpStatusCode.Unauthorized, wrongPassword.StatusCode);
        using var wrongTenant = await client.PostAsJsonAsync("/api/v1/identity/login",
            new LoginRequest("other-institution", email, Password));
        Assert.Equal(HttpStatusCode.Unauthorized, wrongTenant.StatusCode);
    }

    [Fact]
    public async Task DeactivatingTenantMember_RevokesExistingJwtAccess()
    {
        if (factory is null || string.IsNullOrWhiteSpace(connection)) return;
        var memberId = Guid.NewGuid();
        var memberEmail = Guid.NewGuid().ToString("N") + "@example.org";
        await using (var db = new MySqlConnection(connection))
        {
            await db.OpenAsync();
            await using (var addUser = new MySqlCommand("""
                INSERT INTO identity_users(id,email,email_normalized,display_name,password_hash)
                VALUES (@uid,@email,@normalized,'Revocation Test Member',@hash)
                """, db))
            {
                addUser.Parameters.AddWithValue("@uid", memberId.ToString("D"));
                addUser.Parameters.AddWithValue("@email", memberEmail);
                addUser.Parameters.AddWithValue("@normalized", memberEmail.ToUpperInvariant());
                addUser.Parameters.AddWithValue("@hash", new PasswordHasher<object>().HashPassword(new object(), Password));
                await addUser.ExecuteNonQueryAsync();
            }
            await using (var addMembership = new MySqlCommand("""
                INSERT INTO tenant_memberships(tenant_id,subject_id,role_code)
                VALUES (@tid,@uid,'MEMBER')
                """, db))
            {
                addMembership.Parameters.AddWithValue("@tid", tenantId.ToString("D"));
                addMembership.Parameters.AddWithValue("@uid", memberId.ToString("D"));
                await addMembership.ExecuteNonQueryAsync();
            }
        }

        using var admin = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        using var adminLogin = await admin.PostAsJsonAsync("/api/v1/identity/login",
            new LoginRequest(tenantSlug, email, Password));
        Assert.Equal(HttpStatusCode.OK, adminLogin.StatusCode);
        var adminTicket = await adminLogin.Content.ReadFromJsonAsync<LoginResponse>();
        Assert.NotNull(adminTicket);
        admin.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", adminTicket.AccessToken);

        using var member = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        using var memberLogin = await member.PostAsJsonAsync("/api/v1/identity/login",
            new LoginRequest(tenantSlug, memberEmail, Password));
        Assert.Equal(HttpStatusCode.OK, memberLogin.StatusCode);
        var memberTicket = await memberLogin.Content.ReadFromJsonAsync<LoginResponse>();
        Assert.NotNull(memberTicket);
        member.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", memberTicket.AccessToken);
        using var before = await member.GetAsync("/api/v1/identity/session");
        Assert.Equal(HttpStatusCode.NoContent, before.StatusCode);

        using var deactivated = await admin.PostAsync(
            "/api/v1/identity/users/" + memberId.ToString("D") + "/deactivate", content: null);
        Assert.Equal(HttpStatusCode.NoContent, deactivated.StatusCode);
        using var after = await member.GetAsync("/api/v1/identity/session");
        Assert.Equal(HttpStatusCode.Unauthorized, after.StatusCode);
    }

    public Task DisposeAsync()
    {
        factory?.Dispose();
        return Task.CompletedTask;
    }
}
