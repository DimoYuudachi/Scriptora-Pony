namespace OjtAssistant.Core.Models.Memory;

/// <summary>
/// 復元されたメモリコンテキスト
/// </summary>
public sealed record MemoryContext
{
    public required MemoryScope Scope { get; init; }

    public required string TaskDescription { get; init; }

    public IReadOnlyList<MemoryEntry> Entries { get; init; }
        = Array.Empty<MemoryEntry>();

    public TaskCheckpoint? Checkpoint { get; init; }

    public required string Content { get; init; }

    public int CharacterCount => Content.Length;

    public bool IsTruncated { get; init; }

    public DateTimeOffset CreatedAt { get; init; }
        = DateTimeOffset.UtcNow;
}
