using OjtAssistant.Core.Models.History;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Templates;

namespace OjtAssistant.Core.Models.Generation;

/// <summary>
/// コンテンツ生成要求
/// </summary>
public sealed record ContentGenerationRequest
{
    public required MemoryScope Scope { get; init; }

    public required string TemplateId { get; init; }

    public required TemplateDefinition Template
    {
        get;
        init;
    }

    public required DateOnly TargetDate { get; init; }

    public IReadOnlyList<GenerationFact> Facts
    {
        get;
        init;
    } = Array.Empty<GenerationFact>();

    public string? ReferenceNotes { get; init; }

    public HistoricalAnalysisResult? History
    {
        get;
        init;
    }

    public MemoryContext? Memory { get; init; }
    public string? ExpectedSourceHash { get; init; }
    public string? DocumentId { get; init; }
    public TemplateGenerationContext? TemplateContext { get; init; }

    public IReadOnlyList<string> TargetFieldIds
    {
        get;
        init;
    } = Array.Empty<string>();

    public string AdditionalInstructions { get; init; }
        = string.Empty;

    public string OutputLanguage { get; init; }
        = "ja-JP";

    public MemoryProcessingMode ProcessingMode
    {
        get;
        init;
    } = MemoryProcessingMode.Local;

    public MemorySensitivity MaximumSensitivity
    {
        get;
        init;
    } = MemorySensitivity.Public;

    public bool AllowExternalProcessing { get; init; }

    public int MaximumPromptCharacters { get; init; }
        = 60000;

    public int MaximumOutputTokens { get; init; }
        = 8192;
}
