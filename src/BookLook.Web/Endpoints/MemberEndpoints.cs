using BookLook.Application.Contracts;
using BookLook.Application.Services;
using BookLook.Domain.Unions;

namespace BookLook.Web.Endpoints;

public static class MemberEndpoints
{
    public static RouteGroupBuilder MapMemberEndpoints(this RouteGroupBuilder apiGroup)
    {
        var group = apiGroup.MapGroup("/members").WithTags("Household Members");

        group.MapGet("/", async (MemberService service, CancellationToken ct) =>
            TypedResults.Ok(await service.ListMembersAsync(ct)))
            .WithName("ListMembers");

        group.MapPost("/", async (
            CreateMemberRequest request,
            MemberService service,
            HttpContext httpContext,
            CancellationToken ct) =>
        {
            var outcome = await service.CreateMemberAsync(request, ct);
            var basePath = httpContext.Request.PathBase.Value ?? string.Empty;

            return outcome switch
            {
                MemberCreated created => Results.Created($"{basePath}/api/members/{created.MemberId}", created),
                DuplicateCardOnLibrary dup => Results.Conflict(new
                {
                    error = $"Card {dup.MaskedCardNumber} is already registered for {dup.LibrarySystem}."
                })
            };
        })
        .WithName("CreateMember");

        group.MapPut("/{id:guid}", async (
            Guid id,
            UpdateMemberRequest request,
            MemberService service,
            CancellationToken ct) =>
        {
            var updated = await service.UpdateMemberAsync(id, request, ct);
            return updated is null ? Results.NotFound() : Results.Ok(updated);
        })
        .WithName("UpdateMember");

        group.MapDelete("/{id:guid}", async (Guid id, MemberService service, CancellationToken ct) =>
        {
            var deleted = await service.DeleteMemberAsync(id, ct);
            return deleted ? Results.NoContent() : Results.NotFound();
        })
        .WithName("DeleteMember");

        group.MapPost("/{id:guid}/sync", async (Guid id, LibrarySyncService syncService, CancellationToken ct) =>
        {
            var outcome = await syncService.SyncMemberAsync(id, ct);

            return outcome switch
            {
                SyncSucceeded ok => Results.Ok(ok),
                MemberNotFound notFound => Results.NotFound(new { error = $"Member {notFound.MemberId} not found." }),
                LibraryOperationFailed err when err.IsAuthenticationFailure => Results.Problem(
                    title: "Library authentication failed",
                    detail: err.Message,
                    statusCode: StatusCodes.Status401Unauthorized),
                LibraryOperationFailed err => Results.Problem(
                    title: "Library sync failed",
                    detail: err.Message,
                    statusCode: StatusCodes.Status502BadGateway)
            };
        })
        .WithName("SyncMember");

        group.MapPost("/sync-all", async (LibrarySyncService syncService, CancellationToken ct) =>
            TypedResults.Ok(await syncService.SyncAllActiveMembersAsync(ct)))
            .WithName("SyncAllMembers");

        return group;
    }
}
