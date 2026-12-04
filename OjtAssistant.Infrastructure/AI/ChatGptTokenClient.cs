using System.IdentityModel.Tokens.Jwt;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace OjtAssistant.Infrastructure.AI;

/// <summary>
/// OAuthトークンの取得と検証を行う
/// </summary>
public sealed class ChatGptTokenClient
{
    private const string Issuer =
        "https://auth.openai.com";

    private const string TokenEndpoint =
        "https://auth.openai.com/api/accounts/oauth/token";

    private const string Resource =
        "https://api.openai.com/v1";

    private readonly HttpClient _client;

    private readonly ConfigurationManager<OpenIdConnectConfiguration>
        _configurationManager;

    public ChatGptTokenClient(HttpClient client)
    {
        _client = client
            ?? throw new ArgumentNullException(nameof(client));

        _configurationManager =
            new ConfigurationManager<OpenIdConnectConfiguration>(
                $"{Issuer}/.well-known/openid-configuration",
                new OpenIdConnectConfigurationRetriever(),
                new HttpDocumentRetriever(client)
                {
                    RequireHttps = true
                });
    }

    /// <summary>
    /// 認可コードをトークンに交換する
    /// </summary>
    public async Task<ChatGptTokens> ExchangeAsync(
        string clientId,
        string code,
        string redirectUri,
        ChatGptAuthorization authorization,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientId);
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentException.ThrowIfNullOrWhiteSpace(redirectUri);
        ArgumentNullException.ThrowIfNull(authorization);

        if (clientId == "dynamic_agent_client")
        {
            throw new InvalidDataException(
                "発行済みのクライアントIDが必要です。");
        }

