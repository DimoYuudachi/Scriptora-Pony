using OjtAssistant.Core.Models.Documents;

namespace OjtAssistant.Core.Models.Templates;

/// <summary>
/// テンプレートの入力項目
/// </summary>
public sealed class TemplateField
{
    public required string Id { get; init; }

    public required string Name { get; init; }

    public string Description { get; init; } = "";

    public required CellRange Range { get; init; }

    public FieldDataType DataType { get; init; }

    public bool AllowHistoricalDraft { get; init; }

    public bool UseMiddleDotBullets { get; init; }
    public bool OmitFinalPeriod { get; init; }

    public bool IsRequired { get; init; }

    public string Instructions { get; init; } = "";

    public double? MinValue { get; init; }

    public double? MaxValue { get; init; }

    public int? MaxLength { get; init; }
}

