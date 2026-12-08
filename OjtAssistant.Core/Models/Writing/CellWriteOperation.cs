using OjtAssistant.Core.Models.Documents;

namespace OjtAssistant.Core.Models.Writing;

/// <summary>
/// セル単位の書き込み操作
/// </summary>
public sealed record CellWriteOperation
{
    public required string FieldId { get; init; }

    public required string SheetName { get; init; }

    public required CellPosition Position { get; init; }

    public required string Value { get; init; }
    public OjtAssistant.Core.Models.Templates.FieldDataType? DataType { get; init; }
}
