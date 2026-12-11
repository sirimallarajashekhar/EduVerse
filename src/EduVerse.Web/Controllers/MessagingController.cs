using System.Net.Http.Headers;
using System.Text.Json;
using EduVerse.AuthWeb;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace EduVerse.Web.Controllers;

/// <summary>The institution administrator's email-alert switch and delivery log.</summary>
[Authorize(Roles="ADMIN")]
[AutoValidateAntiforgeryToken]
public sealed class MessagingController(IHttpClientFactory clients):Controller
{
    [HttpGet("admin/messaging")]
    public IActionResult Index()=>View();

    [HttpGet("bff/messaging")]
    public Task<IActionResult> Overview(CancellationToken ct)=>Forward(HttpMethod.Get,"api/v1/messaging",null,ct);

    [HttpPost("bff/messaging/email")]
    public Task<IActionResult> Email([FromBody]JsonElement choice,CancellationToken ct)=>
        Forward(HttpMethod.Post,"api/v1/messaging/email",choice,ct);

    private async Task<IActionResult> Forward(HttpMethod method,string path,JsonElement? body,CancellationToken ct)
    {
        var token=await HttpContext.GetTokenAsync(EduVerseCookieAuth.Scheme,"access_token");
        if(string.IsNullOrWhiteSpace(token))return Unauthorized();
        using var request=new HttpRequestMessage(method,path);
        request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",token);
        if(body is JsonElement json)request.Content=JsonContent.Create(json);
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
