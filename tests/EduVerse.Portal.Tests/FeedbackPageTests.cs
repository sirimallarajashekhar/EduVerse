using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using EduVerse.Contracts;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace EduVerse.Portal.Tests;

public sealed class FeedbackPageTests
{
    private sealed class StubApi : HttpMessageHandler
    {
        public HttpStatusCode Status = HttpStatusCode.OK;
        public string Role = "MEMBER";
        public readonly List<FeedbackRequest> Sent = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            switch (request.RequestUri!.AbsolutePath)
            {
                case "/api/v1/identity/login":
                    return new(HttpStatusCode.OK)
                    {
                        Content = JsonContent.Create(new LoginResponse("token", DateTimeOffset.UtcNow.AddMinutes(10),
                            "Asha", "asha@example.org", Guid.NewGuid().ToString("D"), Guid.NewGuid(), Role))
                    };
                case "/api/v1/identity/session":
                    return new(HttpStatusCode.NoContent);
                case "/api/v1/feedback":
                    Assert.Equal("token", request.Headers.Authorization?.Parameter);
                    Sent.Add((await request.Content!.ReadFromJsonAsync<FeedbackRequest>(ct))!);
                    return new(Status) { Content = JsonContent.Create(new FeedbackAccepted(FeedbackAccepted.Email)) };
                default:
                    return new(HttpStatusCode.NotFound);
            }
        }
    }

    private static WebApplicationFactory<Program> Portal(StubApi api) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(host => host.ConfigureTestServices(services =>
            services.AddHttpClient("EduVerseIdentityApi").ConfigurePrimaryHttpMessageHandler(() => api)));

    private static async Task<HttpResponseMessage> Post(HttpClient client, string page, Dictionary<string, string> fields)
    {
        var html = await client.GetStringAsync(page);
        var input = Regex.Match(html, @"<input[^>]*name=""__RequestVerificationToken""[^>]*>").Value;
        fields["__RequestVerificationToken"] = Regex.Match(input, @"value=""([^""]+)""").Groups[1].Value;
        return await client.PostAsync(page, new FormUrlEncodedContent(fields));
    }

    private static async Task<HttpClient> SignIn(WebApplicationFactory<Program> factory)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        using var login = await Post(client, "/account/login",
            new() { ["Email"] = "asha@example.org", ["Password"] = "test-password" });
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        return client;
    }

    [Fact]
    public async Task SignedOutVisitorsAreSentToSignIn()
    {
        using var factory = Portal(new StubApi());
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        using var page = await client.GetAsync("/feedback");
        Assert.Equal(HttpStatusCode.Redirect, page.StatusCode);
        Assert.Contains("/account/login", page.Headers.Location!.ToString());
    }

    [Theory]
    [InlineData("MEMBER")]
    [InlineData("ADMIN")]
    public async Task FeedbackIsSentOnceAndConfirmed(string role)
    {
        var api = new StubApi { Role = role };
        using var factory = Portal(api);
        using var client = await SignIn(factory);
        Assert.Contains("href=\"/feedback\"", await client.GetStringAsync("/feedback"));
        using var sent = await Post(client, "/feedback",
            new() { ["Category"] = "Suggestion", ["Message"] = "Line one\r\nLine two" });
        Assert.Equal(HttpStatusCode.Redirect, sent.StatusCode);
        Assert.Equal(new FeedbackRequest("Suggestion", "Line one\nLine two"), Assert.Single(api.Sent));
        Assert.Contains("Your feedback has been sent.", await client.GetStringAsync("/feedback"));
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, "try again in an hour")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "not set up")]
    [InlineData(HttpStatusCode.BadGateway, "could not be sent")]
    public async Task AFailureIsExplainedAndKeepsTheMessage(HttpStatusCode status, string expected)
    {
        using var factory = Portal(new StubApi { Status = status });
        using var client = await SignIn(factory);
        using var response = await Post(client, "/feedback", new() { ["Category"] = "Problem", ["Message"] = "Keep this text" });
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains(expected, html);
        Assert.Contains("Keep this text", html);
        Assert.DoesNotContain("has been sent", html);
    }

    [Fact]
    public async Task InvalidFormsAndForgedPostsNeverReachTheApi()
    {
        var api = new StubApi();
        using var factory = Portal(api);
        using var client = await SignIn(factory);
        using var empty = await Post(client, "/feedback", new() { ["Category"] = "Problem", ["Message"] = " " });
        Assert.Contains("Write a message", await empty.Content.ReadAsStringAsync());
        using var forged = await client.PostAsync("/feedback", new FormUrlEncodedContent(
            new Dictionary<string, string> { ["Category"] = "Problem", ["Message"] = "Hi" }));
        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
        Assert.Empty(api.Sent);
    }
}
