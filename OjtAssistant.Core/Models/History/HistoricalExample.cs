using OjtAssistant.Core.Models.Memory;

namespace OjtAssistant.Core.Models.History;

/// <summary>
/// 過去の記載事例
/// </summary>
public sealed record HistoricalExample
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public required MemoryScope Scope { get; init; }

    public required string TemplateId { get; init; }

    public required string DocumentId { get; init; }

    public required DateOnly RecordDate { get; init; }

    public MemorySensitivity Sensitivity { get; init; }
        = MemorySensitivity.Internal;

    public IReadOnlyList<HistoricalFieldValue> Fields
    {
        get;
        init;
    } = Array.Empty<HistoricalFieldValue>();
}
