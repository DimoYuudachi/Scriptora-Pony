namespace OjtAssistant.Core.Models.Memory;

/// <summary>
/// メモリ文書の出力要求
/// </summary>
public sealed class MemoryExportRequest
{
    public required MemorySnapshot Snapshot
    {
        get;
        init;
    }

    public MemoryDocumentFormat Format { get; init; }
        = MemoryDocumentFormat.Markdown;

    public MemorySensitivity MaximumSensitivity
    {
        get;
        init;
    } = MemorySensitivity.Public;

    public bool IncludeCheckpoints { get; init; }

    public bool AllowExport { get; init; }
}
