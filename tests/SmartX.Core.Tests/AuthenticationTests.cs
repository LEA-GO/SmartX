using Microsoft.Extensions.Logging.Abstractions;
using SmartX.Api.Security;
using SmartX.Api.Services;
using SmartX.Core.Contracts;

namespace SmartX.Core.Tests;

public sealed class SignInValidatorTests
{
    [Fact]
    public void CompleteCredentialsPass() =>
        Assert.Empty(SignInValidator.Validate(new SignInRequest("operator@smartx.local", "a password")));

    [Fact]
    public void MissingBothFieldsIsReportedAgainstBoth()
    {
        IReadOnlyList<FieldError> errors = SignInValidator.Validate(new SignInRequest(string.Empty, string.Empty));

        Assert.Equal(2, errors.Count);
        Assert.Contains(errors, e => e.Field == nameof(SignInRequest.Email));
        Assert.Contains(errors, e => e.Field == nameof(SignInRequest.Password));
    }

    [Theory]
    [InlineData("operator")]
    [InlineData("@smartx.local")]
    [InlineData("operator@")]
    [InlineData("two@at@signs.local")]
    [InlineData("has space@smartx.local")]
    [InlineData("   ")]
    public void MalformedAddressIsRejected(string email)
    {
        IReadOnlyList<FieldError> errors = SignInValidator.Validate(new SignInRequest(email, "a password"));

        Assert.Single(errors);
        Assert.Equal(nameof(SignInRequest.Email), errors[0].Field);
    }

    [Fact]
    public void OverlongFieldsAreRejected()
    {
        string email = new string('a', SignInValidator.MaxEmailLength) + "@smartx.local";
        string password = new string('p', SignInValidator.MaxPasswordLength + 1);

        IReadOnlyList<FieldError> errors = SignInValidator.Validate(new SignInRequest(email, password));

        Assert.Equal(2, errors.Count);
    }

    [Fact]
    public void NullRequestIsReportedRatherThanThrowing() =>
        Assert.Single(SignInValidator.Validate(null!));

    [Theory]
    [InlineData("Operator@SmartX.Local", "operator@smartx.local")]
    [InlineData("  operator@smartx.local  ", "operator@smartx.local")]
    public void AddressIsNormalisedForLookup(string typed, string expected) =>
        Assert.Equal(expected, SignInValidator.NormaliseEmail(typed));
}
public sealed class SessionStoreTests
{
    private static readonly OperatorProfileDto Operator = new("operator@smartx.local", "Fleet Operator");

    private static SessionStore Store(ManualClock clock, int idleMinutes = 30) =>
        new(new GatewayOptions { SessionIdleMinutes = idleMinutes }, clock);

    [Fact]
    public void IssuedTokenResolvesToItsOperator()
    {
        SessionStore store = Store(new ManualClock());
        string token = store.Issue(Operator);

        Assert.True(store.TryResolve(token, out OperatorProfileDto resolved));
        Assert.Equal(Operator, resolved);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-token")]
    public void UnknownTokenDoesNotResolve(string token)
    {
        SessionStore store = Store(new ManualClock());
        store.Issue(Operator);

        Assert.False(store.TryResolve(token, out _));
    }

    [Fact]
    public void EveryTokenIsDistinct()
    {
        SessionStore store = Store(new ManualClock());

        Assert.NotEqual(store.Issue(Operator), store.Issue(Operator));
        Assert.Equal(2, store.Count);
    }

    [Fact]
    public void RevokedTokenStopsWorking()
    {
        SessionStore store = Store(new ManualClock());
        string token = store.Issue(Operator);

        store.Revoke(token);

        Assert.False(store.TryResolve(token, out _));
        Assert.Equal(0, store.Count);
    }

    [Fact]
    public void IdleSessionExpires()
    {
        var clock = new ManualClock();
        SessionStore store = Store(clock, idleMinutes: 30);
        string token = store.Issue(Operator);

        clock.Advance(TimeSpan.FromMinutes(31));

        Assert.False(store.TryResolve(token, out _));
    }

    // Using the console keeps the session alive; only an idle one lapses.
    [Fact]
    public void UseExtendsTheDeadline()
    {
        var clock = new ManualClock();
        SessionStore store = Store(clock, idleMinutes: 30);
        string token = store.Issue(Operator);

        for (int i = 0; i < 4; i++)
        {
            clock.Advance(TimeSpan.FromMinutes(20));
            Assert.True(store.TryResolve(token, out _));
        }

        clock.Advance(TimeSpan.FromMinutes(31));

        Assert.False(store.TryResolve(token, out _));
    }

    // Expired sessions are dropped rather than accumulating for the process's life.
    [Fact]
    public void ExpiredSessionsAreNotKept()
    {
        var clock = new ManualClock();
        SessionStore store = Store(clock, idleMinutes: 30);
        store.Issue(Operator);
        store.Issue(Operator);

        clock.Advance(TimeSpan.FromMinutes(31));
        store.Issue(Operator);

        Assert.Equal(1, store.Count);
    }

    // A clock the test moves, so expiry is checked without waiting for it.
    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 1, 1, 9, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan elapsed) => _now = _now.Add(elapsed);
    }
}

// Turning what Firebase sends back into the profile the console shows. The gateway holds
// no accounts of its own, so this mapping is the whole of what it knows about an operator.
public sealed class FirebaseAuthenticatorTests
{
    [Fact]
    public void AVerifiedSignInBecomesAProfile()
    {
        OperatorProfileDto? profile = FirebaseAuthenticator.ToProfile(
            new FirebaseSignInResult("uid-1", "operator@smartx.local", "Fleet Operator", "token"));

        Assert.NotNull(profile);
        Assert.Equal("operator@smartx.local", profile.Email);
        Assert.Equal("Fleet Operator", profile.DisplayName);
    }

    // A Firebase account does not have to carry a display name, and the whole address in
    // the header reads worse than a name.
    [Theory]
    [InlineData("operator@smartx.local", "Operator")]
    [InlineData("fleet.operator@smartx.local", "Fleet Operator")]
    [InlineData("night_shift@smartx.local", "Night Shift")]
    public void AMissingDisplayNameIsTakenFromTheAddress(string email, string expected)
    {
        OperatorProfileDto? profile = FirebaseAuthenticator.ToProfile(
            new FirebaseSignInResult("uid-1", email, null, "token"));

        Assert.Equal(expected, profile?.DisplayName);
    }

    // Anything without an address is not somebody the console can show as signed in.
    [Fact]
    public void AResponseWithoutAnAddressIsNotAProfile()
    {
        Assert.Null(FirebaseAuthenticator.ToProfile(new FirebaseSignInResult("uid-1", null, "Name", "token")));
        Assert.Null(FirebaseAuthenticator.ToProfile(new FirebaseSignInResult("uid-1", "  ", "Name", "token")));
        Assert.Null(FirebaseAuthenticator.ToProfile(null));
    }

    [Fact]
    public void WithoutAProjectNobodyCanSignIn()
    {
        Assert.False(new GatewayOptions().Firebase.IsConfigured);
        Assert.False(new GatewayOptions { Firebase = { ProjectId = "p" } }.Firebase.IsConfigured);
        Assert.True(new GatewayOptions { Firebase = { ProjectId = "p", ApiKey = "k" } }.Firebase.IsConfigured);
    }
}
