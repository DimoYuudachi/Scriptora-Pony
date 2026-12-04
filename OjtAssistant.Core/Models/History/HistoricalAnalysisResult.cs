using OjtAssistant.Core.Models.Memory;

namespace OjtAssistant.Core.Models.History;

/// <summary>
/// 過去事例の分析結果
/// </summary>
public sealed record HistoricalAnalysisResult
{
    public required MemoryScope Scope { get; init; }

    public required string TemplateId { get; init; }

    public int AnalyzedExampleCount { get; init; }

    public IReadOnlyList<HistoricalExample> Examples
    {
        get;
        init;
    } = Array.Empty<HistoricalExample>();

    public IReadOnlyList<HistoricalFieldStatistics>
        FieldStatistics
    {
        get;
        init;
    } = Array.Empty<HistoricalFieldStatistics>();

    public bool IsTruncated { get; init; }

    public DateTimeOffset AnalyzedAt { get; init; }
        = DateTimeOffset.UtcNow;
}
