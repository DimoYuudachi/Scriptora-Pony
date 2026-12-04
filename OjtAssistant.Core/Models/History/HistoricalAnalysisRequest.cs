using OjtAssistant.Core.Models.Memory;

namespace OjtAssistant.Core.Models.History;

/// <summary>
/// 過去事例の分析要求
/// </summary>
public sealed record HistoricalAnalysisRequest
{
    public required MemoryScope Scope { get; init; }

    public required string TemplateId { get; init; }

    public required DateOnly TargetDate { get; init; }

    public IReadOnlyList<HistoricalExample> Examples
    {
        get;
        init;
    } = Array.Empty<HistoricalExample>();

    public IReadOnlyList<string> TargetFieldIds
    {
        get;
        init;
    } = Array.Empty<string>();

    public IReadOnlyList<string> Keywords
    {
        get;
        init;
    } = Array.Empty<string>();

    public int MaximumExamples { get; init; } = 10;

    public MemorySensitivity MaximumSensitivity
    {
        get;
        init;
    } = MemorySensitivity.Internal;

    public MemoryProcessingMode ProcessingMode
    {
        get;
        init;
    } = MemoryProcessingMode.Local;

    public bool AllowExternalProcessing { get; init; }
}
