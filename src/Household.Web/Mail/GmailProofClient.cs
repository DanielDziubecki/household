using System.Net.Http.Headers;
using System.Text.Json;

namespace Household.Web.Mail;

public enum GmailProofFailure
{
    GoogleUnavailable,
    AccessLost,
    CredentialUnreadable,
}

/// <summary>Holds only the kind of failure, never Google's answer.</summary>
public sealed class GmailProofException(GmailProofFailure failure) : Exception(failure.ToString())
{
    public GmailProofFailure Failure { get; } = failure;
}

/// <summary>The proof's calls to Google. A timeout surfaces as <see cref="OperationCanceledException"/>.</summary>
public sealed class GmailProofClient(IHttpClientFactory clients, GmailProofSettings settings)
{
    public const string Name = "GmailProof";
    /// <summary>What a trace shows instead of the request address, which can hold a message ID.</summary>
    public static readonly HttpRequestOptionsKey<string> TracedUrl = new("Household.TracedUrl");

    private const string TokenUrl = "https://oauth2.googleapis.com/token";
    private const string UserInfoUrl = "https://openidconnect.googleapis.com/v1/userinfo";
    private const string MessagesUrl = "https://gmail.googleapis.com/gmail/v1/users/me/messages";
    private const int BatchSize = 10;
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    private GmailProofOptions Options => settings.Enabled ?? throw new InvalidOperationException("The Gmail proof is not configured.");

    public Task<TokenReply> ExchangeAsync(string code, string verifier, string redirect, CancellationToken cancellationToken) =>
        PostTokenAsync(new()
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["code_verifier"] = verifier,
            ["redirect_uri"] = redirect,
        }, cancellationToken);

    public async Task<string> RefreshAsync(string refreshToken, CancellationToken cancellationToken) =>
        (await PostTokenAsync(new() { ["grant_type"] = "refresh_token", ["refresh_token"] = refreshToken }, cancellationToken)).AccessToken
            ?? throw new GmailProofException(GmailProofFailure.GoogleUnavailable);

    public async Task<bool> IsProofMailboxAsync(string accessToken, CancellationToken cancellationToken)
    {
        var user = await GetAsync<UserReply>(UserInfoUrl, UserInfoUrl, accessToken, cancellationToken);
        return user.EmailVerified && string.Equals(user.Email, Options.Mailbox, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Reads a small batch and returns only how many messages Google gave back.</summary>
    public async Task<int> CountReadableMessagesAsync(string accessToken, CancellationToken cancellationToken)
    {
        var list = await GetAsync<ListReply>($"{MessagesUrl}?maxResults={BatchSize}&fields=messages/id", MessagesUrl, accessToken, cancellationToken);
        var count = 0;
        foreach (var message in list.Messages ?? [])
        {
            // Without `fields`, the minimal format still has a snippet of the text.
            await GetAsync<MessageReply>($"{MessagesUrl}/{Uri.EscapeDataString(message.Id)}?format=minimal&fields=id", $"{MessagesUrl}/{{id}}",
                accessToken, cancellationToken);
            count++;
        }
        return count;
    }

    private async Task<TokenReply> PostTokenAsync(Dictionary<string, string> fields, CancellationToken cancellationToken)
    {
        fields["client_id"] = Options.ClientId;
        fields["client_secret"] = Options.ClientSecret;
        using var request = new HttpRequestMessage(HttpMethod.Post, TokenUrl) { Content = new FormUrlEncodedContent(fields) };
        return await SendAsync<TokenReply>(request, TokenUrl, cancellationToken);
    }

    private async Task<T> GetAsync<T>(string url, string tracedUrl, string accessToken, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return await SendAsync<T>(request, tracedUrl, cancellationToken);
    }

    private async Task<T> SendAsync<T>(HttpRequestMessage request, string tracedUrl, CancellationToken cancellationToken)
    {
        request.Options.Set(TracedUrl, tracedUrl);
        try
        {
            using var client = clients.CreateClient(Name);
            using var response = await client.SendAsync(request, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return JsonSerializer.Deserialize<T>(body, Json) ?? throw new JsonException();
            }
            // Google's only answer that means the saved consent is gone. Everything else can pass or be configured away.
            throw new GmailProofException(tracedUrl == TokenUrl && JsonSerializer.Deserialize<ErrorReply>(body, Json)?.Error == "invalid_grant"
                ? GmailProofFailure.AccessLost : GmailProofFailure.GoogleUnavailable);
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException)
        {
            throw new GmailProofException(GmailProofFailure.GoogleUnavailable);
        }
    }

    public sealed class TokenReply
    {
        public string? AccessToken { get; init; }
        public string? RefreshToken { get; init; }
        public string? Scope { get; init; }
    }

    private sealed record ErrorReply(string? Error);
    private sealed record UserReply(string? Email, bool EmailVerified);
    private sealed record ListReply(IReadOnlyList<MessageReply>? Messages);
    private sealed record MessageReply([property: System.Text.Json.Serialization.JsonRequired] string Id);
}
