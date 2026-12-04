using BookLook.Application.Contracts;
using BookLook.Application.Services;
using BookLook.Domain.Enums;
using BookLook.Domain.Unions;

namespace BookLook.Web.Endpoints;

public static class CheckoutEndpoints
{
    public static void MapLibraryDataEndpoints(this RouteGroupBuilder apiGroup)
    {
        apiGroup.MapGet("/dashboard", async (
            CheckoutService service,
            HttpContext httpContext,
            bool? refresh,
            CancellationToken ct) =>
        {
            var (dashboard, fromCache) = await service.GetDashboardWithCacheStatusAsync(refresh ?? false, ct);
            httpContext.Response.Headers["X-Cache"] = fromCache ? "HIT" : "MISS";
            return TypedResults.Ok(dashboard);
        })
        .WithTags("Dashboard")
        .WithName("GetDashboard");

        var checkouts = apiGroup.MapGroup("/checkouts").WithTags("Checkouts");

        checkouts.MapGet("/", async (
            CheckoutService service,
            string? status,
            LibrarySystem? library,
            Guid? memberId,
            bool? wasReadOrUsed,
            string? search,
            CancellationToken ct) =>
            TypedResults.Ok(await service.GetCheckoutsAsync(status, library, memberId, wasReadOrUsed, search, ct)))
            .WithName("ListCheckouts");

        checkouts.MapPost("/{id:guid}/renew", async (
            Guid id,
            CheckoutService service,
            CancellationToken ct) =>
        {
            var outcome = await service.RenewCheckoutAsync(id, ct);

            return outcome switch
            {
                RenewalSucceeded ok => Results.Ok(ok),
                BlockedByHold hold => Results.Conflict(new
                {
                    code = "blocked_by_hold",
                    hold.CheckoutId,
                    hold.Title,
                    hold.DueDate,
                    message = hold.Message
                }),
                PastDueNotRenewable pastDue => Results.Conflict(new
                {
                    code = "past_due",
                    pastDue.CheckoutId,
                    pastDue.Title,
                    pastDue.DueDate,
                    pastDue.DaysOverdue,
                    message = pastDue.Message
                }),
                MaxRenewalsReached max => Results.Conflict(new
                {
                    code = "max_renewals",
                    max.CheckoutId,
                    max.Title,
                    max.RenewalCount,
                    max.MaxRenewals,
                    message = max.Message
                }),
                AlreadyReturned returned => Results.Conflict(new
                {
                    code = "already_returned",
                    returned.CheckoutId,
                    returned.Title,
                    returned.ReturnedOn,
                    message = "Item has already been returned."
                }),
                CheckoutNotFound notFound => Results.NotFound(new
                {
                    code = "not_found",
                    notFound.CheckoutId,
                    message = "Checkout record not found."
                }),
                LibraryOperationFailed err => Results.Problem(
                    title: "Library renewal failed",
                    detail: err.Message,
                    statusCode: err.IsAuthenticationFailure
                        ? StatusCodes.Status401Unauthorized
                        : StatusCodes.Status502BadGateway)
            };
        })
        .WithName("RenewCheckout");

        checkouts.MapPost("/renew-almost-due", async (
            CheckoutService service,
            LibrarySystem? library,
            CancellationToken ct) =>
            TypedResults.Ok(await service.RenewAllAlmostDueAsync(library, ct)))
            .WithName("RenewAllAlmostDue");

        checkouts.MapPut("/{id:guid}/feedback", async (
            Guid id,
            UpdateFeedbackRequest request,
            CheckoutService service,
            CancellationToken ct) =>
        {
            var outcome = await service.UpdateFeedbackAsync(id, request, ct);

            return outcome switch
            {
                FeedbackUpdated updated => Results.Ok(updated),
                InvalidRatingForUnreadItem invalid => Results.BadRequest(new { error = invalid.Message }),
                RatingOutOfRange outOfRange => Results.BadRequest(new { error = outOfRange.Message }),
                CheckoutNotFound notFound => Results.NotFound(new { error = $"Checkout {notFound.CheckoutId} not found." })
            };
        })
        .WithName("UpdateCheckoutFeedback");

        apiGroup.MapGet("/holds", async (
            CheckoutService service,
            LibrarySystem? library,
            bool? readyOnly,
            CancellationToken ct) =>
            TypedResults.Ok(await service.GetHoldsAsync(library, readyOnly, ct)))
            .WithTags("Holds")
            .WithName("ListHolds");

        apiGroup.MapGet("/catalog", async (
            CheckoutService service,
            LibrarySystem? library,
            string? search,
            CancellationToken ct) =>
            TypedResults.Ok(await service.GetCatalogAsync(library, search, ct)))
            .WithTags("Catalog")
            .WithName("ListCatalog");
    }
}
