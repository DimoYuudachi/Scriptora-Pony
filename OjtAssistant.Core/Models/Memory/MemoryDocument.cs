namespace OjtAssistant.Core.Models.Memory;

/// <summary>
/// 出力されたメモリ文書
/// </summary>
public sealed record MemoryDocument
{
    public required string Content { get; init; }

    public required string FileExtension { get; init; }

    public required string MediaType { get; init; }

    public MemoryDocumentFormat Format { get; init; }
}
