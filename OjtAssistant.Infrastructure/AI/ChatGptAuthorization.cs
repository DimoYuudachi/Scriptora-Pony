using System.Security.Cryptography;
using System.Text;

namespace OjtAssistant.Infrastructure.AI;

/// <summary>
/// ChatGPTのOAuth認可要求を生成する
/// </summary>
public sealed class ChatGptAuthorization
{
    public string State { get; } = CreateRandomValue();

    public string Nonce { get; } = CreateRandomValue();

    public string CodeVerifier { get; } = CreateRandomValue();

    public string CodeChallenge => Base64Url(
        SHA256.HashData(
            Encoding.UTF8.GetBytes(CodeVerifier)));

    public Uri CreateAuthorizationUri(
        string hostId,
        string redirectUri,
        string? clientId = null,
        string? idTokenHint = null,
        string? loginHint = null)
    {
        var parameters = new Dictionary<string, string>
        {
            ["client_id"] = string.IsNullOrWhiteSpace(clientId) ? "dynamic_agent_client" : clientId,

            ["ext_agent_host_id"] = hostId,

            ["response_type"] = "code",

            ["redirect_uri"] = redirectUri,

            ["scope"] =
                "openid profile email offline_access " +
                "resource.invoke chatgpt.tokens.use.direct",

            ["resource"] = "https://api.openai.com/v1",

            ["state"] = State,

            ["nonce"] = Nonce,

            ["code_challenge_method"] = "S256",

            ["code_challenge"] = CodeChallenge
        };

        if (string.IsNullOrWhiteSpace(clientId))
            parameters["agent_name_hint"] = ChatGptApplication.ProductName;
        else
        {
            if (!string.IsNullOrWhiteSpace(idTokenHint)) parameters["id_token_hint"] = idTokenHint;
            if (!string.IsNullOrWhiteSpace(loginHint)) parameters["login_hint"] = loginHint;
        }

        var query = string.Join(
            "&",
            parameters.Select(parameter =>
                $"{Uri.EscapeDataString(parameter.Key)}=" +
                Uri.EscapeDataString(parameter.Value)));

        return new Uri(
            "https://auth.openai.com/api/accounts/authorize?"
            + query);
    }

    public static string ResolveClientId(string? selectedClientId, string? callbackClientId)
    {
        if (!string.IsNullOrWhiteSpace(selectedClientId) && !string.IsNullOrWhiteSpace(callbackClientId) &&
            !string.Equals(selectedClientId, callbackClientId, StringComparison.Ordinal))
            throw new InvalidDataException("認証先のクライアントIDが一致しません。");
        var issued = string.IsNullOrWhiteSpace(callbackClientId) ? selectedClientId : callbackClientId;
        if (string.IsNullOrWhiteSpace(issued) || issued == "dynamic_agent_client")
            throw new InvalidDataException("発行済みのクライアントIDが必要です。");
        return issued;
    }

    private static string CreateRandomValue()
    {
        return Base64Url(
            RandomNumberGenerator.GetBytes(32));
    }

    private static string Base64Url(byte[] bytes)
    {
        return Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }
}
