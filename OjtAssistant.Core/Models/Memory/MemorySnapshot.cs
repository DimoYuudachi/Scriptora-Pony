namespace OjtAssistant.Core.Models.Memory;

/// <summary>
/// メモリ全体のスナップショット
/// </summary>
public sealed record MemorySnapshot
{
    public const int LegacySchemaVersion = 2;
    public const int CurrentSchemaVersion = 3;

    public int SchemaVersion { get; init; }
        = CurrentSchemaVersion;

    public required MemoryScope Scope { get; init; }

    public long Version { get; init; }

    public DateTimeOffset UpdatedAt { get; init; }
        = DateTimeOffset.UtcNow;

    public IReadOnlyList<MemoryEntry> Entries
    {
        get;
        init;
    } = Array.Empty<MemoryEntry>();

    public IReadOnlyList<TaskCheckpoint> Checkpoints
    {
        get;
        init;
    } = Array.Empty<TaskCheckpoint>();

    public IReadOnlyList<MemoryAnalysisRecord> Analyses { get; init; } = Array.Empty<MemoryAnalysisRecord>();
    public IReadOnlyDictionary<string, string> DocumentAliases { get; init; } = new Dictionary<string, string>();
    public IReadOnlyDictionary<string, string> SourceObservations { get; init; } = new Dictionary<string, string>();

    public IReadOnlyDictionary<string, string> AnalyzedSourceObservations { get; init; } = new Dictionary<string, string>();

    /// <summary>
    /// 初期状態のスナップショットを生成する
    /// </summary>
    public static MemorySnapshot CreateEmpty(
        MemoryScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);

        return new MemorySnapshot
        {
            Scope = scope,
            Version = 0
        };
    }
}
