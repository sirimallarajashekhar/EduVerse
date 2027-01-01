using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using EduVerse.Api.Platform;
using EduVerse.Api.Security;
using EduVerse.Application.Identity;
using EduVerse.Contracts;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;
using Xunit;

namespace EduVerse.Api.Tests;

/// <summary>Approval sends an invitation, and the invited administrator signs in without an institution code.</summary>
public sealed class OnboardingSignInTests : IAsyncLifetime
{
    private sealed class FakeMessenger : IPasswordResetMessenger
    {
        public bool Fail;
        public PasswordLinkDelivery Delivery { get; set; } = PasswordLinkDelivery.Email;
        public (string Email, string Token, string? Name, string? Code)? Invitation;
        public Task SendAsync(string email, string token, CancellationToken ct) => Task.CompletedTask;
        public Task SendInvitationAsync(string email, string token, string? institutionName,
            string? institutionCode, CancellationToken ct)
        {
            if (Fail) throw new InvalidOperationException("Mail server is not configured.");
            Invitation = (email, token, institutionName, institutionCode);
            return Task.CompletedTask;
        }
    }

    private const string Password = "Onboarding-Test-Pass-2026!";
    private readonly string? connection = Environment.GetEnvironmentVariable("EDUVERSE_TEST_MYSQL");
    private readonly Guid operatorId = Guid.NewGuid();
    private readonly string operatorEmail = Guid.NewGuid().ToString("N") + "@example.org";
    private readonly FakeMessenger messenger = new();
    private WebApplicationFactory<Program>? factory;

