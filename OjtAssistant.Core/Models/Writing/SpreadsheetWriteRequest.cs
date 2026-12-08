using OjtAssistant.Core.Models.Generation;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Templates;

namespace OjtAssistant.Core.Models.Writing;

/// <summary>
/// スプレッドシートへの書き込み要求
/// </summary>
public sealed record SpreadsheetWriteRequest
{
    public required MemoryScope Scope { get; init; }

    public required string TemplateId { get; init; }

    public required TemplateDefinition Template
    {
        get;
        init;
    }

    public required ContentGenerationResult Generation
    {
        get;
        init;
    }

    public required string SourceFilePath { get; init; }

    public required string OutputFilePath { get; init; }

    public IReadOnlyList<ApprovedFieldValue> ApprovedFields
    {
        get;
        init;
    } = Array.Empty<ApprovedFieldValue>();

    public bool AllowOverwriteExistingCells { get; init; }
    public bool TemplateTypedValues { get; init; }
}
