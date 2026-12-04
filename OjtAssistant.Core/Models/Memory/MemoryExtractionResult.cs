namespace OjtAssistant.Core.Models.Memory;

/// <summary>
/// 長期記憶の抽出結果
/// </summary>
public sealed record MemoryExtractionResult
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public required MemoryScope Scope { get; init; }

    public required Guid SourceDraftId { get; init; }

    public IReadOnlyList<MemoryCandidate> Candidates
    {
        get;
        init;
    } = Array.Empty<MemoryCandidate>();

    public DateTimeOffset CreatedAt { get; init; }
        = DateTimeOffset.UtcNow;
}
