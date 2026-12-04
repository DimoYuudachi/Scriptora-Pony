namespace OjtAssistant.Core.Models.Documents;

/// <summary>
/// セルの位置情報
/// </summary>
public sealed record CellPosition
{
    public int Row { get; }

    public int Column { get; }

    public CellPosition(int row, int column)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(row, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(column, 1);

        Row = row;
        Column = column;
    }
}
