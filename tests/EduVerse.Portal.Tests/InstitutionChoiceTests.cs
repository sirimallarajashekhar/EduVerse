using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace EduVerse.Portal.Tests;

/// <summary>Sign-in asks for email and password, and only asks which institution when there is more than one.</summary>
public sealed class InstitutionChoiceTests
{
    private sealed class StubApi : HttpMessageHandler
    {
        public string? LastLoginBody;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri!.AbsolutePath != "/api/v1/identity/login")
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            LastLoginBody = await request.Content!.ReadAsStringAsync(ct);
            if (!LastLoginBody.Contains("second-college"))
                return new HttpResponseMessage(HttpStatusCode.Conflict)
                {
                    Content = JsonContent.Create(new
                    {
                        institutions = new[]
                        {
                            new { code = "first-school", name = "First School" },
                            new { code = "second-college", name = "Second College" }
                        }
                    })
                };
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new
                {
                    accessToken = "token", expiresUtc = DateTimeOffset.UtcNow.AddMinutes(10),
                    displayName = "Admin", email = "admin@example.org",
                    subjectId = Guid.NewGuid().ToString("D"), tenantId = Guid.NewGuid(), roleCode = "ADMIN"
                })
            };
        }
    }

    private static string Hidden(string html, string name) => WebUtility.HtmlDecode(
        Regex.Match(Regex.Match(html, $@"<input[^>]*name=""{name}""[^>]*>").Value, @"value=""([^""]*)""").Groups[1].Value);

    [Fact]
    public async Task UserWithTwoInstitutionsPicksOneWithoutRetypingThePassword()
    {
        var api = new StubApi();
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(host =>
            host.ConfigureTestServices(services => services.AddHttpClient("EduVerseIdentityApi")
                .ConfigurePrimaryHttpMessageHandler(() => api)));
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var login = await client.GetStringAsync("/account/login");
        Assert.DoesNotContain("name=\"TenantSlug\"", login);
        Assert.DoesNotContain("/platform/login", login);

        using var first = await client.PostAsync("/account/login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Email"] = "admin@example.org", ["Password"] = "Secret-Password-2026!",
            ["__RequestVerificationToken"] = Hidden(login, "__RequestVerificationToken")
        }));
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var picker = await first.Content.ReadAsStringAsync();
        Assert.Contains("Choose an institution", picker);
        Assert.Contains("Second College", picker);
        Assert.DoesNotContain("Secret-Password", picker);

        using var chosen = await client.PostAsync("/account/login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Ticket"] = Hidden(picker, "Ticket"), ["TenantSlug"] = "second-college",
            ["__RequestVerificationToken"] = Hidden(picker, "__RequestVerificationToken")
        }));
        Assert.Equal(HttpStatusCode.Redirect, chosen.StatusCode);
        Assert.Equal("/modules", chosen.Headers.Location?.ToString());
        Assert.Contains("Secret-Password-2026!", api.LastLoginBody);
    }
}
