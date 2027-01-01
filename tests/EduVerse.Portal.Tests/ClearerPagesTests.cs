using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace EduVerse.Portal.Tests;

/// <summary>People are told what went wrong: a module that is down, or password links that cannot be emailed.</summary>
public sealed class ClearerPagesTests
{
    private sealed class StubApi(Func<HttpResponseMessage> reset) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(request.RequestUri!.AbsolutePath switch
            {
                "/api/v1/identity/password-reset/request" => reset(),
                "/api/v1/identity/login" => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new
                    {
                        accessToken = "token", expiresUtc = DateTimeOffset.UtcNow.AddMinutes(10),
                        displayName = "Admin", email = "admin@example.org",
                        subjectId = Guid.NewGuid().ToString("D"), tenantId = Guid.NewGuid(), roleCode = "ADMIN"
                    })
                },
                _ => new HttpResponseMessage(HttpStatusCode.NoContent)
            });
    }

    // Port 1 refuses connections, so both separately hosted modules look stopped.
    private static WebApplicationFactory<Program> Portal(Func<HttpResponseMessage>? reset = null) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(host =>
        {
            host.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ReverseProxy:Clusters:ams:Destinations:primary:Address"] = "http://127.0.0.1:1/",
                ["ReverseProxy:Clusters:hrms:Destinations:primary:Address"] = "http://127.0.0.1:1/"
            }));
            host.ConfigureTestServices(services => services.AddHttpClient("EduVerseIdentityApi")
                .ConfigurePrimaryHttpMessageHandler(() =>
                    new StubApi(reset ?? (() => new HttpResponseMessage(HttpStatusCode.Accepted)))));
        });

    private static async Task<HttpResponseMessage> SubmitAsync(HttpClient client, string path, params (string, string)[] fields)
    {
        var html = await client.GetStringAsync(path);
        var token = Regex.Match(Regex.Match(html, @"<input[^>]*name=""__RequestVerificationToken""[^>]*>").Value,
            @"value=""([^""]+)""").Groups[1].Value;
        return await client.PostAsync(path, new FormUrlEncodedContent(
            fields.Append(("__RequestVerificationToken", token)).ToDictionary(x => x.Item1, x => x.Item2)));
    }

    private static HttpRequestMessage Browse(string path) =>
        new(HttpMethod.Get, path) { Headers = { { "Accept", "text/html" } } };

    [Theory]
    [InlineData("/ams", "Asset Management", "/ams")]
    [InlineData("/hrms/activities/employees", "Human Resources", "/hrms")]
    public async Task AModuleThatIsNotRunningShowsAPage(string path, string name, string retry)
    {
        using var factory = Portal();
        using var client = factory.CreateClient();
        using var login = await SubmitAsync(client, "/account/login", ("Email", "admin@example.org"), ("Password", "x"));
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);

        using var response = await client.SendAsync(Browse(path));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains(name + " is not available right now", html);
        Assert.Contains($"href=\"{retry}\">Try again", html);

        // Scripts still get the plain failure, not a page.
        using var script = new HttpRequestMessage(HttpMethod.Get, path) { Headers = { { "Accept", "application/json" } } };
        using var data = await client.SendAsync(script);
        Assert.Equal(HttpStatusCode.BadGateway, data.StatusCode);
    }

    [Fact]
    public async Task SignedOutVisitorsToAStoppedModuleAreAskedToSignIn()
    {
        using var factory = Portal();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        using var response = await client.SendAsync(Browse("/ams"));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("/account/login", response.Headers.Location?.ToString());
    }

    [Theory]
    [InlineData(202, "EMAIL", "is on its way")]
    [InlineData(202, "FOLDER", "set up for testing")]
    [InlineData(202, "NOT_CONFIGURED", "Email is not set up")]
    [InlineData(429, null, "Too many attempts")]
    [InlineData(500, null, "could not be requested")]
    public async Task ResetPageSaysWhatHappensToTheLink(int status, string? delivery, string expected)
    {
        using var factory = Portal(() => new HttpResponseMessage((HttpStatusCode)status)
            { Content = JsonContent.Create(new { delivery }) });
        using var client = factory.CreateClient();
        using var response = await SubmitAsync(client, "/account/password-reset", ("Email", "admin@example.org"));
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains(expected, html);
        Assert.Equal(expected == "is on its way", html.Contains("is on its way"));
    }

    [Fact]
    public async Task ResetPageSaysWhenTheServiceIsDown()
    {
        using var factory = Portal(() => throw new HttpRequestException("refused"));
        using var client = factory.CreateClient();
        using var response = await SubmitAsync(client, "/account/password-reset", ("Email", "admin@example.org"));
        Assert.Contains("no link was sent", await response.Content.ReadAsStringAsync());
    }
}
