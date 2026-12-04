using OjtAssistant.Application.Services.Generation;
using OjtAssistant.Core.Models.Documents;
using OjtAssistant.Infrastructure.Excel;
using Xunit;

namespace OjtAssistant.Tests.Excel;

public sealed class OjtWorkbookIntegrationTests
{
    [Fact]
    public void WeeklyCandidatesFollowPersonalReportsAndAdaptToNewEntries()
    {
        var document = new ClosedXmlSpreadsheetReader().Read(Path.Combine(
            AppContext.BaseDirectory, "TestData", "OjtSample.xlsx"));
        var reference = document.Sheets.Single(s => s.Name == "OJT_261123");
        var target = "OJT_261130";
        var template = WeeklyReportLearner.Learn(document, target);
        Assert.Equal(21, template.ReferenceSheetNames.Count);
        Assert.Equal("OJT_260701", template.ReferenceSheetNames.First());
        Assert.Equal("OJT_261123", template.ReferenceSheetNames.Last());
        var earlier = WeeklyReportLearner.Learn(document, "OJT_261123");
        Assert.Equal(20, earlier.ReferenceSheetNames.Count);
        Assert.DoesNotContain(target, earlier.ReferenceSheetNames);
        var positions = template.GetAllFields().Select(f => f.Range.Start).ToArray();
        Assert.Contains(new CellPosition(18, 6), positions);
        Assert.Contains(new CellPosition(18, 7), positions);
        Assert.DoesNotContain(positions, p => p.Row >= 34 || p.Row == 29 || p.Column == 5);
        Assert.DoesNotContain(new CellPosition(28, 6), positions);

        var changed = new DocumentCell { Position = new CellPosition(34, 7), DisplayText = "調査を完了",
            DataType = CellDataType.Text };
        var updated = new DocumentSheet { Name = reference.Name,
            Cells = reference.Cells.Where(c => c.Position != changed.Position).Append(changed).ToArray() };
        var nextDocument = new SpreadsheetDocument { FileName = document.FileName,
            Sheets = document.Sheets.Select(s => s == reference ? updated : s).ToArray() };
        var learned = WeeklyReportLearner.Learn(nextDocument, target);
        Assert.Contains(learned.GetAllFields(), f => f.Range.Start == changed.Position);
    }

    [Fact]
    public void Read_RealOjtWorkbook()
    {
        string filePath = Path.Combine(
            AppContext.BaseDirectory,
            "TestData",
            "OjtSample.xlsx");

        Assert.True(
            File.Exists(filePath),
            "テスト用ファイルが見つかりません。");

        var reader = new ClosedXmlSpreadsheetReader();

        var document = reader.Read(filePath);

        Assert.NotEmpty(document.Sheets);

        Assert.Contains(
            document.Sheets,
            sheet => sheet.Cells.Count > 0);

        Assert.Contains(
            document.Sheets,
            sheet => sheet.MergedRanges.Count > 0);

        Assert.Contains(
            document.Sheets.SelectMany(sheet => sheet.Cells),
            cell => cell.HasFormula);
    }
}


