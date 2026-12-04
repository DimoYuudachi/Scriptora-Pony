namespace OjtAssistant.Infrastructure.Excel;

/// <summary>
/// Excel読み込み設定
/// </summary>
public sealed class SpreadsheetReaderOptions
{
    public bool IncludeHiddenSheets { get; init; } = true;

    public bool IncludeStyledEmptyCells { get; init; } = true;

    public int MaxCellsPerSheet { get; init; } = 100_000;

    public int MaxTotalCells { get; init; } = 500_000;
}
