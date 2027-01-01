using EduVerse.AuthWeb;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddControllersWithViews();
builder.Services.AddEduVerseCookieAuthentication(builder.Configuration, builder.Environment);
builder.Services.AddHttpClient("EduVerseApi", client =>
{
    var url = builder.Configuration["Api:BaseUrl"]
        ?? throw new InvalidOperationException("Api:BaseUrl must be configured.");
    client.BaseAddress = new Uri(url, UriKind.Absolute);
    client.Timeout = TimeSpan.FromSeconds(10);
});
builder.Services.AddReverseProxy().LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"));

var app = builder.Build();
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}
app.Use(async (context, next) =>
{
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    await next();
});
// Asset Management and Human Resources run as separate apps. Show a page, not a bare browser error, when one is down.
foreach (var (prefix, name) in new[] { ("/ams", "Asset Management"), ("/hrms", "Human Resources") })
    app.UseWhen(context => context.Request.Path.StartsWithSegments(prefix), branch => branch.Use(async (context, next) =>
    {
        await next(context);
        if (context.Response.HasStarted || context.Response.StatusCode is not (502 or 503 or 504) ||
            !HttpMethods.IsGet(context.Request.Method) ||
            !context.Request.Headers.Accept.ToString().Contains("text/html", StringComparison.OrdinalIgnoreCase))
            return;
        var path = context.Request.Path;
        context.Items["UnavailableModule"] = name;
        context.Items["UnavailableModulePath"] = prefix;
        context.SetEndpoint(null);
        context.Request.RouteValues.Clear();
        context.Request.Path = "/module-unavailable";
        try { await next(context); }
        finally { context.Request.Path = path; }
    }));
app.UseHttpsRedirection();
app.UseStaticFiles();
app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
app.MapControllerRoute(name: "default", pattern: "{controller=Home}/{action=Index}/{id?}");
app.MapReverseProxy().RequireAuthorization();
app.Run();

public partial class Program { }
