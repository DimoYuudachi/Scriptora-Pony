namespace OjtAssistant.Core.Models.AI;

/// <summary>
/// AIへのリクエスト情報
/// </summary>
public sealed class AiRequest
{
    public required IReadOnlyList<AiMessage> Messages
    {
        get;
        init;
    }

    public bool RequireJson { get; init; }

    public double? Temperature { get; init; }

    public int? MaxOutputTokens { get; init; }
}
