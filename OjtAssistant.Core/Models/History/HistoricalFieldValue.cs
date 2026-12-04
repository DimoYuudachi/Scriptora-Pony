namespace OjtAssistant.Core.Models.History;

/// <summary>
/// 過去の文書に記載された項目の値
/// </summary>
public sealed record HistoricalFieldValue
{
    public required string FieldId { get; init; }

    public required string FieldName { get; init; }

    public required string Value { get; init; }
}
