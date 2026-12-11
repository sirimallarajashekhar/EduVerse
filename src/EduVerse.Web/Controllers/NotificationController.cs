using System.Net.Http.Headers;
using System.Text.Json;
using EduVerse.AuthWeb;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace EduVerse.Web.Controllers;

/// <summary>
/// Same-origin inbox for the bell in the portal, AMS and HRMS shells. The list response carries the
/// portal's own anti-forgery token, because AMS and HRMS pages do not issue one the portal can rely on.
/// </summary>
[Authorize]
[AutoValidateAntiforgeryToken]
[ApiController]
[Route("bff/notifications")]
public sealed class NotificationController(IHttpClientFactory clients,IAntiforgery antiforgery):ControllerBase
{
    private const string Target="api/v1/notifications";

    [HttpGet]
    public Task<IActionResult> Get(CancellationToken ct)
    {
        Response.Headers["X-EduVerse-Request-Token"]=antiforgery.GetAndStoreTokens(HttpContext).RequestToken;
        return Forward(HttpMethod.Get,Target,ct);
    }

    [HttpPost("{id:guid}/read")]
    public Task<IActionResult> Read(Guid id,CancellationToken ct)=>Forward(HttpMethod.Post,$"{Target}/{id:D}/read",ct);

    [HttpPost("read-all")]
    public Task<IActionResult> ReadAll(CancellationToken ct)=>Forward(HttpMethod.Post,Target+"/read-all",ct);

    [HttpPost("email")]
    public Task<IActionResult> Email([FromBody]JsonElement choice,CancellationToken ct)=>
        Forward(HttpMethod.Post,Target+"/email",ct,choice);

    private async Task<IActionResult> Forward(HttpMethod method,string path,CancellationToken ct,JsonElement? body=null)
    {
        var token=await HttpContext.GetTokenAsync(EduVerseCookieAuth.Scheme,"access_token");
        if(string.IsNullOrWhiteSpace(token))return Unauthorized();
        using var request=new HttpRequestMessage(method,path);
        if(body is JsonElement json)request.Content=JsonContent.Create(json);
        request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",token);
        try
        {
            using var response=await clients.CreateClient("EduVerseIdentityApi").SendAsync(request,ct);
            Response.Headers.CacheControl="no-store";
            return new ContentResult
            {
                StatusCode=(int)response.StatusCode,
                ContentType="application/json; charset=utf-8",
                Content=await response.Content.ReadAsStringAsync(ct)
            };
        }
        catch(HttpRequestException){return StatusCode(502);}
        catch(TaskCanceledException) when(!ct.IsCancellationRequested){return StatusCode(504);}
    }
}
