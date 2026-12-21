namespace OjtAssistant.Core.Models.Documents;

/// <summary>
/// ワークシートの構造情報
/// </summary>
public sealed class DocumentSheet
{
    public required string Name { get; init; }

    public IReadOnlyList<SheetDrawingText> DrawingTexts { get; init; } = [];

    public bool IsHidden { get; init; }

    public CellRange? UsedRange { get; init; }

    public IReadOnlyList<DocumentCell> Cells { get; init; }
        = Array.Empty<DocumentCell>();

    public IReadOnlyList<CellRange> MergedRanges { get; init; }
        = Array.Empty<CellRange>();
}

public sealed record SheetDrawingText(uint ShapeId, string Name, string Text)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? AnalysisTextOffset { get; init; }
}
