using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using SmartX.Api.Services;
using SmartX.Core.Contracts;

namespace SmartX.Api.Security;

// What Firebase sends back when the credentials are good.
public sealed record FirebaseSignInResult(
    [property: JsonPropertyName("localId")] string? LocalId,
    [property: JsonPropertyName("email")] string? Email,
    [property: JsonPropertyName("displayName")] string? DisplayName,
    [property: JsonPropertyName("idToken")] string? IdToken);

// Checks operator credentials against Firebase Authentication instead of against anything
// stored here. The gateway keeps no passwords and no password hashes: what the operator
// typed is forwarded to Google's identity endpoint over HTTPS, and all the gateway keeps
// afterwards is the session it issues itself.
public sealed class FirebaseAuthenticator
{
    public const string HttpClientName = "Firebase";

    private const string SignInUrl =
        "https://identitytoolkit.googleapis.com/v1/accounts:signInWithPassword?key=";

    private readonly IHttpClientFactory _clients;
    private readonly GatewayOptions _options;
    private readonly ILogger<FirebaseAuthenticator> _logger;

    public FirebaseAuthenticator(
        IHttpClientFactory clients,
        GatewayOptions options,
        ILogger<FirebaseAuthenticator> logger)
    {
        _clients = clients;
        _options = options;
        _logger = logger;
    }

    public bool IsConfigured => _options.Firebase.IsConfigured;

    public async Task<OperatorProfileDto?> SignInAsync(
        string email,
        string password,
        CancellationToken cancellationToken = default)
    {
        if (!IsConfigured)
        {
            // Without a project nobody can sign in at all, which is worth saying once per
            // attempt rather than looking like a wrong password.
            _logger.LogError("Firebase is not configured, so no operator can sign in.");
            return null;
        }

        HttpClient client = _clients.CreateClient(HttpClientName);

        try
        {
            HttpResponseMessage response = await client
                .PostAsJsonAsync(
                    SignInUrl + _options.Firebase.ApiKey,
                    new { email, password, returnSecureToken = true },
                    cancellationToken)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                string reason = await ReadReasonAsync(response, cancellationToken).ConfigureAwait(false);

                // Firebase does not say which half was wrong for INVALID_LOGIN_CREDENTIALS,
                // and neither does the console.
                _logger.LogWarning("Firebase refused a sign-in: {Reason}.", reason);
                return null;
            }

            FirebaseSignInResult? result = await response.Content
                .ReadFromJsonAsync<FirebaseSignInResult>(cancellationToken)
                .ConfigureAwait(false);

            return ToProfile(result);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            _logger.LogError(ex, "Could not reach Firebase to verify a sign-in.");
            return null;
        }
    }

    // A signed-in operator is identified by the address Firebase holds, not the one typed,
    // so the console shows what the directory actually has.
    public static OperatorProfileDto? ToProfile(FirebaseSignInResult? result)
    {
        if (result is null || string.IsNullOrWhiteSpace(result.Email))
        {
            return null;
        }

        string display = string.IsNullOrWhiteSpace(result.DisplayName)
            ? NameFromAddress(result.Email)
            : result.DisplayName;

        return new OperatorProfileDto(result.Email, display);
    }

    // Firebase accounts do not have to carry a display name, and "operator@smartx.local"
    // in the header reads worse than "Operator".
    private static string NameFromAddress(string email)
    {
        string local = email.Split('@')[0];

        if (local.Length == 0)
        {
            return email;
        }

        string spaced = local.Replace('.', ' ').Replace('_', ' ').Replace('-', ' ');

        return string.Join(' ', spaced
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(word => char.ToUpperInvariant(word[0]) + word[1..]));
    }

    private static async Task<string> ReadReasonAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        try
        {
            using JsonDocument document = await JsonDocument
                .ParseAsync(
                    await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false),
                    cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            return document.RootElement.TryGetProperty("error", out JsonElement error)
                && error.TryGetProperty("message", out JsonElement message)
                ? message.GetString() ?? "unknown"
                : response.StatusCode.ToString();
        }
        catch (JsonException)
        {
            return response.StatusCode.ToString();
        }
    }
}
