namespace OjtAssistant.Core.Models.Documents;

/// <summary>
/// セル範囲
/// </summary>
public sealed record CellRange
{
    public CellPosition Start { get; }

    public CellPosition End { get; }

    public CellRange(CellPosition start, CellPosition end)
    {
        ArgumentNullException.ThrowIfNull(start);
        ArgumentNullException.ThrowIfNull(end);

        if (start.Row > end.Row ||
            start.Column > end.Column)
        {
            throw new ArgumentException(
                "セル範囲が正しくありません。");
        }

        Start = start;
        End = end;
    }

    public bool Contains(CellPosition position)
    {
        return position.Row >= Start.Row &&
               position.Row <= End.Row &&
               position.Column >= Start.Column &&
               position.Column <= End.Column;
    }

    public bool Overlaps(CellRange other) =>
        Start.Row <= other.End.Row && other.Start.Row <= End.Row &&
        Start.Column <= other.End.Column && other.Start.Column <= End.Column;
}
