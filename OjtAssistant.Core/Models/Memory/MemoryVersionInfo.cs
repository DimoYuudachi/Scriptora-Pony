namespace OjtAssistant.Core.Models.Memory;

/// <summary>
/// 保存済みメモリのバージョン情報
/// </summary>
public sealed record MemoryVersionInfo
{
    public required MemoryScope Scope { get; init; }

    public long Version { get; init; }

    public DateTimeOffset SavedAt { get; init; }

    public int EntryCount { get; init; }

    public int CheckpointCount { get; init; }

    public string ChangeSummary { get; init; } = "";

    public long? RestoredFromVersion { get; init; }
}
