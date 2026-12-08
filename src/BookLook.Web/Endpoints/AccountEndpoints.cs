using System.Text.Json;
using System.Text.Json.Serialization;
using BookLook.Application.Contracts;
using BookLook.Application.Services;
using BookLook.Domain.Unions;
using Microsoft.AspNetCore.Authentication;

namespace BookLook.Web.Endpoints;

public static class AccountEndpoints
{
    private static readonly JsonSerializerOptions ExportJsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static RouteGroupBuilder MapAccountEndpoints(this RouteGroupBuilder apiGroup)
    {
        var group = apiGroup.MapGroup("/account").WithTags("Family Account & Privacy");

        group.MapGet("/", async (FamilyAccountService service, CancellationToken ct) =>
            TypedResults.Ok(await service.GetOverviewAsync(ct)))
            .WithName("GetAccountOverview");

        group.MapPut("/family", async (
            UpdateFamilySettingsRequest request,
            FamilyAccountService service,
            HttpContext httpContext,
            CancellationToken ct) =>
        {
            var ip = httpContext.Connection.RemoteIpAddress?.ToString();
            var updated = await service.UpdateFamilySettingsAsync(request, ip, ct);
            return updated
                ? Results.Ok(new { updated = true })
                : Results.Forbid();
        })
        .WithName("UpdateFamilySettings");

        group.MapPost("/invitations", async (
            CreateInvitationRequest request,
            FamilyAccountService service,
            HttpContext httpContext,
            IHostEnvironment env,
            CancellationToken ct) =>
        {
            var ip = httpContext.Connection.RemoteIpAddress?.ToString();
            var exposeDevToken = env.IsDevelopment() || env.IsEnvironment("Testing");
            var outcome = await service.CreateInvitationAsync(request, ip, exposeDevToken, ct);

            return outcome switch
            {
                InvitationCreated created => Results.Created(
                    $"{httpContext.Request.PathBase.Value}/api/account/invitations/{created.InvitationId}",
                    created),
                EmailAlreadyRegistered dup => Results.Conflict(new
                {
                    error = $"'{dup.Email}' already has a Book Look account."
                }),
                ForbiddenRole forbidden => Results.Problem(
                    title: "Owner role required",
                    detail: forbidden.Message,
                    statusCode: StatusCodes.Status403Forbidden)
            };
        })
        .RequireRateLimiting("auth-strict")
        .WithName("CreateFamilyInvitation");

        group.MapDelete("/invitations/{id:guid}", async (
            Guid id,
            FamilyAccountService service,
            HttpContext httpContext,
            CancellationToken ct) =>
        {
            var ip = httpContext.Connection.RemoteIpAddress?.ToString();
            var revoked = await service.RevokeInvitationAsync(id, ip, ct);
            return revoked ? Results.NoContent() : Results.NotFound();
        })
        .WithName("RevokeFamilyInvitation");

        group.MapGet("/export", async (
            FamilyAccountService service,
            HttpContext httpContext,
            CancellationToken ct) =>
        {
            var ip = httpContext.Connection.RemoteIpAddress?.ToString();
            var export = await service.ExportFamilyDataAsync(ip, ct);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(export, ExportJsonOptions);
            return Results.File(
                bytes,
                contentType: "application/json",
                fileDownloadName: $"booklook-family-export-{DateTimeOffset.UtcNow:yyyy-MM-dd}.json");
        })
        .WithName("ExportFamilyData");

        group.MapPost("/delete", async (
            DeleteAccountRequest request,
            FamilyAccountService service,
            HttpContext httpContext,
            CancellationToken ct) =>
        {
            var (succeeded, errorMessage) = await service.DeleteAccountAsync(request, ct);
            if (!succeeded)
            {
                return Results.BadRequest(new { error = errorMessage ?? "Could not delete account." });
            }

            await httpContext.SignOutAsync(AuthSchemes.Session);
            await httpContext.SignOutAsync(AuthSchemes.MfaPending);
            return Results.Ok(new { deleted = true });
        })
        .WithName("DeleteAccountOrFamily");

        return group;
    }
}
