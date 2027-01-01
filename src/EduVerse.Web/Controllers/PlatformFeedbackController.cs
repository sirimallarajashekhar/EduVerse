using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using EduVerse.AuthWeb;
using EduVerse.Contracts;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace EduVerse.Web.Controllers;

/// <summary>Super Admin page for the feedback mail account and received messages. The API encrypts and checks everything.</summary>
[Authorize(Roles = "PLATFORM_SUPER_ADMIN")]
[AutoValidateAntiforgeryToken]
[Route("platform/feedback")]
public sealed class PlatformFeedbackController(IHttpClientFactory clients) : Controller
{
    private const string Target = "api/v1/platform-admin/feedback/";
    private const string Unavailable = "The feedback service is unavailable. Please try again later.";

    [HttpGet]
    public Task<IActionResult> Index(CancellationToken ct) => Page(null, ct);

    [HttpPost("mail")]
    public async Task<IActionResult> Save(FeedbackMailForm form, CancellationToken ct)
    {
        string error;
        try
        {
            using var response = await Send(HttpMethod.Post, "mail",
                new FeedbackMailSave(form.To, form.Sender, form.Host, form.Port, form.Password), ct);
            if (response.IsSuccessStatusCode)
            {
                TempData["Info"] = "Mail settings saved. Send a test email to check them.";
                return RedirectToAction(nameof(Index));
            }
            error = response.StatusCode switch
            {
                HttpStatusCode.BadRequest => await Explanation(response, ct),
                HttpStatusCode.ServiceUnavailable => "The encryption key is not set up, so nothing was saved.",
                _ => "The settings could not be saved. Please try again later."
            };
        }
        catch (HttpRequestException) { error = Unavailable; }
        ModelState.AddModelError("", error);
        return await Page(form, ct);
    }

    [HttpPost("mail/test")]
    public async Task<IActionResult> Test(CancellationToken ct)
    {
        try
        {
            using var response = await Send(HttpMethod.Post, "mail/test", null, ct);
            if (response.IsSuccessStatusCode)
                TempData["Info"] = (await response.Content.ReadFromJsonAsync<FeedbackAccepted>(ct))?.Delivery == FeedbackAccepted.Folder
                    ? "This EduVerse is set up for testing, so the test email was saved as a file instead of sent."
                    : "Test email sent. Check the receiving inbox, and its spam folder.";
            else
                TempData["Error"] = response.StatusCode switch
                {
                    HttpStatusCode.Conflict => "Save the mail settings first.",
                    HttpStatusCode.TooManyRequests => "Too many attempts. Wait a minute and try again.",
                    _ => "The test email could not be sent. Check the sending address and app password."
                };
        }
        catch (HttpRequestException) { TempData["Error"] = Unavailable; }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { TempData["Error"] = Unavailable; }
        return RedirectToAction(nameof(Index));
    }

    private async Task<IActionResult> Page(FeedbackMailForm? form, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        try
        {
            using var mail = await Send(HttpMethod.Get, "mail", null, ct);
            using var messages = await Send(HttpMethod.Get, "messages", null, ct);
            if (!mail.IsSuccessStatusCode) return StatusCode((int)mail.StatusCode);
            if (!messages.IsSuccessStatusCode) return StatusCode((int)messages.StatusCode);
            var saved = (await mail.Content.ReadFromJsonAsync<FeedbackMailView>(ct))!;
            return View("Index", new FeedbackAdminPage(saved,
                form ?? new FeedbackMailForm
                {
                    To = saved.To, Sender = saved.Sender, Host = saved.Host ?? "smtp.gmail.com", Port = saved.Port ?? 587
                },
                (await messages.Content.ReadFromJsonAsync<List<FeedbackMessageView>>(ct))!));
        }
        catch (HttpRequestException) { return StatusCode(502); }
    }

    private async Task<HttpResponseMessage> Send(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        var token = await HttpContext.GetTokenAsync(EduVerseCookieAuth.Scheme, "access_token");
        using var request = new HttpRequestMessage(method, Target + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) request.Content = JsonContent.Create(body);
        return await clients.CreateClient("EduVerseIdentityApi").SendAsync(request, ct);
    }

    private static async Task<string> Explanation(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
            if (body.TryGetProperty("message", out var message)) return message.GetString()!;
        }
        catch (JsonException) { }
        return "Check the settings and try again.";
    }
}

public sealed class FeedbackMailForm
{
    public string? To { get; set; }
    public string? Sender { get; set; }
    public string? Host { get; set; }
    public int Port { get; set; }
    public string? Password { get; set; }
}
public sealed record FeedbackAdminPage(FeedbackMailView Saved, FeedbackMailForm Form, IReadOnlyList<FeedbackMessageView> Messages);
