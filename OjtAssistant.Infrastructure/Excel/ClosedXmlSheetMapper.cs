using ClosedXML.Excel;
using OjtAssistant.Core.Models.Documents;

namespace OjtAssistant.Infrastructure.Excel;

/// <summary>
/// ワークシートの構造情報を変換する
/// </summary>
internal sealed class ClosedXmlSheetMapper
{
    private readonly SpreadsheetReaderOptions _options;

    public ClosedXmlSheetMapper(
        SpreadsheetReaderOptions options)
    {
        _options = options;
    }

    public DocumentSheet Map(
        IXLWorksheet worksheet,
        long? remainingCells, IReadOnlyList<SheetDrawingText> drawings)
    {
        var usedOptions = XLCellsUsedOptions.Contents;

        if (_options.IncludeStyledEmptyCells)
        {
            usedOptions |= XLCellsUsedOptions.NormalFormats;
        }


        var cells = new List<DocumentCell>();

        // 使用済みセルのみを読み込む
        foreach (var cell in worksheet.CellsUsed(usedOptions))
        {
            if (cells.Count >= _options.MaxCellsPerSheet || cells.Count >= remainingCells)
            {
                throw new InvalidDataException(
                    $"読み込み可能なセル数を超えました: " +
                    $"{worksheet.Name}");
            }

            cells.Add(ClosedXmlCellMapper.Map(cell));
        }

        // 結合セルの範囲を取得する
        var mergedRanges = worksheet.MergedRanges
            .Select(range => MapRange(range.RangeAddress))
            .ToArray();

        return new DocumentSheet
        {
            Name = worksheet.Name,
            DrawingTexts = drawings,

            IsHidden =
                worksheet.Visibility != XLWorksheetVisibility.Visible,

            UsedRange = GetUsedRange(cells, mergedRanges),

            Cells = cells
                .OrderBy(cell => cell.Position.Row)
                .ThenBy(cell => cell.Position.Column)
                .ToArray(),

            MergedRanges = mergedRanges
        };
    }

    /// <summary>
    /// セル範囲を変換する
    /// </summary>
    private static CellRange MapRange(
        IXLRangeAddress address)
    {
        return new CellRange(
            new CellPosition(
                address.FirstAddress.RowNumber,
                address.FirstAddress.ColumnNumber),

            new CellPosition(
                address.LastAddress.RowNumber,
                address.LastAddress.ColumnNumber));
    }

    /// <summary>
    /// セルと結合範囲から使用範囲を算出する
    /// </summary>
    private static CellRange? GetUsedRange(
        IReadOnlyList<DocumentCell> cells,
        IReadOnlyList<CellRange> mergedRanges)
    {
        var positions = cells
            .Select(cell => cell.Position)
            .Concat(mergedRanges.Select(range => range.Start))
            .Concat(mergedRanges.Select(range => range.End))
            .ToArray();

        if (positions.Length == 0)
        {
            return null;
        }

        return new CellRange(
            new CellPosition(
                positions.Min(position => position.Row),
                positions.Min(position => position.Column)),

            new CellPosition(
                positions.Max(position => position.Row),
                positions.Max(position => position.Column)));
    }
}