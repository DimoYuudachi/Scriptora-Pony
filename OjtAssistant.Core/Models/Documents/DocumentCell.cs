namespace OjtAssistant.Core.Models.Documents;

/// <summary>
/// セルの内容と構造情報
/// </summary>
public sealed class DocumentCell
{
    public required CellPosition Position { get; init; }

    public CellDataType DataType { get; init; }

    public string RawValue { get; init; } = "";

    public string DisplayText { get; init; } = "";

    public int? AnalysisTextOffset { get; init; }

    public string? Formula { get; init; }

    public CellStyle Style { get; init; } = new();

    public bool HasFormula =>
        !string.IsNullOrWhiteSpace(Formula);

    public bool IsEmpty =>
        DataType == CellDataType.Empty && !HasFormula;
}
