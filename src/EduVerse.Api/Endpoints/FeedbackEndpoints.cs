using EduVerse.Api.Security;
using EduVerse.Contracts;

namespace EduVerse.Api.Endpoints;

public static class FeedbackEndpoints
{
    public static IEndpointRouteBuilder MapFeedbackEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/v1/feedback",async (FeedbackRequest request,FeedbackSenderStore senders,
            FeedbackMailer mailer,ILogger<FeedbackMailer> logger,CancellationToken ct)=>
        {
            var message=request.Message?.Trim()??"";
            if(request.Category is null||!FeedbackRequest.Categories.Contains(request.Category))
                return Results.BadRequest(new {message="Choose what the feedback is about."});
            if(message.Length is 0 or >FeedbackRequest.MaxMessageLength)
                return Results.BadRequest(new {message=$"Write a message of up to {FeedbackRequest.MaxMessageLength} characters."});
            FeedbackSender sender;
            try{sender=await senders.Read(ct);}
            catch(UnauthorizedAccessException){return Results.Forbid();}
            if(mailer.Delivery is not string delivery)
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            if(!mailer.TryTake(sender))return Results.StatusCode(StatusCodes.Status429TooManyRequests);
            try{await mailer.Send(sender,request.Category,message,ct);}
            catch(Exception error) when(!ct.IsCancellationRequested)
            {
                // Delivery errors carry SMTP/configuration detail only, never the message.
                logger.LogError(error,"Feedback email could not be sent.");
                return Results.StatusCode(StatusCodes.Status502BadGateway);
            }
            return Results.Ok(new FeedbackAccepted(delivery));
        }).RequireAuthorization();
        return app;
    }
}
