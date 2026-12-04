namespace OjtAssistant.Core.Models.Memory;

/// <summary>
/// AIが抽出した長期記憶の候補
/// </summary>
public sealed record MemoryCandidate
{
    public required MemoryCandidateKind Kind { get; init; }

    public required string Title { get; init; }

    public required string Content { get; init; }

    public required string Evidence { get; init; }

    public double Confidence { get; init; }

    public bool IsExplicitlyStated { get; init; }
}
