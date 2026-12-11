using EduVerse.Api.Security;

namespace EduVerse.Api.Endpoints;

public sealed record EmailSwitch(bool Enabled);

public static class MessagingEndpoints
{
    public static IEndpointRouteBuilder MapMessagingEndpoints(this IEndpointRouteBuilder app)
    {
        var group=app.MapGroup("/api/v1/messaging").RequireAuthorization();
        group.MapGet("/",async (MessagingStore store,CancellationToken ct)=>
        {
            try{return Results.Ok(await store.Overview(ct));}
            catch(UnauthorizedAccessException){return Results.Forbid();}
        });
        group.MapPost("/email",async (EmailSwitch request,MessagingStore store,CancellationToken ct)=>
        {
            try{await store.SetEmailEnabled(request.Enabled,ct);return Results.NoContent();}
            catch(UnauthorizedAccessException){return Results.Forbid();}
        });
        return app;
    }
}
