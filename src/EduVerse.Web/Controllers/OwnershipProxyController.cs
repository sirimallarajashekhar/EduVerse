using System.Net.Http.Headers;
using EduVerse.AuthWeb;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace EduVerse.Web.Controllers;

/// <summary>Presentation-only proxy for linking a login to a student. The API checks admin rights and the link rules.</summary>
[Authorize]
[ApiController]
[Route("bff/ownership")]
public sealed class OwnershipProxyController(IHttpClientFactory factory) : ControllerBase
{
    [HttpPost("links"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Link([FromBody] System.Text.Json.JsonElement body, CancellationToken ct)
    {
        var bearer = await HttpContext.GetTokenAsync(EduVerseCookieAuth.Scheme, "access_token");
        if (string.IsNullOrWhiteSpace(bearer)) return Unauthorized();
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/v1/ownership/links");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        request.Content = new StringContent(body.GetRawText(), System.Text.Encoding.UTF8, "application/json");
        try
        {
            using var result = await factory.CreateClient("EduVerseIdentityApi").SendAsync(request, ct);
            return new ContentResult
            {
                StatusCode = (int)result.StatusCode,
                ContentType = "application/json; charset=utf-8",
                Content = await result.Content.ReadAsStringAsync(ct)
            };
        }
        catch (HttpRequestException) { return StatusCode(502); }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { return StatusCode(504); }
    }
}
