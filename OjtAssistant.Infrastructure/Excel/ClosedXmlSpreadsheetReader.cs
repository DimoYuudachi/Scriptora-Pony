using ClosedXML.Excel;
using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.Documents;

namespace OjtAssistant.Infrastructure.Excel;

/// <summary>
/// ClosedXMLを使用したExcel文書読み込み処理
/// </summary>
public sealed class ClosedXmlSpreadsheetReader
    : ISpreadsheetReader
{
    private readonly SpreadsheetReaderOptions _options;

    private readonly ClosedXmlSheetMapper _sheetMapper;

    public ClosedXmlSpreadsheetReader(
        SpreadsheetReaderOptions? options = null)
    {
        _options = options ?? new SpreadsheetReaderOptions();

        ArgumentOutOfRangeException.ThrowIfLessThan(
            _options.MaxCellsPerSheet, 1);

        ArgumentOutOfRangeException.ThrowIfLessThan(
            _options.MaxTotalCells, 1);

        _sheetMapper = new ClosedXmlSheetMapper(_options);
    }

    public SpreadsheetDocument Read(string filePath)
    {
        ValidateFile(filePath);

        using var workbook = new XLWorkbook(filePath);

        var sheets = new List<DocumentSheet>();

        int remainingCells = _options.MaxTotalCells;

        foreach (var worksheet in workbook.Worksheets)
        {
            if (!_options.IncludeHiddenSheets &&
                worksheet.Visibility !=
                    XLWorksheetVisibility.Visible)
            {
                continue;
            }

            var sheet = _sheetMapper.Map(
                worksheet,
                remainingCells);

            sheets.Add(sheet);

            remainingCells -= sheet.Cells.Count;
        }

        return new SpreadsheetDocument
        {
            FileName = Path.GetFileName(filePath),

            Sheets = sheets.ToArray()
        };
    }

    /// <summary>
    /// 入力ファイルを検証する
    /// </summary>
    private static void ValidateFile(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        if (!File.Exists(filePath))
        {
            throw new FileNotFoundException(
                "Excelファイルが見つかりません。",
                filePath);
        }

        if (!string.Equals(
            Path.GetExtension(filePath),
            ".xlsx",
            StringComparison.OrdinalIgnoreCase))
        {
            throw new NotSupportedException(
                "対応していないファイル形式です。");
        }
    }
}