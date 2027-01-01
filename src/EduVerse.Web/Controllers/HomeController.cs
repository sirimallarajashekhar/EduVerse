using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;

namespace EduVerse.Web.Controllers;

public sealed class HomeController : Controller
{
    [HttpGet]
    public IActionResult Index() =>
        User.Identity?.IsAuthenticated==true
            ? (User.IsInRole("PLATFORM_SUPER_ADMIN")
                ? Redirect("/platform/console")
                : Redirect("/modules"))
            : View();

    [Authorize,HttpGet("/modules")]
    public IActionResult Modules() =>
        User.IsInRole("PLATFORM_SUPER_ADMIN")
            ? Redirect("/platform/console")
            : View();

    /// <summary>Shown in place of a separately hosted module that is not responding (see Program.cs).</summary>
    [Authorize,HttpGet("/module-unavailable")]
    public IActionResult ModuleUnavailable()
    {
        Response.StatusCode=StatusCodes.Status503ServiceUnavailable;
        Response.Headers.CacheControl="no-store";
        return View();
    }

    [HttpGet]
    public IActionResult Error() => View();
}
