using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using SmartX.Api.Services;
using SmartX.Core.Contracts;

namespace SmartX.Api.Security;

// Identifies the caller as a signed-in operator (session cookie) or a device (X-Device-Key).
// They get different roles, so a device can send telemetry but cannot use the console.
public sealed class GatewayAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    public const string SchemeName = "SmartX";
    public const string SessionCookieName = "smartx_session";
    public const string DeviceKeyHeaderName = "X-Device-Key";

    public const string OperatorRole = "operator";
    public const string DeviceRole = "device";

    private readonly SessionStore _sessions;
    private readonly GatewayOptions _options;

    public GatewayAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        SessionStore sessions,
        GatewayOptions gatewayOptions)
        : base(options, logger, encoder)
    {
        _sessions = sessions;
        _options = gatewayOptions;
    }

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (Request.Cookies.TryGetValue(SessionCookieName, out string? token)
            && !string.IsNullOrEmpty(token)
            && _sessions.TryResolve(token, out OperatorProfileDto operatorProfile))
        {
            return Task.FromResult(AuthenticateResult.Success(Ticket(
                OperatorRole,
                new Claim(ClaimTypes.Name, operatorProfile.DisplayName),
                new Claim(ClaimTypes.Email, operatorProfile.Email))));
        }

        if (IsDeviceKey(Request.Headers[DeviceKeyHeaderName].ToString()))
        {
            return Task.FromResult(AuthenticateResult.Success(Ticket(
                DeviceRole,
                new Claim(ClaimTypes.Name, "mesh device"))));
        }

        // No credentials is not a failure. The endpoint's own policy decides whether
        // anonymous is acceptable, and the login page has to be reachable by everyone.
        return Task.FromResult(AuthenticateResult.NoResult());
    }

    private bool IsDeviceKey(string presented)
    {
        if (presented.Length == 0 || _options.DeviceKey.Length == 0)
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(presented),
            Encoding.UTF8.GetBytes(_options.DeviceKey));
    }

    private static AuthenticationTicket Ticket(string role, params Claim[] claims)
    {
        var identity = new ClaimsIdentity(
            [.. claims, new Claim(ClaimTypes.Role, role)],
            SchemeName,
            ClaimTypes.Name,
            ClaimTypes.Role);

        return new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName);
    }
}
