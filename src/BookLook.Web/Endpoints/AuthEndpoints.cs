using System.Security.Claims;
using BookLook.Application.Abstractions;
using BookLook.Application.Contracts;
using BookLook.Application.Options;
using BookLook.Application.Services;
using BookLook.Domain.Enums;
using BookLook.Domain.Unions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace BookLook.Web.Endpoints;

public static class AuthSchemes
{
    public const string Session = "BookLook.Session";
    public const string MfaPending = "BookLook.MfaPending";
}

public static class AuthClaimTypes
{
    public const string FamilyId = "family_id";
    public const string FamilyName = "family_name";
    public const string SecurityStamp = "security_stamp";
    public const string AuthMethod = "amr";
}

public static class AuthEndpoints
{
    public static RouteGroupBuilder MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/auth").WithTags("Auth & MFA");

        group.MapGet("/status", async (
            HttpContext httpContext,
            AuthService authService,
            CancellationToken ct) =>
        {
            var basePath = httpContext.Request.PathBase.Value ?? string.Empty;

            if (httpContext.User.Identity?.IsAuthenticated == true &&
                TryReadSessionClaims(httpContext.User, out var userId, out var stamp))
            {
                var validated = await authService.ValidateSessionAsync(userId, stamp, ct);
                if (validated is not null)
                {
                    return TypedResults.Ok(new AuthStatusResponse(
                        IsAuthenticated: true,
                        MfaPending: false,
                        BasePath: basePath,
                        User: validated));
                }
            }

            var mfaAuth = await httpContext.AuthenticateAsync(AuthSchemes.MfaPending);
            var mfaPending = mfaAuth.Succeeded && mfaAuth.Principal is not null;

            return TypedResults.Ok(new AuthStatusResponse(
                IsAuthenticated: false,
                MfaPending: mfaPending,
                BasePath: basePath,
                User: null));
        })
        .AllowAnonymous()
        .WithName("GetAuthStatus");

        group.MapPost("/register", async (
            RegisterRequest request,
            AuthService authService,
            HttpContext httpContext,
            IHostEnvironment env,
            CancellationToken ct) =>
        {
            var ip = httpContext.Connection.RemoteIpAddress?.ToString();
            var exposeDevToken = env.IsDevelopment() || env.IsEnvironment("Testing");
            var outcome = await authService.RegisterAsync(request, ip, exposeDevToken, ct);

            return outcome switch
            {
                RegistrationSucceeded ok => await SignInAfterRegistrationAsync(httpContext, authService, ok, ct),
                EmailAlreadyRegistered dup => Results.Conflict(new
                {
                    code = "email_exists",
                    error = $"An account with email '{dup.Email}' already exists."
                }),
                InvalidInvitation inv => Results.BadRequest(new
                {
                    code = "invalid_invitation",
                    error = inv.Message
                }),
                WeakPassword weak => Results.BadRequest(new
                {
                    code = "weak_password",
                    error = weak.Message
                })
            };
        })
        .AllowAnonymous()
        .RequireRateLimiting("auth-strict")
        .WithName("RegisterFamilyAccount");

        group.MapPost("/verify-email", async (
            VerifyEmailRequest request,
            AuthService authService,
            HttpContext httpContext,
            CancellationToken ct) =>
        {
            var ip = httpContext.Connection.RemoteIpAddress?.ToString();
            var outcome = await authService.VerifyEmailAsync(request.Token, ip, ct);

            return outcome switch
            {
                EmailVerifiedSucceeded ok => Results.Ok(new { verified = true, email = ok.Email }),
                EmailVerificationInvalid invalid => Results.BadRequest(new { error = invalid.Message })
            };
        })
        .AllowAnonymous()
        .RequireRateLimiting("auth-strict")
        .WithName("VerifyEmail");

