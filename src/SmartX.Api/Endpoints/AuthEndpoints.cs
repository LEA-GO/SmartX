using System.Security.Claims;
using SmartX.Api.Security;
using SmartX.Api.Services;
using SmartX.Core.Contracts;

namespace SmartX.Api.Endpoints;

// Signing an operator in and out of the console.
public static class AuthEndpoints
{
    // One message for every rejection. Saying whether it was the address or the password
    // that was wrong would confirm which accounts exist.
    private const string RejectedMessage = "That email address and password do not match an account.";

    private const string SessionCookieName = GatewayAuthenticationHandler.SessionCookieName;

    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/auth").WithTags("Authentication");

        group.MapPost("/signin", async (
            SignInRequest request,
            HttpContext context,
            FirebaseAuthenticator firebase,
            SessionStore sessions,
            ILogger<Program> logger) =>
        {
            IReadOnlyList<FieldError> errors = SignInValidator.Validate(request);

            if (errors.Count > 0)
            {
                return Results.BadRequest(new ApiError("Those credentials are not complete.", errors));
            }

            OperatorProfileDto? authenticated = await firebase.SignInAsync(
                SignInValidator.NormaliseEmail(request.Email),
                request.Password,
                context.RequestAborted);

            if (authenticated is not { } operatorProfile)
            {
                // The address is logged because a run of failures against one account is
                // worth seeing. The password is not, here or anywhere else.
                logger.LogWarning(
                    "Rejected a sign-in for {Email} from {RemoteAddress}.",
                    SignInValidator.NormaliseEmail(request.Email),
                    context.Connection.RemoteIpAddress);

                return Results.Json(new ApiError(RejectedMessage, []), statusCode: StatusCodes.Status401Unauthorized);
            }

            string token = sessions.Issue(operatorProfile);
            context.Response.Cookies.Append(SessionCookieName, token, CookieOptions(context));

            logger.LogInformation("{Email} signed in to the console.", operatorProfile.Email);

            return Results.Ok(operatorProfile);
        })
            .AllowAnonymous()
            .RequireRateLimiting(RateLimiting.SignInPolicy)
            .WithName("SignIn")
            .WithSummary("Signs an operator in and starts a session.");

        group.MapPost("/signout", (HttpContext context, SessionStore sessions) =>
        {
            if (context.Request.Cookies.TryGetValue(SessionCookieName, out string? token))
            {
                sessions.Revoke(token);
            }

            context.Response.Cookies.Delete(SessionCookieName, CookieOptions(context));

            return Results.NoContent();
        })
            .WithName("SignOut")
            .WithSummary("Ends the current session.");

        group.MapGet("/session", (ClaimsPrincipal user) =>
        {
            // Answering "nobody" with 204 rather than 401. The dashboard asks this on
            // every start-up, and a refused request would sit in the browser's console
            // looking like a fault instead of the expected answer.
            if (!user.IsInRole(GatewayAuthenticationHandler.OperatorRole))
            {
                return Results.NoContent();
            }

            return Results.Ok(new OperatorProfileDto(
                user.FindFirstValue(ClaimTypes.Email) ?? string.Empty,
                user.Identity?.Name ?? string.Empty));
        })
            .AllowAnonymous()
            .WithName("CurrentSession")
            .WithSummary("Who is signed in, or no content if nobody is.");

        return app;
    }

    // Not readable from script, not sent on cross-site requests, and gone when the browser
    // closes. Marked secure only when the request arrived over HTTPS, which leaves it working
    // on a local HTTP run.
    private static CookieOptions CookieOptions(HttpContext context) => new()
    {
        HttpOnly = true,
        SameSite = SameSiteMode.Strict,
        Secure = context.Request.IsHttps,
        Path = "/",
    };
}
