namespace OjtAssistant.Core.Models.AI;

/// <summary>
/// AIからの応答情報
/// </summary>
public sealed class AiResponse
{
    public required string Content { get; init; }

    public string ModelName { get; init; } = "";

    public int? InputTokens { get; init; }

    public int? OutputTokens { get; init; }
}
