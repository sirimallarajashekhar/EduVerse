using System.Net.Mail;
using System.Security.Claims;
using EduVerse.Api.Security;
using EduVerse.Contracts;
using EduVerse.Infrastructure.Messaging;

namespace EduVerse.Api.Endpoints;

public static class FeedbackEndpoints
{
    public static IEndpointRouteBuilder MapFeedbackEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/v1/feedback",Submit).RequireAuthorization();

        var operators=app.MapGroup("/api/v1/platform-admin/feedback")
            .RequireAuthorization(policy=>policy.RequireRole("PLATFORM_SUPER_ADMIN"));
        operators.MapGet("/messages",async (FeedbackStore store,CancellationToken ct)=>
            Results.Ok(await store.Messages(ct)));
        operators.MapGet("/mail",async (FeedbackStore store,SecretBox box,CancellationToken ct)=>
        {
            var (account,updated)=await store.ReadMail(ct);
            return Results.Ok(new FeedbackMailView(box.Ready,updated is not null&&account is null,account is not null,
                account?.To,account?.Sender,account?.Host,account?.Port,updated));
        });
        operators.MapPost("/mail",SaveMail);
        operators.MapPost("/mail/test",async (FeedbackStore store,FeedbackMailer mailer,
            ILogger<FeedbackMailer> logger,CancellationToken ct)=>
        {
            var (account,_)=await store.ReadMail(ct);
            if(account is null)return Results.Conflict(new {message="Save the mail settings first."});
            var delivery=await TrySend(mailer,account,new OutboundMessage(account.To,"Test email from EDUVERSE",
                "The feedback mail settings work. Feedback from institutions will arrive at this address."),logger);
            return delivery is null?Results.StatusCode(StatusCodes.Status502BadGateway)
                :Results.Ok(new FeedbackAccepted(delivery));
        }).RequireRateLimiting("auth");
        return app;
    }

    private static async Task<IResult> Submit(FeedbackRequest request,FeedbackSenderStore senders,FeedbackStore store,
        SecretBox box,FeedbackMailer mailer,ILogger<FeedbackMailer> logger,CancellationToken ct)
    {
        var message=request.Message?.Trim()??"";
        if(request.Category is null||!FeedbackRequest.Categories.Contains(request.Category))
            return Results.BadRequest(new {message="Choose what the feedback is about."});
        if(message.Length is 0 or >FeedbackRequest.MaxMessageLength)
            return Results.BadRequest(new {message=$"Write a message of up to {FeedbackRequest.MaxMessageLength} characters."});
        FeedbackSender sender;
        try{sender=await senders.Read(ct);}
        catch(UnauthorizedAccessException){return Results.Forbid();}
        if(!box.Ready)
        {
            logger.LogError("Feedback refused: Encryption:Key is missing or is not 32 bytes of base64.");
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
        if(!mailer.TryTake(sender))return Results.StatusCode(StatusCodes.Status429TooManyRequests);

        // Saved first, so a mail problem never loses the message. After that a closed browser changes nothing.
        var id=await store.AddMessage(sender,request.Category,message,ct);
        try
        {
            var (account,_)=await store.ReadMail(CancellationToken.None);
            var delivery=account is null?null:await TrySend(mailer,account,
                FeedbackMailer.Compose(account.To,sender,request.Category,message),logger);
            if(delivery is not null)
            {
                await store.SetDelivery(id,delivery,CancellationToken.None);
                return Results.Ok(new FeedbackAccepted(delivery));
            }
        }
        catch(MySqlConnector.MySqlException error){logger.LogError(error,"Feedback {Id} was saved, but its delivery was not recorded.",id);}
        return Results.Ok(new FeedbackAccepted(FeedbackAccepted.Stored));
    }

    private static async Task<IResult> SaveMail(FeedbackMailSave request,ClaimsPrincipal user,FeedbackStore store,
        SecretBox box,ILogger<FeedbackMailer> logger,CancellationToken ct)
    {
        if(!Guid.TryParse(user.FindFirst("sub")?.Value,out var operatorId))return Results.Forbid();
        if(!box.Ready)return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        IResult Invalid(string message)=>Results.BadRequest(new {message});
        string to=request.To?.Trim()??"",sender=request.Sender?.Trim()??"",host=request.Host?.Trim()??"";
        if(!IsAddress(to))return Invalid("Enter a valid address to receive feedback.");
        if(!IsAddress(sender))return Invalid("Enter a valid sending address.");
        if(host.Length>253||Uri.CheckHostName(host)==UriHostNameType.Unknown)return Invalid("Enter a valid mail server name.");
        if(request.Port is <1 or >65535 or 465)return Invalid("Enter a STARTTLS port, usually 587. Port 465 is not supported.");
        var password=request.Password?.Trim()??"";
        if(password.Length>512)return Invalid("The password is too long.");
        // Google shows app passwords in groups of four; the spaces are not part of them.
        if(host.Equals("smtp.gmail.com",StringComparison.OrdinalIgnoreCase))password=password.Replace(" ","");
        if(password.Length==0)
        {
            // The saved password must never be sent to a different server or account.
            var (saved,_)=await store.ReadMail(ct);
            if(saved is null)return Invalid("Enter the password.");
            if(!saved.Host.Equals(host,StringComparison.OrdinalIgnoreCase)||saved.Port!=request.Port||
               !saved.Sender.Equals(sender,StringComparison.OrdinalIgnoreCase))
                return Invalid("Enter the password again when you change the sending address, mail server or port.");
            password=saved.Password;
        }
        await store.SaveMail(new FeedbackMailAccount(to,sender,host,request.Port,password),operatorId,ct);
        logger.LogInformation("Feedback mail settings changed by operator {OperatorId}.",operatorId);
        return Results.NoContent();
    }

    /// <returns>Null when the email could not be sent.</returns>
    private static async Task<string?> TrySend(FeedbackMailer mailer,FeedbackMailAccount account,OutboundMessage message,
        ILogger logger)
    {
        try{return await mailer.Send(account,message,CancellationToken.None);}
        catch(Exception error)
        {
            // Delivery errors carry SMTP/configuration detail only, never the message or the password.
            logger.LogError(error,"Feedback email could not be sent.");
            return null;
        }
    }

    private static bool IsAddress(string text)=>
        text.Length<=254&&MailAddress.TryCreate(text,out var parsed)&&parsed.Address==text;
}
