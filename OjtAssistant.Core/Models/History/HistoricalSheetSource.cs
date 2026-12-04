using OjtAssistant.Core.Models.Memory;

namespace OjtAssistant.Core.Models.History;

/// <summary>
/// 過去事例のシート情報
/// </summary>
public sealed record HistoricalSheetSource
{
    public required string DocumentId { get; init; }

    public required string SheetName { get; init; }

    public required DateOnly RecordDate { get; init; }

    public MemorySensitivity Sensitivity { get; init; }
        = MemorySensitivity.Internal;
}
