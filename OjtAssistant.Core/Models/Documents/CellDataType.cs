namespace OjtAssistant.Core.Models.Documents;

/// <summary>
/// セルのデータ型
/// </summary>
public enum CellDataType
{
    Empty,
    Text,
    Number,
    Boolean,
    DateTime,
    TimeSpan,
    Error,
    Unknown
}
