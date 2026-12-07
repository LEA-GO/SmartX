namespace SmartX.Core.Contracts;

// Checks that a sign-in attempt is well formed, for the login form and the API. Whether the
// credentials are right is only decided on the server.
public static class SignInValidator
{
    public const int MaxEmailLength = 128;
    public const int MaxPasswordLength = 256;

    public static IReadOnlyList<FieldError> Validate(SignInRequest request)
    {
        if (request is null)
        {
            return [new FieldError(string.Empty, "No credentials were submitted.")];
        }

        var errors = new List<FieldError>();

        ValidateEmail(request.Email, errors);

        if (string.IsNullOrEmpty(request.Password))
        {
            errors.Add(new FieldError(nameof(SignInRequest.Password), "Enter your password."));
        }
        else if (request.Password.Length > MaxPasswordLength)
        {
            errors.Add(new FieldError(
                nameof(SignInRequest.Password),
                $"A password cannot be longer than {MaxPasswordLength} characters."));
        }

        return errors;
    }

    private static void ValidateEmail(string? value, List<FieldError> errors)
    {
        const string field = nameof(SignInRequest.Email);

        if (string.IsNullOrWhiteSpace(value))
        {
            errors.Add(new FieldError(field, "Enter your email address."));
            return;
        }

        string trimmed = value.Trim();

        if (trimmed.Length > MaxEmailLength)
        {
            errors.Add(new FieldError(field, $"An email address cannot be longer than {MaxEmailLength} characters."));
            return;
        }

        // Deliberately loose: one @ with something either side and no whitespace. A
        // stricter pattern rejects addresses that are genuinely valid, and this one is
        // only used to look up an account.
        int at = trimmed.IndexOf('@');

        bool wellFormed = at > 0
            && at == trimmed.LastIndexOf('@')
            && at < trimmed.Length - 1
            && !trimmed.Any(char.IsWhiteSpace);

        if (!wellFormed)
        {
            errors.Add(new FieldError(field, "That does not look like an email address."));
        }
    }

    // So an address matches an account however it was typed.
    public static string NormaliseEmail(string email) => email.Trim().ToLowerInvariant();
}
