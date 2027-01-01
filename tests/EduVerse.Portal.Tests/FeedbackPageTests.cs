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
        public string Delivery = FeedbackAccepted.Email;
        public FeedbackMailSave? Saved;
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
                case "/api/v1/platform-auth/login":
                    return new(HttpStatusCode.OK)
                    {
                        Content = JsonContent.Create(new LoginResponse("token", DateTimeOffset.UtcNow.AddMinutes(10),
                            "Operator", "operator@example.org", Guid.NewGuid().ToString("D"), Guid.Empty, "PLATFORM_SUPER_ADMIN"))
                    };
                case "/api/v1/platform-admin/feedback/messages":
                    return new(HttpStatusCode.OK)
                    {
                        Content = JsonContent.Create(new[]
                        {
                            new FeedbackMessageView(Guid.NewGuid(), DateTime.UtcNow, FeedbackAccepted.Stored,
                                "Green School", "Asha", "asha@example.org", "Problem", "<script>alert(1)</script>"),
                            new FeedbackMessageView(Guid.NewGuid(), DateTime.UtcNow, FeedbackAccepted.Email, null, null, null, null, null)
                        })
                    };
                case "/api/v1/platform-admin/feedback/mail" when request.Method == HttpMethod.Get:
                    return new(HttpStatusCode.OK)
                    {
                        Content = JsonContent.Create(Saved is null
                            ? new FeedbackMailView(true, false, false, null, null, null, null, null)
                            : new FeedbackMailView(true, false, true, Saved.To, Saved.Sender, Saved.Host, Saved.Port, DateTime.UtcNow))
                    };
                case "/api/v1/platform-admin/feedback/mail":
                    var save = (await request.Content!.ReadFromJsonAsync<FeedbackMailSave>(ct))!;
                    if (save.Port == 465)
                        return new(HttpStatusCode.BadRequest) { Content = JsonContent.Create(new { message = "Port 465 is not supported." }) };
                    Saved = save;
                    return new(HttpStatusCode.NoContent);
                case "/api/v1/platform-admin/session":
                case "/api/v1/identity/session":
                    return new(HttpStatusCode.NoContent);
                case "/api/v1/feedback":
                    Assert.Equal("token", request.Headers.Authorization?.Parameter);
                    Sent.Add((await request.Content!.ReadFromJsonAsync<FeedbackRequest>(ct))!);
                    return new(Status) { Content = JsonContent.Create(new FeedbackAccepted(Delivery)) };
                default:
                    return new(HttpStatusCode.NotFound);
            }
        }
    }

    private static WebApplicationFactory<Program> Portal(StubApi api) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(host => host.ConfigureTestServices(services =>
            services.AddHttpClient("EduVerseIdentityApi").ConfigurePrimaryHttpMessageHandler(() => api)));

    private static async Task<HttpResponseMessage> Post(HttpClient client, string page, Dictionary<string, string> fields,
        string? target = null)
    {
        var html = await client.GetStringAsync(page);
        var input = Regex.Match(html, @"<input[^>]*name=""__RequestVerificationToken""[^>]*>").Value;
        fields["__RequestVerificationToken"] = Regex.Match(input, @"value=""([^""]+)""").Groups[1].Value;
        return await client.PostAsync(target ?? page, new FormUrlEncodedContent(fields));
    }

    private static async Task<HttpClient> SignIn(WebApplicationFactory<Program> factory, string page = "/account/login")
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        using var login = await Post(client, page,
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

    [Fact]
    public async Task FeedbackThatWasOnlyStoredIsNotCalledSent()
    {
        using var factory = Portal(new StubApi { Delivery = FeedbackAccepted.Stored });
        using var client = await SignIn(factory);
        using var sent = await Post(client, "/feedback", new() { ["Category"] = "Problem", ["Message"] = "Hi" });
        Assert.Equal(HttpStatusCode.Redirect, sent.StatusCode);
        var html = await client.GetStringAsync("/feedback");
        Assert.Contains("Your feedback was saved for the EduVerse team.", html);
        Assert.DoesNotContain("has been sent", html);
    }

    [Theory]
    [InlineData("MEMBER")]
    [InlineData("ADMIN")]
    public async Task InstitutionAccountsCannotOpenTheSuperAdminPage(string role)
    {
        using var factory = Portal(new StubApi { Role = role });
        using var client = await SignIn(factory);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/platform/feedback")).StatusCode);
    }

    [Fact]
    public async Task SuperAdminSavesMailSettingsAndReadsFeedback()
    {
        const string page = "/platform/feedback", password = "app-password-value";
        var api = new StubApi();
        using var factory = Portal(api);
        using var client = await SignIn(factory, "/platform/login");
        var html = await client.GetStringAsync(page);
        Assert.Contains("href=\"/platform/feedback\"", html);
        Assert.Contains("value=\"smtp.gmail.com\"", html);
        Assert.DoesNotContain("Send a test email", html);
        Assert.Contains("&lt;script&gt;alert(1)", html);
        Assert.DoesNotContain("<script>alert(1)", html);
        Assert.Contains("cannot be read with the current encryption key", html);

        Dictionary<string, string> Fields(string port) => new()
        {
            ["To"] = "owner@example.org", ["Sender"] = "sender@example.org", ["Host"] = "smtp.gmail.com",
            ["Port"] = port, ["Password"] = password
        };
        using var rejected = await Post(client, page, Fields("465"), page + "/mail");
        var rejectedHtml = await rejected.Content.ReadAsStringAsync();
        Assert.Contains("Port 465 is not supported.", rejectedHtml);
        Assert.Contains("value=\"owner@example.org\"", rejectedHtml);
        Assert.DoesNotContain(password, rejectedHtml);
        Assert.Null(api.Saved);

        using var saved = await Post(client, page, Fields("587"), page + "/mail");
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Equal(new FeedbackMailSave("owner@example.org", "sender@example.org", "smtp.gmail.com", 587, password), api.Saved);
        html = await client.GetStringAsync(page);
        Assert.Contains("Mail settings saved.", html);
        Assert.Contains("Send a test email to owner@example.org", html);
        Assert.DoesNotContain(password, html);
        using var forged = await client.PostAsync(page + "/mail", new FormUrlEncodedContent(Fields("587")));
        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
    }
}
