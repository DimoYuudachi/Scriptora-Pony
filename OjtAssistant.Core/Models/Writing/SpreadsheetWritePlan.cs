using OjtAssistant.Core.Models.Memory;

namespace OjtAssistant.Core.Models.Writing;

/// <summary>
/// 検証済みの書き込み計画
/// </summary>
public sealed record SpreadsheetWritePlan
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public required MemoryScope Scope { get; init; }

    public required string TemplateId { get; init; }

    public required Guid GenerationId { get; init; }

    public required string SourceFilePath { get; init; }

    public required string OutputFilePath { get; init; }

    public required string SourceFileHash { get; init; }

    public IReadOnlyList<CellWriteOperation> Operations
    {
        get;
        init;
    } = Array.Empty<CellWriteOperation>();

    public bool CopyWithoutChanges { get; init; }

    public bool AllowOverwriteExistingCells { get; init; }

    public DateTimeOffset CreatedAt { get; init; }
        = DateTimeOffset.UtcNow;
}
