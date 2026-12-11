using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using EduVerse.AuthWeb;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using EntityTag = Microsoft.Net.Http.Headers.EntityTagHeaderValue;

namespace EduVerse.Web.Controllers;

/// <summary>
/// Same-origin logo for the portal, AMS and HRMS shells. The institution comes from the signed-in
/// token, so there is no tenant in the URL. The API owns validation and permissions.
/// </summary>
[Authorize]
[AutoValidateAntiforgeryToken]
[ApiController]
[Route("bff/institution-logo")]
public sealed class InstitutionLogoController(IHttpClientFactory clients):ControllerBase
{
    private const string Target="api/v1/institution-admin/logo";

    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        using var request=await RequestAsync(HttpMethod.Get);
        if(request is null)return Unauthorized();
        try
        {
            using var response=await clients.CreateClient("EduVerseIdentityApi").SendAsync(request,ct);
            // No logo is the normal case, so it is not reported as an error to the browser.
            if(response.StatusCode==HttpStatusCode.NotFound)return NoContent();
            if(!response.IsSuccessStatusCode)return StatusCode((int)response.StatusCode);
            var type=response.Content.Headers.ContentType?.MediaType;
            if(type is not ("image/png" or "image/jpeg"))return StatusCode(502);
            var bytes=await response.Content.ReadAsByteArrayAsync(ct);
            // Always revalidate: the same browser may sign in to another institution next.
            Response.Headers.CacheControl="private, no-cache";
            Response.Headers["X-Content-Type-Options"]="nosniff";
            return File(bytes,type,lastModified:null,
                entityTag:new EntityTag("\""+Convert.ToHexString(SHA256.HashData(bytes))+"\""));
        }
        catch(HttpRequestException){return StatusCode(502);}
        catch(TaskCanceledException) when(!ct.IsCancellationRequested){return StatusCode(504);}
    }

    [Authorize(Roles="ADMIN")]
    [HttpPost]
    [RequestSizeLimit(600_000)]
    public async Task<IActionResult> Upload(IFormFile file,CancellationToken ct)
    {
        using var request=await RequestAsync(HttpMethod.Post);
        if(request is null)return Unauthorized();
        using var multipart=new MultipartFormDataContent
        {
            {new StreamContent(file.OpenReadStream()),"file","logo"}
        };
        request.Content=multipart;
        return await SendAsync(request,ct);
    }

    [Authorize(Roles="ADMIN")]
    [HttpDelete]
    public async Task<IActionResult> Remove(CancellationToken ct)
    {
        using var request=await RequestAsync(HttpMethod.Delete);
        return request is null?Unauthorized():await SendAsync(request,ct);
    }

    private async Task<HttpRequestMessage?> RequestAsync(HttpMethod method)
    {
        var token=await HttpContext.GetTokenAsync(EduVerseCookieAuth.Scheme,"access_token");
        if(string.IsNullOrWhiteSpace(token))return null;
        var request=new HttpRequestMessage(method,Target);
        request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",token);
        return request;
    }

    private async Task<IActionResult> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        try
        {
            using var response=await clients.CreateClient("EduVerseIdentityApi").SendAsync(request,ct);
            if(response.IsSuccessStatusCode)return NoContent();
            return new ContentResult
            {
                StatusCode=(int)response.StatusCode,
                ContentType=response.Content.Headers.ContentType?.ToString()??"application/json",
                Content=await response.Content.ReadAsStringAsync(ct)
            };
        }
        catch(HttpRequestException){return StatusCode(502);}
        catch(TaskCanceledException) when(!ct.IsCancellationRequested){return StatusCode(504);}
    }
}
