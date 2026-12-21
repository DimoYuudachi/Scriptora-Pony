using System.Net;

namespace OjtAssistant.Infrastructure.AI;

/// <summary>
/// AI通信処理に関する例外
/// </summary>
public sealed class AiProviderException : Exception
{
    public string? UsageLimitCode { get; internal init; }

    public HttpStatusCode? StatusCode { get; }

    public AiProviderException(
        string message,
        HttpStatusCode? statusCode = null,
        Exception? innerException = null)
        : base(message, innerException)
    {
        StatusCode = statusCode;
    }
}