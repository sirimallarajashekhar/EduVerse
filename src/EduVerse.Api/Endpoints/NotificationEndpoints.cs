using EduVerse.Api.Security;

namespace EduVerse.Api.Endpoints;

public static class NotificationEndpoints
{
    public static IEndpointRouteBuilder MapNotificationEndpoints(this IEndpointRouteBuilder app)
    {
        var group=app.MapGroup("/api/v1/notifications").RequireAuthorization();
        group.MapGet("/",async (NotificationInboxStore store,CancellationToken ct)=>
        {
            try{return Results.Ok(await store.Read(ct));}
            catch(UnauthorizedAccessException){return Results.Forbid();}
        });
        group.MapPost("/{id:guid}/read",async (Guid id,NotificationInboxStore store,CancellationToken ct)=>
            await Mark(store,id,ct));
        group.MapPost("/read-all",async (NotificationInboxStore store,CancellationToken ct)=>
            await Mark(store,null,ct));
        return app;
    }

    private static async Task<IResult> Mark(NotificationInboxStore store,Guid? id,CancellationToken ct)
    {
        try{return await store.MarkRead(id,ct)?Results.NoContent():Results.NotFound();}
        catch(UnauthorizedAccessException){return Results.Forbid();}
    }
}
