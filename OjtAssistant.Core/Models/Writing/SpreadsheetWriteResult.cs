namespace OjtAssistant.Core.Models.Writing;

/// <summary>
/// スプレッドシートへの書き込み結果
/// </summary>
public sealed record SpreadsheetWriteResult
{
    public required Guid PlanId { get; init; }

    public required string OutputFilePath { get; init; }

    public int WrittenCellCount { get; init; }

    public DateTimeOffset CompletedAt { get; init; }
        = DateTimeOffset.UtcNow;
}
