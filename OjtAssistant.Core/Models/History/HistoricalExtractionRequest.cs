using OjtAssistant.Core.Models.Documents;
using OjtAssistant.Core.Models.Templates;
using OjtAssistant.Core.Models.Memory;

namespace OjtAssistant.Core.Models.History;

/// <summary>
/// 過去事例の抽出要求
/// </summary>
public sealed record HistoricalExtractionRequest
{
    public required MemoryScope Scope { get; init; }

    public required string TemplateId { get; init; }

    public required SpreadsheetDocument Document
    {
        get;
        init;
    }

    public required TemplateDefinition Template
    {
        get;
        init;
    }

    public required DateOnly TargetDate { get; init; }

    public IReadOnlyList<HistoricalSheetSource> Sources
    {
        get;
        init;
    } = Array.Empty<HistoricalSheetSource>();

    public IReadOnlyList<string> TargetFieldIds
    {
        get;
        init;
    } = Array.Empty<string>();

    public bool IncludeHiddenSheets { get; init; }

    public bool IncludeFormulaValues { get; init; }

    public int MaximumSources { get; init; } = 100;

    public int MaximumFieldCharacters { get; init; }
        = 10000;
}
