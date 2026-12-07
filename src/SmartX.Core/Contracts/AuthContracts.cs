namespace SmartX.Core.Contracts;

public sealed record SignInRequest(string Email, string Password);

// Who is signed in. Carries no credential material.
public sealed record OperatorProfileDto(string Email, string DisplayName);

