using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using SmartX.Core.Contracts;

namespace SmartX.Client.Services;

// Tells the router and layout who is signed in by asking the gateway, since the cookie is
// HttpOnly. It only drives the UI; every endpoint still checks the cookie itself.
public sealed class GatewayAuthenticationStateProvider : AuthenticationStateProvider
{
    private static readonly AuthenticationState SignedOut = new(new ClaimsPrincipal(new ClaimsIdentity()));

    private readonly SmartXApiClient _api;
    private AuthenticationState? _state;

    public GatewayAuthenticationStateProvider(SmartXApiClient api) => _api = api;

    public override async Task<AuthenticationState> GetAuthenticationStateAsync()
    {
        if (_state is null)
        {
            OperatorProfileDto? operatorProfile = await _api.GetSessionAsync().ConfigureAwait(false);

            _state = operatorProfile is null ? SignedOut : SignedIn(operatorProfile);
        }

        return _state;
    }

    public async Task<ApiResult<OperatorProfileDto>> SignInAsync(SignInRequest request)
    {
        ApiResult<OperatorProfileDto> result = await _api.SignInAsync(request).ConfigureAwait(false);

        if (result is { IsSuccess: true, Value: not null })
        {
            Publish(SignedIn(result.Value));
        }

        return result;
    }

    public async Task SignOutAsync()
    {
        await _api.SignOutAsync().ConfigureAwait(false);
        Publish(SignedOut);
    }

    private void Publish(AuthenticationState state)
    {
        _state = state;
        NotifyAuthenticationStateChanged(Task.FromResult(state));
    }

    private static AuthenticationState SignedIn(OperatorProfileDto operatorProfile)
    {
        var identity = new ClaimsIdentity(
            [
                new Claim(ClaimTypes.Name, operatorProfile.DisplayName),
                new Claim(ClaimTypes.Email, operatorProfile.Email),
            ],
            authenticationType: "SmartX");

        return new AuthenticationState(new ClaimsPrincipal(identity));
    }
}
