using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using BookLook.Application.Options;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.Extensions.Options;

namespace BookLook.Web.Endpoints;

public static class AuthEndpoints
{
    public const string Scheme = CookieAuthenticationDefaults.AuthenticationScheme;

    public sealed record LoginRequest(string Passphrase);

    public sealed record AuthStatusResponse(bool AuthRequired, bool IsAuthenticated, string BasePath);

    public static RouteGroupBuilder MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/auth").WithTags("Auth");

        group.MapGet("/status", (HttpContext httpContext, IOptions<BookLookOptions> options) =>
        {
            var required = !string.IsNullOrWhiteSpace(options.Value.HouseholdPassphrase);
            var authenticated = !required || (httpContext.User.Identity?.IsAuthenticated ?? false);
            return TypedResults.Ok(new AuthStatusResponse(required, authenticated, httpContext.Request.PathBase.Value ?? string.Empty));
        })
        .AllowAnonymous()
        .WithName("GetAuthStatus");

        group.MapPost("/login", async (
            LoginRequest request,
            HttpContext httpContext,
            IOptions<BookLookOptions> options) =>
        {
            var expected = options.Value.HouseholdPassphrase;
            if (string.IsNullOrWhiteSpace(expected))
            {
                return Results.Ok(new AuthStatusResponse(false, true, httpContext.Request.PathBase.Value ?? string.Empty));
            }

            if (string.IsNullOrEmpty(request.Passphrase) || !FixedTimeEquals(request.Passphrase, expected))
            {
                return Results.Problem(
                    title: "Invalid passphrase",
                    detail: "The household passphrase is incorrect.",
                    statusCode: StatusCodes.Status401Unauthorized);
            }

            var identity = new ClaimsIdentity(
                [new Claim(ClaimTypes.Name, "HouseholdMember"), new Claim(ClaimTypes.Role, "Household")],
                Scheme);

            await httpContext.SignInAsync(
                Scheme,
                new ClaimsPrincipal(identity),
                new AuthenticationProperties
                {
                    IsPersistent = true,
                    ExpiresUtc = DateTimeOffset.UtcNow.AddDays(30)
                });

            return Results.Ok(new AuthStatusResponse(true, true, httpContext.Request.PathBase.Value ?? string.Empty));
        })
        .AllowAnonymous()
        .WithName("HouseholdLogin");

        group.MapPost("/logout", async (HttpContext httpContext) =>
        {
            await httpContext.SignOutAsync(Scheme);
            return TypedResults.NoContent();
        })
        .AllowAnonymous()
        .WithName("HouseholdLogout");

        return group;
    }

    private static bool FixedTimeEquals(string provided, string expected)
    {
        var providedHash = SHA256.HashData(Encoding.UTF8.GetBytes(provided));
        var expectedHash = SHA256.HashData(Encoding.UTF8.GetBytes(expected));
        return CryptographicOperations.FixedTimeEquals(providedHash, expectedHash);
    }
}