        using var content = new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["client_id"] = clientId,
                ["code"] = code,
                ["redirect_uri"] = redirectUri,
                ["code_verifier"] = authorization.CodeVerifier,
                ["resource"] = Resource
            });

        using var response = await _client.PostAsync(
            TokenEndpoint,
            content,
            cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"トークン取得に失敗しました。" +
                $"HTTP {(int)response.StatusCode}");
        }

        var tokens = await response.Content
            .ReadFromJsonAsync<ChatGptTokens>(
                cancellationToken: cancellationToken)
            ?? throw new InvalidDataException(
                "トークンが取得できませんでした。");

        if (string.IsNullOrWhiteSpace(tokens.AccessToken) ||
            string.IsNullOrWhiteSpace(tokens.IdToken) ||
            string.IsNullOrWhiteSpace(tokens.Scope) ||
            tokens.ExpiresIn <= 0 ||
            !string.Equals(
                tokens.TokenType,
                "Bearer",
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "トークンの内容が正しくありません。");
        }

        var configuration = await _configurationManager
            .GetConfigurationAsync(cancellationToken);

        var parameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = Issuer,

            ValidateAudience = true,
            ValidAudience = clientId,

            ValidateLifetime = true,
            RequireExpirationTime = true,

            ValidateIssuerSigningKey = true,
            RequireSignedTokens = true,
            IssuerSigningKeys = configuration.SigningKeys,

            ClockSkew = TimeSpan.FromMinutes(1)
        };

        var handler = new JwtSecurityTokenHandler
        {
            MapInboundClaims = false
        };

        var principal = handler.ValidateToken(
            tokens.IdToken,
            parameters,
            out _);

        var nonce = principal.FindFirst("nonce")?.Value;

        if (!string.Equals(
                nonce,
                authorization.Nonce,
                StringComparison.Ordinal))
        {
            throw new SecurityTokenValidationException(
                "nonceが一致しません。");
        }

        var subject = principal.FindFirst("sub")?.Value;

        if (string.IsNullOrWhiteSpace(subject))
        {
            throw new SecurityTokenValidationException(
                "ユーザー識別子が存在しません。");
        }

        if (!tokens.CanUseChatGptPlan)
        {
            throw new UnauthorizedAccessException(
                "ChatGPTプランの利用が許可されていません。");
        }

        return tokens with
        {
            ClientId = clientId,
            Subject = subject,
            Email = principal.FindFirst("email")?.Value,
            ExpiresAt = DateTimeOffset.UtcNow
                .AddSeconds(tokens.ExpiresIn)
        };
    }

    private sealed record RefreshResponse(
        [property: JsonPropertyName("access_token")] string? AccessToken,
        [property: JsonPropertyName("refresh_token")] string? RefreshToken,
        [property: JsonPropertyName("id_token")] string? IdToken,
        [property: JsonPropertyName("token_type")] string? TokenType,
        [property: JsonPropertyName("expires_in")] int ExpiresIn,
        [property: JsonPropertyName("scope")] string? Scope);

    /// <summary>Renews the existing registration without opening a browser or requesting consent.</summary>
    public async Task<ChatGptTokens> RefreshAsync(ChatGptTokens current, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentException.ThrowIfNullOrWhiteSpace(current.RefreshToken);
        _ = ChatGptAuthorization.ResolveClientId(current.ClientId, null);
        using var content = new FormUrlEncodedContent(new Dictionary<string, string> {
            ["grant_type"] = "refresh_token", ["client_id"] = current.ClientId,
            ["refresh_token"] = current.RefreshToken, ["resource"] = Resource
        });
        using var response = await _client.PostAsync(TokenEndpoint, content, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var code = "oauth_error";
            try
            {
                using var error = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
                if (error.RootElement.TryGetProperty("error", out var value) && value.ValueKind == JsonValueKind.String)
                {
                    // Error codes only. Never propagate a response body that might contain credentials.
                    var candidate = value.GetString();
                    if (candidate is { Length: > 0 and <= 80 } && candidate.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
                        code = candidate;
                }
            }
            catch (JsonException) { }
            throw new ChatGptOAuthException(code, response.StatusCode);
        }
        var renewed = await response.Content.ReadFromJsonAsync<RefreshResponse>(cancellationToken: cancellationToken)
            ?? throw new InvalidDataException("ChatGPTの更新応答が空です。");
        if (string.IsNullOrWhiteSpace(renewed.AccessToken) || renewed.ExpiresIn <= 0 ||
            !string.Equals(renewed.TokenType, "Bearer", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("ChatGPTの更新応答が正しくありません。");
        if (!string.IsNullOrWhiteSpace(renewed.IdToken))
        {
            var configuration = await _configurationManager.GetConfigurationAsync(cancellationToken);
            var principal = new JwtSecurityTokenHandler { MapInboundClaims = false }.ValidateToken(renewed.IdToken,
                new TokenValidationParameters {
                    ValidateIssuer = true, ValidIssuer = Issuer, ValidateAudience = true, ValidAudience = current.ClientId,
                    ValidateLifetime = true, RequireExpirationTime = true, ValidateIssuerSigningKey = true,
                    RequireSignedTokens = true, IssuerSigningKeys = configuration.SigningKeys, ClockSkew = TimeSpan.FromMinutes(1)
                }, out _);
            if (!string.Equals(principal.FindFirst("sub")?.Value, current.Subject, StringComparison.Ordinal))
                throw new SecurityTokenValidationException("更新されたアカウントが一致しません。");
        }
        var tokens = current with {
            AccessToken = renewed.AccessToken, RefreshToken = string.IsNullOrWhiteSpace(renewed.RefreshToken) ? current.RefreshToken : renewed.RefreshToken,
            IdToken = string.IsNullOrWhiteSpace(renewed.IdToken) ? current.IdToken : renewed.IdToken,
            TokenType = renewed.TokenType!, Scope = renewed.Scope ?? current.Scope,
            ExpiresIn = renewed.ExpiresIn, ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(renewed.ExpiresIn)
        };
        if (!tokens.CanUseChatGptPlan) throw new ChatGptOAuthException("invalid_grant", System.Net.HttpStatusCode.Unauthorized);
        return tokens;
    }

    public async Task RevokeAsync(ChatGptTokens tokens, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(tokens.RefreshToken)) return;
        using var discovery = await _client.GetAsync($"{Issuer}/.well-known/openid-configuration", cancellationToken);
        discovery.EnsureSuccessStatusCode();
        using var document = await JsonDocument.ParseAsync(await discovery.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
        if (!document.RootElement.TryGetProperty("revocation_endpoint", out var endpoint) ||
            !Uri.TryCreate(endpoint.GetString(), UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.Host != "auth.openai.com")
            throw new InvalidDataException("セッション解除先を確認できません。");
        using var content = new FormUrlEncodedContent(new Dictionary<string, string> {
            ["token"] = tokens.RefreshToken, ["token_type_hint"] = "refresh_token", ["client_id"] = tokens.ClientId
        });
        using var response = await _client.PostAsync(uri, content, cancellationToken);
        response.EnsureSuccessStatusCode();
    }
}