        group.MapPost("/login", async (
            LoginRequest request,
            AuthService authService,
            HttpContext httpContext,
            CancellationToken ct) =>
        {
            var ip = httpContext.Connection.RemoteIpAddress?.ToString();
            var outcome = await authService.LoginAsync(request, ip, ct);

            return outcome switch
            {
                LoginAuthenticated ok => await CompleteFullSignInAsync(
                    httpContext,
                    ok.UserId,
                    ok.FamilyId,
                    ok.FamilyName,
                    ok.Email,
                    ok.DisplayName,
                    ok.Role,
                    ok.SecurityStamp,
                    ok.EmailVerified,
                    ok.MfaEnabled,
                    amr: "pwd",
                    request.RememberMe),

                LoginMfaRequired mfa => await IssueMfaPendingCookieAsync(httpContext, mfa),

                InvalidCredentials err => Results.Problem(
                    title: "Invalid credentials",
                    detail: err.Message,
                    statusCode: StatusCodes.Status401Unauthorized),

                AccountLockedOut locked => Results.Problem(
                    title: "Account temporarily locked",
                    detail: locked.Message,
                    statusCode: StatusCodes.Status429TooManyRequests)
            };
        })
        .AllowAnonymous()
        .RequireRateLimiting("auth-strict")
        .WithName("Login");

        group.MapPost("/mfa/verify", async (
            VerifyMfaRequest request,
            AuthService authService,
            HttpContext httpContext,
            CancellationToken ct) =>
        {
            var mfaResult = await httpContext.AuthenticateAsync(AuthSchemes.MfaPending);
            if (!mfaResult.Succeeded ||
                mfaResult.Principal is null ||
                !TryReadSessionClaims(mfaResult.Principal, out var pendingUserId, out var pendingStamp))
            {
                return Results.Problem(
                    title: "MFA session expired",
                    detail: "Please sign in with your email and password again.",
                    statusCode: StatusCodes.Status401Unauthorized);
            }

            var ip = httpContext.Connection.RemoteIpAddress?.ToString();
            var outcome = await authService.VerifyMfaLoginAsync(pendingUserId, pendingStamp, request, ip, ct);

            return outcome switch
            {
                MfaVerified ok => await CompleteMfaSignInAsync(httpContext, ok, request.RememberMe),

                InvalidMfaCode invalid => Results.Problem(
                    title: "Invalid verification code",
                    detail: invalid.Message,
                    statusCode: StatusCodes.Status401Unauthorized),

                MfaChallengeInvalid expired => Results.Problem(
                    title: "MFA session expired",
                    detail: expired.Message,
                    statusCode: StatusCodes.Status401Unauthorized),

                AccountLockedOut locked => Results.Problem(
                    title: "Account temporarily locked",
                    detail: locked.Message,
                    statusCode: StatusCodes.Status429TooManyRequests)
            };
        })
        .AllowAnonymous()
        .RequireRateLimiting("auth-strict")
        .WithName("VerifyMfaLogin");

        group.MapPost("/logout", async (HttpContext httpContext) =>
        {
            await httpContext.SignOutAsync(AuthSchemes.Session);
            await httpContext.SignOutAsync(AuthSchemes.MfaPending);
            return TypedResults.NoContent();
        })
        .AllowAnonymous()
        .WithName("Logout");

        group.MapPost("/forgot-password", async (
            ForgotPasswordRequest request,
            AuthService authService,
            HttpContext httpContext,
            IHostEnvironment env,
            CancellationToken ct) =>
        {
            var ip = httpContext.Connection.RemoteIpAddress?.ToString();
            var exposeDevToken = env.IsDevelopment() || env.IsEnvironment("Testing");
            var devToken = await authService.RequestPasswordResetAsync(request.Email, ip, exposeDevToken, ct);

            // Always return identical 200 OK response to prevent email enumeration
            return Results.Ok(new
            {
                message = "If an account exists for that email address, a password reset link has been sent.",
                devResetToken = devToken
            });
        })
        .AllowAnonymous()
        .RequireRateLimiting("auth-strict")
        .WithName("ForgotPassword");

