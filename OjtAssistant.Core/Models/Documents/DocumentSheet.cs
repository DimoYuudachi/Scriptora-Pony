namespace OjtAssistant.Core.Models.Documents;

/// <summary>
/// ワークシートの構造情報
/// </summary>
public sealed class DocumentSheet
{
    public required string Name { get; init; }

    public bool IsHidden { get; init; }

    public CellRange? UsedRange { get; init; }

    public IReadOnlyList<DocumentCell> Cells { get; init; }
        = Array.Empty<DocumentCell>();

    public IReadOnlyList<CellRange> MergedRanges { get; init; }
        = Array.Empty<CellRange>();
}
