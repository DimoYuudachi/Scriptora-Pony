namespace OjtAssistant.Core.Models.History;

/// <summary>
/// 過去事例における項目別の統計情報
/// </summary>
public sealed record HistoricalFieldStatistics
{
    public required string FieldId { get; init; }

    public required string FieldName { get; init; }

    public int TotalExampleCount { get; init; }

    public int FilledExampleCount { get; init; }

    public double AverageLength { get; init; }

    public int MinimumLength { get; init; }

    public int MaximumLength { get; init; }

    public double FillRate =>
        TotalExampleCount == 0
            ? 0
            : (double)FilledExampleCount
                / TotalExampleCount;
}
