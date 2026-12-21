using ClosedXML.Excel;
using OjtAssistant.Core.Models.Documents;
using OjtAssistant.Infrastructure.Excel;
using Xunit;

namespace OjtAssistant.Tests.Excel;

public sealed class ClosedXmlSpreadsheetReaderTests
    : IDisposable
{
    private readonly string _filePath;

    public ClosedXmlSpreadsheetReaderTests()
    {
        _filePath = Path.Combine(
            Path.GetTempPath(),
            $"{Guid.NewGuid():N}.xlsx");

        CreateTestWorkbook();
    }

    /// <summary>
    /// テスト用Excelファイルを作成する
    /// </summary>
    private void CreateTestWorkbook()
    {
        using var workbook = new XLWorkbook();

        var sheet = workbook.Worksheets.Add("Test");

        sheet.Cell("A1").Value = "業務報告書";
        sheet.Cell("A1").Style.Font.Bold = true;

        sheet.Range("A1:C1").Merge();

        sheet.Cell("A3").Value = "習得度";

        sheet.Cell("B3").Value = 0.85;
        sheet.Cell("B3").Style.NumberFormat.Format = "0%";

        sheet.Cell("C3").Style.Fill.BackgroundColor =
            XLColor.Yellow;

        sheet.Cell("C3").Style.Border.BottomBorder =
            XLBorderStyleValues.Thin;

        sheet.Cell("B4").FormulaA1 = "B3*100";

        var hiddenSheet =
            workbook.Worksheets.Add("Hidden");

        hiddenSheet.Cell("A1").Value = "Hidden data";

        hiddenSheet.Visibility =
            XLWorksheetVisibility.Hidden;

        workbook.SaveAs(_filePath);
    }

    [Fact]
    public void Read_LoadsAllSheets()
    {
        var reader = new ClosedXmlSpreadsheetReader();

        var document = reader.Read(_filePath);

        Assert.Equal(2, document.Sheets.Count);
    }

    [Theory]
    [InlineData(99_999, 499_999)]
    [InlineData(100_000, 500_000)]
    [InlineData(100_001, 500_001)]
    [InlineData(100_001, 500_005)]
    public void Read_PreservesCellsAroundFormerSheetAndWorkbookLimits(int rows, int total)
    {
        int[] sizes = [rows, 100_000, 100_000, 100_000, total - rows - 300_000];
        if (total == 500_005) sizes = Enumerable.Repeat(rows, 5).ToArray();
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");
        try
        {
            using (var workbook = new XLWorkbook())
            {
                for (int i = 0; i < sizes.Length; i++)
                    workbook.Worksheets.Add($"Sheet{i + 1}").Cell("A1").InsertData(Enumerable.Range(1, sizes[i]));
                workbook.SaveAs(path);
            }

            var workbookContent = new ClosedXmlSpreadsheetReader().Read(path);
            Assert.Equal(total, workbookContent.Sheets.Sum(sheet => sheet.Cells.Count));
            Assert.All(workbookContent.Sheets, (sheet, index) =>
            {
                Assert.Equal(sizes[index], sheet.Cells.Count);
                Assert.Equal(new CellPosition(sizes[index], 1), sheet.Cells[^1].Position);
                Assert.Equal(sizes[index].ToString(), sheet.Cells[^1].RawValue);
            });
            foreach (string selected in new[] { "Sheet1", "Sheet3" })
            {
                var (_, history) = new OjtAssistant.Application.Services.Templates.SpreadsheetContextBuilder(new())
                    .SelectSheets(new() { Document = workbookContent, TargetSheetName = "Sheet2", ReferenceSheetNames = [selected] });
                Assert.Equal(selected, Assert.Single(history).Name);
                Assert.Equal(sizes[selected == "Sheet1" ? 0 : 2], history.Single().Cells.Count);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Read_LoadsCellValue()
    {
        var reader = new ClosedXmlSpreadsheetReader();

        var document = reader.Read(_filePath);

        var cell = document.Sheets[0].Cells
            .Single(x => x.Position == new CellPosition(1, 1));

        Assert.Equal("業務報告書", cell.RawValue);
        Assert.Equal(CellDataType.Text, cell.DataType);
        Assert.True(cell.Style.IsBold);
    }

    [Fact]
    public void Read_PreservesPercentageFormat()
    {
        var reader = new ClosedXmlSpreadsheetReader();

        var document = reader.Read(_filePath);

        var cell = document.Sheets[0].Cells
            .Single(x => x.Position == new CellPosition(3, 2));

        Assert.Equal("0.85", cell.RawValue);
        Assert.Equal("85%", cell.DisplayText);
        Assert.Equal(CellDataType.Number, cell.DataType);
    }

    [Fact]
    public void Read_IncludesStyledEmptyCells()
    {
        var reader = new ClosedXmlSpreadsheetReader();

        var document = reader.Read(_filePath);

        var cell = document.Sheets[0].Cells
            .Single(x => x.Position == new CellPosition(3, 3));

        Assert.True(cell.IsEmpty);
        Assert.True(cell.Style.HasBorder);
        Assert.Equal("#FFFF00", cell.Style.BackgroundColor);
    }

    [Fact]
    public void Read_PreservesMergedRanges()
    {
        var reader = new ClosedXmlSpreadsheetReader();

        var document = reader.Read(_filePath);

        var range = Assert.Single(
            document.Sheets[0].MergedRanges);

        Assert.Equal(new CellPosition(1, 1), range.Start);
        Assert.Equal(new CellPosition(1, 3), range.End);
    }

    [Fact]
    public void Read_PreservesFormula()
    {
        var reader = new ClosedXmlSpreadsheetReader();

        var document = reader.Read(_filePath);

        var cell = document.Sheets[0].Cells
            .Single(x => x.Position == new CellPosition(4, 2));

        Assert.True(cell.HasFormula);
        Assert.Equal("B3*100", cell.Formula);
    }

    [Fact]
    public void Read_CanExcludeHiddenSheets()
    {
        var reader = new ClosedXmlSpreadsheetReader(
            new SpreadsheetReaderOptions
            {
                IncludeHiddenSheets = false
            });

        var document = reader.Read(_filePath);

        Assert.Single(document.Sheets);
        Assert.False(document.Sheets[0].IsHidden);
    }

    [Fact]
    public void Read_RejectsCellLimitExceeded()
    {
        var reader = new ClosedXmlSpreadsheetReader(
            new SpreadsheetReaderOptions
            {
                MaxCellsPerSheet = 1
            });

        Assert.Throws<InvalidDataException>(
            () => reader.Read(_filePath));
    }

    public void Dispose()
    {
        if (File.Exists(_filePath))
        {
            File.Delete(_filePath);
        }
    }
}
