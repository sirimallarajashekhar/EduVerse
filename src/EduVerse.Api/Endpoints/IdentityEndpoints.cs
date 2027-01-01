using System.Security.Claims;
using EduVerse.Api.Security;
using EduVerse.Application.Identity;
using EduVerse.Application.Tenancy;
using EduVerse.Contracts;
using Microsoft.AspNetCore.RateLimiting;
using MySqlConnector;

namespace EduVerse.Api.Endpoints;

public static class IdentityEndpoints
{
    public static IEndpointRouteBuilder MapIdentityEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/identity");
        group.MapPost("/login", async (LoginRequest request, IdentityService service, CancellationToken ct) =>
        {
            var result = await service.LoginAsync(request.TenantSlug, request.Email, request.Password, ct);
            if (result.Ticket is { } ticket)
                return Results.Ok(new LoginResponse(ticket.AccessToken, ticket.ExpiresUtc, ticket.DisplayName, ticket.Email, ticket.UserId.ToString("D"), ticket.TenantId, ticket.RoleCode));
            return result.Choices.Count > 0
                ? Results.Json(new InstitutionSelection(result.Choices.Select(x => new InstitutionChoice(x.Code, x.Name)).ToList()), statusCode: 409)
                : Results.Problem(statusCode: 401, title: "Invalid credentials or institution");
        }).RequireRateLimiting("auth");

        group.MapPost("/password-reset/request", async (PasswordResetRequest request,
            IdentityService service, IPasswordResetMessenger messenger, ILoggerFactory loggers, CancellationToken ct) =>
        {
            if (messenger.Delivery == PasswordLinkDelivery.NotConfigured)
            {
                loggers.CreateLogger("Identity").LogError("Password reset requested, but PasswordReset email settings are missing.");
                return Results.Accepted(value: new PasswordResetAccepted(PasswordResetAccepted.NotConfigured));
            }
            try { await service.RequestResetAsync(request.Email, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Same response whether account exists or SMTP is unavailable. Never log tokens.
                loggers.CreateLogger("Identity").LogError("Password reset notification failed.");
            }
            return Results.Accepted(value: new PasswordResetAccepted(messenger.Delivery == PasswordLinkDelivery.Folder
                ? PasswordResetAccepted.Folder : PasswordResetAccepted.Email));
        }).RequireRateLimiting("auth");

        group.MapPost("/password-reset/confirm", async (PasswordResetConfirm request,
            IdentityService service, CancellationToken ct) =>
        {
            var ok = await service.ConfirmResetAsync(request.Token, request.Password, ct);
            return ok ? Results.NoContent() : Results.Problem(statusCode: 400, title: "Invalid or expired reset token/password");
        }).RequireRateLimiting("auth");

        var protectedGroup = group.MapGroup("").RequireAuthorization();
        protectedGroup.MapGet("/session", () => Results.NoContent());
        protectedGroup.MapPost("/session/renew", async (ClaimsPrincipal user, IdentityService service, CancellationToken ct) =>
        {
            if (!Guid.TryParse(user.FindFirst("sid")?.Value, out var sid) ||
                !Guid.TryParse(user.FindFirst("sub")?.Value, out var uid) ||
                !Guid.TryParse(user.FindFirst("tenant_id")?.Value, out var tid) ||
                user.FindFirst("role")?.Value is not { } role ||
                JwtTokenIssuer.SignedIn(user) is not { } signedIn)
                return Results.Unauthorized();
            return await service.RenewAsync(sid, uid, tid, role, signedIn, ct) is { } renewed
                ? Results.Ok(new SessionRenewed(renewed.AccessToken, renewed.ExpiresUtc))
                : Results.Unauthorized();
        });
        protectedGroup.MapGet("/me", (ClaimsPrincipal user) =>
        {
            var tenant = user.FindFirst("tenant_id")?.Value;
            var subject = user.FindFirst("sub")?.Value;
            return Guid.TryParse(tenant, out var id) && !string.IsNullOrEmpty(subject)
                ? Results.Ok(new { subjectId = subject, tenantId = id })
                : Results.Problem(statusCode: 403, title: "Invalid identity claims");
        });

        protectedGroup.MapPost("/logout", async (ClaimsPrincipal user, IdentityService service, CancellationToken ct) =>
        {
            if (!Guid.TryParse(user.FindFirst("sid")?.Value, out var sid) ||
                !Guid.TryParse(user.FindFirst("sub")?.Value, out var uid) ||
                !Guid.TryParse(user.FindFirst("tenant_id")?.Value, out var tid))
                return Results.Problem(statusCode: 403, title: "Invalid session claims");
            await service.LogoutAsync(sid, uid, tid, ct);
            return Results.NoContent();
        });

        protectedGroup.MapGet("/users", async (ITenantContext context, IdentityService service, CancellationToken ct) =>
        {
            if (!context.TryGet(out var tenant) || tenant is null) return Results.Forbid();
            try { return Results.Ok(await service.UsersAsync(tenant, ct)); }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
        });
        protectedGroup.MapPost("/users", async (ITenantContext context, UserCreateRequest request,
            IdentityService service, CancellationToken ct) =>
        {
            if (!context.TryGet(out var tenant) || tenant is null) return Results.Forbid();
            try
            {
                var sent = await service.InviteAsync(tenant, request.Email, request.DisplayName, request.RoleCode, ct);
                return Results.Accepted(value: new { activationEmailSent = sent });
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (ArgumentException) { return Results.BadRequest(new { message = "Invalid account details." }); }
            catch (MySqlException ex) when (ex.Number == 1062)
            { return Results.Conflict(new { message = "User already belongs to this institution." }); }
        });
        protectedGroup.MapPost("/users/{userId:guid}/deactivate",
            async (Guid userId, ITenantContext context, IdentityService service, CancellationToken ct) =>
            {
                if (!context.TryGet(out var tenant) || tenant is null) return Results.Forbid();
                try
                {
                    return await service.DeactivateMemberAsync(tenant, userId, ct)
                        ? Results.NoContent()
                        : Results.NotFound();
                }
                catch (UnauthorizedAccessException) { return Results.Forbid(); }
            });

        protectedGroup.MapPost("/permissions", async (ITenantContext context, PermissionGrantRequest request,
            IdentityService service, CancellationToken ct) =>
        {
            if (!context.TryGet(out var tenant) || tenant is null) return Results.Forbid();
            if (request.RoleCode != "MEMBER") return Results.BadRequest(new { message = "Only MEMBER grants are configurable." });
            try
            {
                await service.GrantPermissionAsync(tenant, request.PermissionCode, ct);
                return Results.NoContent();
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (ArgumentException) { return Results.BadRequest(new { message = "Unknown permission." }); }
        });
        protectedGroup.MapPost("/campus-access", async (ITenantContext context, CampusGrantRequest request,
            IdentityService service, CancellationToken ct) =>
        {
            if (!context.TryGet(out var tenant) || tenant is null) return Results.Forbid();
            try
            {
                return await service.GrantCampusAsync(tenant, request.UserId, request.CampusId, ct)
                    ? Results.NoContent()
                    : Results.NotFound();
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
        });

        protectedGroup.MapGet("/permissions/check", async (ITenantContext context,
            string permission, Guid? campusId, IdentityService service, CancellationToken ct) =>
        {
            if (!context.TryGet(out var tenant) || tenant is null) return Results.Forbid();
            if (!KnownPermissions.All.Contains(permission)) return Results.BadRequest();
            var granted = await service.AllowedAsync(tenant, permission, campusId, ct);
            return Results.Ok(new { allowed = granted });
        });
        return app;
    }
}
