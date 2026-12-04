using System.Text.Json.Serialization;

namespace OjtAssistant.Infrastructure.AI;

/// <summary>
/// ChatGPTのOAuthトークン
/// </summary>
public sealed record ChatGptTokens
{
    [JsonPropertyName("access_token")]
    public required string AccessToken { get; init; }

    [JsonPropertyName("refresh_token")]
    public string? RefreshToken { get; init; }

    [JsonPropertyName("id_token")]
    public required string IdToken { get; init; }

    [JsonPropertyName("token_type")]
    public required string TokenType { get; init; }

    [JsonPropertyName("expires_in")]
    public int ExpiresIn { get; init; }

    [JsonPropertyName("scope")]
    public required string Scope { get; init; }

    [JsonIgnore]
    public string ClientId { get; init; } = string.Empty;

    [JsonIgnore]
    public string Subject { get; init; } = string.Empty;

    [JsonIgnore]
    public string? Email { get; init; }

    [JsonIgnore]
    public DateTimeOffset ExpiresAt { get; init; }

    [JsonIgnore]
    public bool CanUseChatGptPlan =>
        Scope.Split(
            ' ',
            StringSplitOptions.RemoveEmptyEntries)
        .Contains(
            "chatgpt.tokens.use.direct",
            StringComparer.Ordinal);

    [JsonIgnore]
    public bool IsExpired =>
        DateTimeOffset.UtcNow >= ExpiresAt;
}