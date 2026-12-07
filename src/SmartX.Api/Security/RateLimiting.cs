using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using SmartX.Core.Contracts;

namespace SmartX.Api.Security;

// Throttles sign-in attempts, so a wrong password can be retried but a password list cannot be
// worked through.
public static class RateLimiting
{
    public const string SignInPolicy = "signin";

    private const int PermittedAttempts = 10;
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(5);

    public static IServiceCollection AddGatewayRateLimiting(this IServiceCollection services) =>
        services.AddRateLimiter(options =>
        {
            // Per caller, so one machine hammering the endpoint cannot lock everyone
            // else out of the console.
            options.AddPolicy(SignInPolicy, context => RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = PermittedAttempts,
                    Window = Window,
                }));

            options.OnRejected = async (context, cancellationToken) =>
            {
                context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;

                await context.HttpContext.Response.WriteAsJsonAsync(
                    new ApiError(
                        $"Too many sign-in attempts. Wait {Window.TotalMinutes:N0} minutes and try again.",
                        []),
                    cancellationToken);
            };
        });
}
