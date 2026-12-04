namespace OjtAssistant.Infrastructure.AI;

/// <summary>
/// AI接続設定
/// </summary>
public sealed class AiProviderOptions
{
    public required Uri Endpoint { get; init; }

    public required string ModelName { get; init; }

    public string? ApiKey { get; init; }

    public string MaxOutputTokensParameter { get; init; }
        = "max_tokens";
}
