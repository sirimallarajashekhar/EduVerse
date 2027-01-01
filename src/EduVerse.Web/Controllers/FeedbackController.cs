using System.Net;
using System.Net.Http.Headers;
using EduVerse.AuthWeb;
using EduVerse.Contracts;
using EduVerse.Web.Models;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace EduVerse.Web.Controllers;

/// <summary>Feedback form for everyone in an institution. The API identifies the sender and sends the email.</summary>
[Authorize]
[AutoValidateAntiforgeryToken]
[Route("feedback")]
public sealed class FeedbackController(IHttpClientFactory clients) : Controller
{
    [HttpGet]
    public IActionResult Index() => User.IsInRole("PLATFORM_SUPER_ADMIN") ? Forbid() : View(new FeedbackForm());

    [HttpPost]
    public async Task<IActionResult> Index(FeedbackForm form, CancellationToken ct)
    {
        if (User.IsInRole("PLATFORM_SUPER_ADMIN")) return Forbid();
        var token = await HttpContext.GetTokenAsync(EduVerseCookieAuth.Scheme, "access_token");
        if (string.IsNullOrWhiteSpace(token)) return Challenge();
        // Browsers count a line break as one character but submit it as two.
        var message = form.Message?.ReplaceLineEndings("\n").Trim();
        string error;
        if (form.Category is null || !FeedbackRequest.Categories.Contains(form.Category))
            error = "Choose what your feedback is about.";
        else if (string.IsNullOrEmpty(message) || message.Length > FeedbackRequest.MaxMessageLength)
            error = $"Write a message of up to {FeedbackRequest.MaxMessageLength} characters.";
        else
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "api/v1/feedback")
                {
                    Content = JsonContent.Create(new FeedbackRequest(form.Category, message))
                };
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using var response = await clients.CreateClient("EduVerseIdentityApi").SendAsync(request, ct);
                if (response.IsSuccessStatusCode)
                {
                    var accepted = await response.Content.ReadFromJsonAsync<FeedbackAccepted>(cancellationToken: ct);
                    TempData["Info"] = accepted?.Delivery switch
                    {
                        FeedbackAccepted.Folder => "This EduVerse is set up for testing, so no email was sent. Your feedback was saved.",
                        FeedbackAccepted.Stored => "Thank you. Your feedback was saved for the EduVerse team.",
                        _ => "Thank you. Your feedback has been sent."
                    };
                    return RedirectToAction(nameof(Index));
                }
                error = response.StatusCode switch
                {
                    HttpStatusCode.TooManyRequests => "You have sent several messages already. Please try again in an hour.",
                    HttpStatusCode.ServiceUnavailable => "Feedback is not set up on this EduVerse yet, so your message was not sent.",
                    HttpStatusCode.Unauthorized => "Your session has ended. Copy your message, then sign in again.",
                    _ => "Your feedback could not be sent. Please try again later."
                };
            }
            catch (HttpRequestException) { error = "Your feedback could not be sent. Please try again later."; }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested)
            {
                error = "We could not confirm that your feedback was sent. Please wait a little before trying again.";
            }
        }
        ModelState.AddModelError("", error);
        return View(form);
    }
}