    public async Task InitializeAsync()
    {
        if (string.IsNullOrWhiteSpace(connection)) return;
        await ExecuteAsync("""
            INSERT INTO identity_users(id,email,email_normalized,display_name,password_hash)
            VALUES(@id,@email,@normalized,'Onboarding Operator',@hash)
            """, ("@id", operatorId.ToString("D")), ("@email", operatorEmail),
            ("@normalized", operatorEmail.ToUpperInvariant()),
            ("@hash", new PasswordHasher<object>().HashPassword(new object(), Password)));
        await ExecuteAsync("INSERT INTO platform_operators(user_id) VALUES(@id)", ("@id", operatorId.ToString("D")));
        factory = new WebApplicationFactory<Program>().WithWebHostBuilder(web =>
        {
            web.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(
                new Dictionary<string, string?> { ["ConnectionStrings:EduVerse"] = connection }));
            web.ConfigureTestServices(services => services.AddSingleton<IPasswordResetMessenger>(messenger));
        });
    }

    public async Task DisposeAsync()
    {
        if (factory is not null) await factory.DisposeAsync();
    }

    private async Task ExecuteAsync(string sql, params (string, object)[] parameters)
    {
        await using var db = new MySqlConnection(connection);
        await db.OpenAsync();
        await using var cmd = new MySqlCommand(sql, db);
        foreach (var (key, value) in parameters) cmd.Parameters.AddWithValue(key, value);
        await cmd.ExecuteNonQueryAsync();
    }

    private async Task<(HttpClient Operator, Guid RequestId, string Code, string Email)> RegisterAsync()
    {
        var client = factory!.CreateClient();
        using var login = await client.PostAsJsonAsync("/api/v1/platform-auth/login",
            new { email = operatorEmail, password = Password });
        var ticket = await login.Content.ReadFromJsonAsync<LoginResponse>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ticket!.AccessToken);
        var code = "onboard-" + Guid.NewGuid().ToString("N");
        var email = Guid.NewGuid().ToString("N") + "@example.org";
        using var register = await client.PostAsJsonAsync("/api/v1/institution-registration/requests",
            new RegistrationRequest(code, "Invited School", "School", email));
        var receipt = await register.Content.ReadFromJsonAsync<RegistrationReceipt>();
        return (client, receipt!.RequestId, code, email);
    }

    private static async Task<PlatformDecision> ApproveAsync(HttpClient client, Guid requestId)
    {
        using var response = await client.PostAsJsonAsync(
            $"/api/v1/platform-admin/registrations/{requestId}/approve", new { reason = "Verified" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<PlatformDecision>())!;
    }

    [Fact]
    public async Task InvitedAdministratorSetsPasswordAndSignsInWithoutAnInstitutionCode()
    {
        if (factory is null) return;
        var (client, requestId, code, email) = await RegisterAsync();
        Assert.True((await ApproveAsync(client, requestId)).InvitationSent);
        var invitation = Assert.NotNull(messenger.Invitation);
        Assert.Equal((email, "Invited School", code), (invitation.Email, invitation.Name, invitation.Code));

        var anonymous = factory.CreateClient();
        using var confirm = await anonymous.PostAsJsonAsync("/api/v1/identity/password-reset/confirm",
            new PasswordResetConfirm(invitation.Token, Password));
        Assert.Equal(HttpStatusCode.NoContent, confirm.StatusCode);

        using var signIn = await anonymous.PostAsJsonAsync("/api/v1/identity/login",
            new LoginRequest("", email, Password));
        Assert.Equal(HttpStatusCode.OK, signIn.StatusCode);
        Assert.Equal("ADMIN", (await signIn.Content.ReadFromJsonAsync<LoginResponse>())!.RoleCode);

        // A second institution means the user has to choose, but only after the password is verified.
        var second = Guid.NewGuid();
        var secondCode = "second-" + Guid.NewGuid().ToString("N");
        await ExecuteAsync("INSERT INTO tenants(id,slug,display_name,kind) VALUES(@id,@slug,'Second College','College')",
            ("@id", second.ToString("D")), ("@slug", secondCode));
        await ExecuteAsync("""
            INSERT INTO tenant_memberships(tenant_id,subject_id,role_code)
            SELECT @tenant,id,'MEMBER' FROM identity_users WHERE email_normalized=@email
            """, ("@tenant", second.ToString("D")), ("@email", email.ToUpperInvariant()));

        using var choose = await anonymous.PostAsJsonAsync("/api/v1/identity/login",
            new LoginRequest("", email, Password));
        Assert.Equal(HttpStatusCode.Conflict, choose.StatusCode);
        var selection = await choose.Content.ReadFromJsonAsync<InstitutionSelection>();
        Assert.Equal(new[] { code, secondCode }, selection!.Institutions.Select(x => x.Code));

        using var wrong = await anonymous.PostAsJsonAsync("/api/v1/identity/login",
            new LoginRequest("", email, "Wrong-Password-2026!"));
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.DoesNotContain(secondCode, await wrong.Content.ReadAsStringAsync());

        using var chosen = await anonymous.PostAsJsonAsync("/api/v1/identity/login",
            new LoginRequest(secondCode, email, Password));
        Assert.Equal(second, (await chosen.Content.ReadFromJsonAsync<LoginResponse>())!.TenantId);
    }

    [Fact]
    public async Task FailedInvitationKeepsTheApprovalAndCanBeResent()
    {
        if (factory is null) return;
        var (client, requestId, code, _) = await RegisterAsync();
        messenger.Fail = true;
        var decision = await ApproveAsync(client, requestId);
        Assert.Equal("APPROVED", decision.Status);
        Assert.False(decision.InvitationSent);

        messenger.Fail = false;
        using var resend = await client.PostAsync(
            $"/api/v1/platform-admin/registrations/{requestId}/resend-invitation", null);
        Assert.True((await resend.Content.ReadFromJsonAsync<InvitationReceipt>())!.InvitationSent);
        Assert.Equal(code, messenger.Invitation!.Value.Code);

        using var unknown = await client.PostAsync(
            $"/api/v1/platform-admin/registrations/{Guid.NewGuid()}/resend-invitation", null);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);

        using var anonymous = await factory.CreateClient().PostAsync(
            $"/api/v1/platform-admin/registrations/{requestId}/resend-invitation", null);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }

    private static SmtpPasswordResetMessenger PickupMessenger(string url, string folder) =>
        new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["PasswordReset:Url"] = url,
            ["PasswordReset:Smtp:From"] = "no-reply@example.org",
            ["PasswordReset:Smtp:PickupDirectory"] = folder
        }).Build());

    [Fact]
    public async Task InvitationEmailCanBeWrittenToAFolderForLocalTesting()
    {
        var folder = Directory.CreateTempSubdirectory("eduverse-mail-");
        try
        {
            await PickupMessenger("http://localhost:8200/account/reset", folder.FullName)
                .SendInvitationAsync("admin@example.org", "token-value", "Invited School", "invited", default);
            var file = Assert.Single(folder.GetFiles("*.eml"));
            // Undo quoted-printable wrapping before looking for the links.
            var text = (await File.ReadAllTextAsync(file.FullName))
                .Replace("=\r\n", "").Replace("=3D", "=");
            Assert.Contains("http://localhost:8200/account/reset?token=token-value", text);
            Assert.Contains("http://localhost:8200/account/login", text);
        }
        finally { folder.Delete(true); }
    }

    [Theory]
    [InlineData(null, "a@example.org", "smtp.example.org", null, PasswordLinkDelivery.NotConfigured)]
    [InlineData("https://school.example.org/account/reset", null, "smtp.example.org", null, PasswordLinkDelivery.NotConfigured)]
    [InlineData("https://school.example.org/account/reset", "a@example.org", null, null, PasswordLinkDelivery.NotConfigured)]
    [InlineData("http://school.example.org/account/reset", "a@example.org", "smtp.example.org", null, PasswordLinkDelivery.NotConfigured)]
    [InlineData("https://school.example.org/account/reset", "a@example.org", null, "mail", PasswordLinkDelivery.NotConfigured)]
    [InlineData("https://school.example.org/account/reset", "a@example.org", "smtp.example.org", null, PasswordLinkDelivery.Email)]
    [InlineData("http://localhost:8200/account/reset", "a@example.org", null, "mail", PasswordLinkDelivery.Folder)]
    public void DeliveryIsReadFromTheSettings(string? url, string? from, string? host, string? folder, PasswordLinkDelivery expected)
    {
        var messenger = new SmtpPasswordResetMessenger(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["PasswordReset:Url"] = url, ["PasswordReset:Smtp:From"] = from,
                ["PasswordReset:Smtp:Host"] = host, ["PasswordReset:Smtp:PickupDirectory"] = folder
            }).Build());
        Assert.Equal(expected, messenger.Delivery);
    }

    [Theory]
    [InlineData(PasswordLinkDelivery.Email, PasswordResetAccepted.Email)]
    [InlineData(PasswordLinkDelivery.Folder, PasswordResetAccepted.Folder)]
    [InlineData(PasswordLinkDelivery.NotConfigured, PasswordResetAccepted.NotConfigured)]
    public async Task ResetRequestSaysHowLinksAreSentButNotWhetherTheAccountExists(
        PasswordLinkDelivery delivery, string expected)
    {
        if (factory is null) return;
        messenger.Delivery = delivery;
        using var client = factory.CreateClient();
        foreach (var email in new[] { operatorEmail, Guid.NewGuid().ToString("N") + "@example.org" })
        {
            using var response = await client.PostAsJsonAsync("/api/v1/identity/password-reset/request",
                new PasswordResetRequest(email));
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            Assert.Equal(expected, (await response.Content.ReadFromJsonAsync<PasswordResetAccepted>())!.Delivery);
        }
    }

    [Theory]
    [InlineData("http://school.example.org/account/reset")]
    [InlineData("https://school.example.org/account/reset")]
    public async Task PublicAddressesNeverWriteLinksToAFolderOrUsePlainHttp(string url)
    {
        var folder = Directory.CreateTempSubdirectory("eduverse-mail-");
        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                PickupMessenger(url, folder.FullName).SendAsync("admin@example.org", "token-value", default));
            Assert.Empty(folder.GetFiles());
        }
        finally { folder.Delete(true); }
    }
}