        group.MapPost("/reset-password", async (
            ResetPasswordRequest request,
            AuthService authService,
            HttpContext httpContext,
            CancellationToken ct) =>
        {
            var ip = httpContext.Connection.RemoteIpAddress?.ToString();
            var outcome = await authService.ResetPasswordAsync(request, ip, ct);

            return outcome switch
            {
                PasswordResetSucceeded ok => await ClearCookiesAfterResetAsync(httpContext, ok.Email),
                PasswordResetTokenInvalid invalid => Results.BadRequest(new { error = invalid.Message }),
                WeakPassword weak => Results.BadRequest(new { error = weak.Message })
            };
        })
        .AllowAnonymous()
        .RequireRateLimiting("auth-strict")
        .WithName("ResetPassword");

        // --- Authenticated MFA & Password Management ---

        group.MapPost("/mfa/setup", async (
            ITenantContext tenantContext,
            AuthService authService,
            CancellationToken ct) =>
        {
            var setup = await authService.BeginMfaSetupAsync(tenantContext.RequireUserId(), ct);
            return TypedResults.Ok(setup);
        })
        .RequireAuthorization()
        .WithName("BeginMfaSetup");

        group.MapPost("/mfa/confirm", async (
            ConfirmMfaRequest request,
            ITenantContext tenantContext,
            AuthService authService,
            HttpContext httpContext,
            CancellationToken ct) =>
        {
            var userId = tenantContext.RequireUserId();
            var ip = httpContext.Connection.RemoteIpAddress?.ToString();
            var outcome = await authService.ConfirmMfaSetupAsync(userId, request.Code, ip, ct);

            return outcome switch
            {
                MfaActivated activated => await RefreshCookieAndReturnAsync(
                    httpContext,
                    authService,
                    userId,
                    activated.SecurityStamp,
                    amr: "mfa",
                    new { mfaEnabled = true, recoveryCodes = activated.RecoveryCodes },
                    ct),

                MfaNotPending notPending => Results.BadRequest(new { error = notPending.Message }),
                InvalidMfaCode invalid => Results.BadRequest(new { error = invalid.Message })
            };
        })
        .RequireAuthorization()
        .WithName("ConfirmMfaSetup");

        group.MapPost("/mfa/disable", async (
            DisableMfaRequest request,
            ITenantContext tenantContext,
            AuthService authService,
            HttpContext httpContext,
            CancellationToken ct) =>
        {
            var userId = tenantContext.RequireUserId();
            var ip = httpContext.Connection.RemoteIpAddress?.ToString();
            var outcome = await authService.DisableMfaAsync(userId, request, ip, ct);

            return outcome switch
            {
                MfaDisabled disabled => await RefreshCookieAndReturnAsync(
                    httpContext,
                    authService,
                    userId,
                    disabled.SecurityStamp,
                    amr: "pwd",
                    new { mfaEnabled = false },
                    ct),

                InvalidCredentials invalid => Results.BadRequest(new { error = invalid.Message }),
                InvalidMfaCode invalidCode => Results.BadRequest(new { error = invalidCode.Message }),
                MfaNotEnabled notEnabled => Results.BadRequest(new { error = notEnabled.Message })
            };
        })
        .RequireAuthorization()
        .WithName("DisableMfa");

        group.MapPost("/mfa/recovery-codes/regenerate", async (
            RegenerateRecoveryCodesRequest request,
            ITenantContext tenantContext,
            AuthService authService,
            HttpContext httpContext,
            CancellationToken ct) =>
        {
            var userId = tenantContext.RequireUserId();
            var ip = httpContext.Connection.RemoteIpAddress?.ToString();
            var outcome = await authService.RegenerateRecoveryCodesAsync(userId, request, ip, ct);

            return outcome switch
            {
                RecoveryCodesRegenerated regenerated => Results.Ok(new { recoveryCodes = regenerated.RecoveryCodes }),
                InvalidCredentials invalid => Results.BadRequest(new { error = invalid.Message }),
                InvalidMfaCode invalidCode => Results.BadRequest(new { error = invalidCode.Message }),
                MfaNotEnabled notEnabled => Results.BadRequest(new { error = notEnabled.Message })
            };
        })
        .RequireAuthorization()
        .WithName("RegenerateMfaRecoveryCodes");

