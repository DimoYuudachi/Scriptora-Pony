using System.Net;

namespace OjtAssistant.Infrastructure.AI;

public sealed class ChatGptOAuthException(string code, HttpStatusCode status)
    : HttpRequestException($"ChatGPT認証に失敗しました。HTTP {(int)status} ({code})", null, status)
{
    public string ErrorCode { get; } = code;
    public bool RequiresSignIn => ErrorCode is "invalid_grant" or "invalid_refresh_token" or "token_expired"
        or "refresh_token_expired" or "refresh_token_invalidated" or "refresh_token_reused";
}
