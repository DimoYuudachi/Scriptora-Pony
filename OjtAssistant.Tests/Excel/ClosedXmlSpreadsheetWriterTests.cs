using X = DocumentFormat.OpenXml.Spreadsheet;
﻿using System.Security.Cryptography;
using ClosedXML.Excel;
using OjtAssistant.Core.Models.Documents;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Writing;
using OjtAssistant.Infrastructure.Excel;
using Xunit;

namespace OjtAssistant.Tests.Excel;

public sealed class ClosedXmlSpreadsheetWriterTests
    : IDisposable
{
    private readonly ClosedXmlSpreadsheetWriter
        _writer = new();

    private readonly string _directory;

    private readonly string _sourcePath;

    private readonly string _outputPath;

    public ClosedXmlSpreadsheetWriterTests()
    {
        _directory = Path.Combine(
            Path.GetTempPath(),
            "OjtAssistantTests",
            Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(_directory);

        _sourcePath = Path.Combine(
            _directory, "source.xlsx");

        _outputPath = Path.Combine(
            _directory, "output.xlsx");

        CreateWorkbook();
    }

    private void CreateWorkbook()
    {
        using var workbook = new XLWorkbook();

        var sheet = workbook.AddWorksheet("Report");

        sheet.Cell("A1").Value = "業務報告";

        sheet.Cell("A2").FormulaA1 = "1+1";

        sheet.Cell("A3").Value = "既存データ";

        sheet.Cell("B2").Style.Font.Bold = true;

        sheet.Range("C2:D2").Merge();

        var hidden = workbook.AddWorksheet("Hidden");

        hidden.Visibility =
            XLWorksheetVisibility.Hidden;

        var protectedSheet =
            workbook.AddWorksheet("Protected");

        protectedSheet.Protect();

        workbook.SaveAs(_sourcePath);
    }

    private SpreadsheetWritePlan CreatePlan(
        int row = 2,
        int column = 2,
        string value = "SQLを学習した。",
        string sheetName = "Report")
    {
        return new SpreadsheetWritePlan
        {
            Scope = new MemoryScope(
                "user001", "workspace"),

            TemplateId = "template001",

            GenerationId = Guid.NewGuid(),

            SourceFilePath = _sourcePath,

            OutputFilePath = _outputPath,

            SourceFileHash = Convert.ToHexString(
                SHA256.HashData(
                    File.ReadAllBytes(_sourcePath))),

            Operations = new[]
            {
                new CellWriteOperation
                {
                    FieldId = "achievement",

                    SheetName = sheetName,

                    Position = new CellPosition(
                        row, column),

                    Value = value
                }
            }
        };
    }

    [Fact]
    public async Task WriteAsync_DoesNotMaterializeAnImplicitColumnWidth()
    {
        using (var package = DocumentFormat.OpenXml.Packaging.SpreadsheetDocument.Open(_sourcePath, true))
        {
            var sheet = package.WorkbookPart!.WorksheetParts.First(part =>
                part.Worksheet.Descendants<X.Cell>().Any(cell => cell.CellReference == "A2"));
            var format = sheet.Worksheet.GetFirstChild<X.SheetFormatProperties>()!;
            format.BaseColumnWidth = 8;
            format.DefaultColumnWidth = null;
            sheet.Worksheet.RemoveAllChildren<X.Columns>();
            sheet.Worksheet.AddChild(new X.Columns(
                new X.Column { Min = 2, Max = 2, Width = 25, CustomWidth = true }));
        }

        await _writer.WriteAsync(CreatePlan());
        using var saved = DocumentFormat.OpenXml.Packaging.SpreadsheetDocument.Open(_outputPath, false);
        var report = saved.WorkbookPart!.WorksheetParts.Single(part =>
            part.Worksheet.Descendants<X.Cell>().Any(cell => cell.CellReference == "A2"));
        Assert.Null(report.Worksheet.GetFirstChild<X.SheetFormatProperties>()!.DefaultColumnWidth);
        Assert.DoesNotContain(report.Worksheet.Descendants<X.Column>(),
            column => column.Min?.Value == 1 && column.Width is not null);
    }

    [Fact]
    public async Task WriteAsync_CreatesOutputFile()
    {
        var result = await _writer.WriteAsync(
            CreatePlan());

        Assert.True(File.Exists(_outputPath));

        Assert.Equal(1, result.WrittenCellCount);

        using var workbook =
            new XLWorkbook(_outputPath);

        Assert.Equal(
            "SQLを学習した。",
            workbook.Worksheet("Report")
                .Cell("B2")
                .GetString());
    }

    [Theory]
    [InlineData(9_999)]
    [InlineData(10_000)]
    [InlineData(10_001)]
    public async Task WriteAsync_PublishesAllOperationsAroundFormerLimit(int count)
    {
        var before = SHA256.HashData(await File.ReadAllBytesAsync(_sourcePath));
        var plan = CreatePlan() with
        {
            Operations = Enumerable.Range(4, count).Select(row => new CellWriteOperation
            {
                FieldId = $"field-{row}", Position = new(row, 2), SheetName = "Report", Value = $"Value {row}"
            }).ToArray()
        };
        var result = await _writer.WriteAsync(plan);
        Assert.Equal(count, result.WrittenCellCount);
        using var written = new XLWorkbook(result.OutputFilePath);
        var report = written.Worksheet("Report");
        Assert.Equal(count, report.Column(2).CellsUsed().Count());
        Assert.Equal($"Value {count + 3}", report.Cell(count + 3, 2).GetString());
        Assert.Equal("1+1", report.Cell("A2").FormulaA1);
        Assert.Equal(before, SHA256.HashData(await File.ReadAllBytesAsync(_sourcePath)));
    }

    [Fact]
    public async Task WriteAsync_PreservesOriginalFile()
    {
        var before = File.ReadAllBytes(_sourcePath);

        await _writer.WriteAsync(CreatePlan());

        var after = File.ReadAllBytes(_sourcePath);

        Assert.Equal(before, after);
    }

    [Fact]
    public async Task WriteAsync_PreservesCellStyle()
    {
        await _writer.WriteAsync(CreatePlan());

        using var workbook =
            new XLWorkbook(_outputPath);

        Assert.True(
            workbook.Worksheet("Report")
                .Cell("B2")
                .Style.Font.Bold);
    }

    [Fact]
    public async Task WriteAsync_PreservesExistingFormula()
    {
        await _writer.WriteAsync(CreatePlan());

        using var workbook =
            new XLWorkbook(_outputPath);

        Assert.Equal(
            "1+1",
            workbook.Worksheet("Report")
                .Cell("A2")
                .FormulaA1);
    }

    [Fact]
    public async Task WriteAsync_RejectsFormulaOverwrite()
    {
        var plan = CreatePlan(2, 1) with
        {
            AllowOverwriteExistingCells = true
        };

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _writer.WriteAsync(plan));

        Assert.False(File.Exists(_outputPath));
    }

    [Fact]
    public async Task WriteAsync_RejectsExistingCell()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _writer.WriteAsync(
                CreatePlan(3, 1)));

        Assert.False(File.Exists(_outputPath));
    }

    [Fact]
    public async Task WriteAsync_AllowsExplicitOverwrite()
    {
        var plan = CreatePlan(3, 1) with
        {
            AllowOverwriteExistingCells = true
        };

        await _writer.WriteAsync(plan);

        using var workbook =
            new XLWorkbook(_outputPath);

        Assert.Equal(
            "SQLを学習した。",
            workbook.Worksheet("Report")
                .Cell("A3")
                .GetString());
    }

    [Fact]
    public async Task WriteAsync_AllowsMergedAnchor()
    {
        await _writer.WriteAsync(
            CreatePlan(2, 3));

        using var workbook =
            new XLWorkbook(_outputPath);

        var sheet = workbook.Worksheet("Report");

        Assert.Equal(
            "SQLを学習した。",
            sheet.Cell("C2").GetString());

        Assert.Single(sheet.MergedRanges);
    }

    [Fact]
    public async Task WriteAsync_RejectsMergedNonAnchor()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _writer.WriteAsync(
                CreatePlan(2, 4)));

        Assert.False(File.Exists(_outputPath));
    }

    [Theory]
    [InlineData("=1+1")]
    [InlineData("+1+1")]
    [InlineData("-1+1")]
    [InlineData("@SUM(A1:A2)")]
    public async Task WriteAsync_StoresFormulaLikeTextAsText(
        string value)
    {
        await _writer.WriteAsync(
            CreatePlan(value: value));

        using var workbook =
            new XLWorkbook(_outputPath);

        var cell = workbook.Worksheet("Report")
            .Cell("B2");

        Assert.False(cell.HasFormula);

        Assert.Equal(XLDataType.Text, cell.DataType);

        Assert.Equal(value, cell.GetString());
    }

    [Fact]
    public async Task WriteAsync_RejectsHiddenSheet()
    {
        await Assert.ThrowsAsync<
            UnauthorizedAccessException>(
                () => _writer.WriteAsync(
                    CreatePlan(sheetName: "Hidden")));
    }

    [Fact]
    public async Task WriteAsync_RejectsProtectedSheet()
    {
        await Assert.ThrowsAsync<
            UnauthorizedAccessException>(
                () => _writer.WriteAsync(
                    CreatePlan(sheetName: "Protected")));
    }

    [Fact]
    public async Task WriteAsync_RejectsMissingSheet()
    {
        await Assert.ThrowsAsync<InvalidDataException>(
            () => _writer.WriteAsync(
                CreatePlan(sheetName: "Missing")));
    }

    [Fact]
    public async Task WriteAsync_RejectsModifiedSource()
    {
        var plan = CreatePlan();

        using (var workbook =
               new XLWorkbook(_sourcePath))
        {
            workbook.Worksheet("Report")
                .Cell("A10").Value = "変更";

            workbook.Save();
        }

        await Assert.ThrowsAsync<InvalidDataException>(
            () => _writer.WriteAsync(plan));

        Assert.False(File.Exists(_outputPath));
    }

    [Fact]
    public async Task WriteAsync_RejectsExistingOutput()
    {
        File.WriteAllText(
            _outputPath,
            "existing");

        await Assert.ThrowsAsync<IOException>(
            () => _writer.WriteAsync(CreatePlan()));

        Assert.Equal(
            "existing",
            File.ReadAllText(_outputPath));
    }

    [Fact]
    public async Task WriteAsync_RejectsSourceOverwrite()
    {
        var plan = CreatePlan() with
        {
            OutputFilePath = _sourcePath
        };

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _writer.WriteAsync(plan));
    }

    [Fact]
    public async Task WriteAsync_RejectsDuplicatePositions()
    {
        var plan = CreatePlan();

        plan = plan with
        {
            Operations = new[]
            {
                plan.Operations[0],
                plan.Operations[0]
            }
        };

        await Assert.ThrowsAsync<InvalidDataException>(
            () => _writer.WriteAsync(plan));
    }

    [Fact]
    public async Task WriteAsync_RejectsWholePlanOnInvalidCell()
    {
        var plan = CreatePlan();

        plan = plan with
        {
            Operations = new[]
            {
                plan.Operations[0],

                plan.Operations[0] with
                {
                    FieldId = "invalid",

                    Position = new CellPosition(2, 1)
                }
            }
        };

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _writer.WriteAsync(plan));

        Assert.False(File.Exists(_outputPath));

        Assert.Single(
            Directory.GetFiles(_directory));
    }

    [Fact]
    public async Task WriteAsync_SupportsCancellation()
    {
        using var cts =
            new CancellationTokenSource();

        cts.Cancel();

        await Assert.ThrowsAnyAsync<
            OperationCanceledException>(
                () => _writer.WriteAsync(
                    CreatePlan(),
                    cts.Token));

        Assert.False(File.Exists(_outputPath));
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(
                _directory,
                recursive: true);
        }
    }
}