        group.MapPost("/change-password", async (
            ChangePasswordRequest request,
            ITenantContext tenantContext,
            AuthService authService,
            HttpContext httpContext,
            CancellationToken ct) =>
        {
            var userId = tenantContext.RequireUserId();
            var ip = httpContext.Connection.RemoteIpAddress?.ToString();
            var outcome = await authService.ChangePasswordAsync(userId, request, ip, ct);

            return outcome switch
            {
                PasswordChanged changed => await RefreshCookieAndReturnAsync(
                    httpContext,
                    authService,
                    userId,
                    changed.SecurityStamp,
                    amr: httpContext.User.FindFirstValue(AuthClaimTypes.AuthMethod) ?? "pwd",
                    new { passwordChanged = true },
                    ct),

                InvalidCredentials invalid => Results.BadRequest(new { error = invalid.Message }),
                WeakPassword weak => Results.BadRequest(new { error = weak.Message })
            };
        })
        .RequireAuthorization()
        .WithName("ChangePassword");

        return group;
    }

    public static bool TryReadSessionClaims(ClaimsPrincipal principal, out Guid userId, out string securityStamp)
    {
        userId = Guid.Empty;
        securityStamp = string.Empty;

        var idRaw = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        var stamp = principal.FindFirstValue(AuthClaimTypes.SecurityStamp);

        if (!Guid.TryParse(idRaw, out userId) || string.IsNullOrWhiteSpace(stamp))
        {
            return false;
        }

        securityStamp = stamp;
        return true;
    }

    private static async Task<IResult> SignInAfterRegistrationAsync(
        HttpContext httpContext,
        AuthService authService,
        RegistrationSucceeded ok,
        CancellationToken ct)
    {
        var opts = httpContext.RequestServices.GetRequiredService<IOptions<BookLookOptions>>().Value;
        if (opts.RequireEmailVerification && !ok.EmailVerified)
        {
            return Results.Created($"{httpContext.Request.PathBase.Value}/api/account", new
            {
                status = "verification_required",
                email = ok.Email,
                message = $"Account created! We sent a verification link to {ok.Email}. Click the link in your email before signing in.",
                devVerificationToken = ok.DevVerificationToken
            });
        }

        // Reload SecurityStamp for cookie issuance
        var stamp = await GetSecurityStampAsync(httpContext, ok.UserId, ct);
        var dbUser = await authService.ValidateSessionAsync(ok.UserId, stamp, ct);

        await SignInSessionCookieAsync(
            httpContext,
            ok.UserId,
            ok.FamilyId,
            ok.FamilyName,
            ok.Email,
            ok.DisplayName,
            ok.Role,
            stamp,
            amr: "pwd",
            rememberMe: true);

        return Results.Created($"{httpContext.Request.PathBase.Value}/api/account", new
        {
            status = "authenticated",
            user = dbUser ?? new AuthenticatedUserDto(
                ok.UserId,
                ok.FamilyId,
                ok.FamilyName,
                ok.Email,
                ok.DisplayName,
                ok.Role,
                ok.EmailVerified,
                MfaEnabled: false),
            devVerificationToken = ok.DevVerificationToken
        });
    }

    private static async Task<string> GetSecurityStampAsync(HttpContext httpContext, Guid userId, CancellationToken ct)
    {
        var db = httpContext.RequestServices.GetRequiredService<IBookLookDbContext>();
        return await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.FirstAsync(
            db.Users.Where(u => u.Id == userId).Select(u => u.SecurityStamp),
            ct);
    }

    private static async Task<IResult> ClearCookiesAfterResetAsync(HttpContext httpContext, string email)
    {
        await httpContext.SignOutAsync(AuthSchemes.Session);
        await httpContext.SignOutAsync(AuthSchemes.MfaPending);
        return Results.Ok(new { passwordReset = true, email });
    }

    private static async Task<IResult> IssueMfaPendingCookieAsync(HttpContext httpContext, LoginMfaRequired mfa)
    {
        await httpContext.SignOutAsync(AuthSchemes.Session);

        var identity = new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, mfa.UserId.ToString("D")),
                new Claim(ClaimTypes.Email, mfa.Email),
                new Claim(AuthClaimTypes.SecurityStamp, mfa.SecurityStamp)
            ],
            AuthSchemes.MfaPending);

        await httpContext.SignInAsync(
            AuthSchemes.MfaPending,
            new ClaimsPrincipal(identity),
            new AuthenticationProperties
            {
                IsPersistent = false,
                ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(5)
            });

        return Results.Ok(new
        {
            status = "mfa_required",
            email = mfa.Email
        });
    }

    private static async Task<IResult> CompleteFullSignInAsync(
        HttpContext httpContext,
        Guid userId,
        Guid familyId,
        string familyName,
        string email,
        string displayName,
        FamilyRole role,
        string securityStamp,
        bool emailVerified,
        bool mfaEnabled,
        string amr,
        bool rememberMe)
    {
        await httpContext.SignOutAsync(AuthSchemes.MfaPending);
        await SignInSessionCookieAsync(
            httpContext,
            userId,
            familyId,
            familyName,
            email,
            displayName,
            role,
            securityStamp,
            amr,
            rememberMe);

        return Results.Ok(new
        {
            status = "authenticated",
            user = new AuthenticatedUserDto(userId, familyId, familyName, email, displayName, role, emailVerified, mfaEnabled)
        });
    }

    private static async Task<IResult> CompleteMfaSignInAsync(
        HttpContext httpContext,
        MfaVerified ok,
        bool rememberMe)
    {
        await httpContext.SignOutAsync(AuthSchemes.MfaPending);
        await SignInSessionCookieAsync(
            httpContext,
            ok.UserId,
            ok.FamilyId,
            ok.FamilyName,
            ok.Email,
            ok.DisplayName,
            ok.Role,
            ok.SecurityStamp,
            amr: "mfa",
            rememberMe);

        return Results.Ok(new
        {
            status = "authenticated",
            usedRecoveryCode = ok.UsedRecoveryCode,
            remainingRecoveryCodes = ok.RemainingRecoveryCodes,
            user = new AuthenticatedUserDto(
                ok.UserId,
                ok.FamilyId,
                ok.FamilyName,
                ok.Email,
                ok.DisplayName,
                ok.Role,
                ok.EmailVerified,
                MfaEnabled: true)
        });
    }

    private static async Task<IResult> RefreshCookieAndReturnAsync(
        HttpContext httpContext,
        AuthService authService,
        Guid userId,
        string newSecurityStamp,
        string amr,
        object payload,
        CancellationToken ct)
    {
        var user = await authService.ValidateSessionAsync(userId, newSecurityStamp, ct);
        if (user is not null)
        {
            await SignInSessionCookieAsync(
                httpContext,
                user.UserId,
                user.FamilyId,
                user.FamilyName,
                user.Email,
                user.DisplayName,
                user.Role,
                newSecurityStamp,
                amr,
                rememberMe: true);
        }

        return Results.Ok(payload);
    }

    private static Task SignInSessionCookieAsync(
        HttpContext httpContext,
        Guid userId,
        Guid familyId,
        string familyName,
        string email,
        string displayName,
        FamilyRole role,
        string securityStamp,
        string amr,
        bool rememberMe)
    {
        var identity = new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, userId.ToString("D")),
                new Claim(ClaimTypes.Email, email),
                new Claim(ClaimTypes.Name, displayName),
                new Claim(ClaimTypes.Role, role.ToString()),
                new Claim(AuthClaimTypes.FamilyId, familyId.ToString("D")),
                new Claim(AuthClaimTypes.FamilyName, familyName),
                new Claim(AuthClaimTypes.SecurityStamp, securityStamp),
                new Claim(AuthClaimTypes.AuthMethod, amr)
            ],
            AuthSchemes.Session);

        return httpContext.SignInAsync(
            AuthSchemes.Session,
            new ClaimsPrincipal(identity),
            new AuthenticationProperties
            {
                IsPersistent = rememberMe,
                ExpiresUtc = rememberMe
                    ? DateTimeOffset.UtcNow.AddDays(14)
                    : DateTimeOffset.UtcNow.AddHours(12)
            });
    }
}
