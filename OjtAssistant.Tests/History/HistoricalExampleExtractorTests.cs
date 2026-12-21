using OjtAssistant.Application.Services.History;
using OjtAssistant.Core.Models.Documents;
using OjtAssistant.Core.Models.History;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Templates;
using Xunit;

namespace OjtAssistant.Tests.History;

public sealed class HistoricalExampleExtractorTests
{
    private readonly HistoricalExampleExtractor
        _extractor = new();

    private readonly MemoryScope _scope =
        new("user001", "workspace");

    private readonly DateOnly _targetDate =
        new(2026, 12, 1);

    private static DocumentCell CreateCell(
        int row,
        int column,
        string text)
    {
        return new DocumentCell
        {
            Position = new CellPosition(row, column),

            DisplayText = text
        };
    }

    private static TemplateDefinition CreateTemplate()
    {
        return new TemplateDefinition
        {
            Name = "テストテンプレート",

            DocumentType = "report",

            TargetSheetName = "Current",

            Sections = new[]
            {
                new TemplateSection
                {
                    Id = "section001",

                    Name = "業務報告",

                    Fields = new[]
                    {
                        new TemplateField
                        {
                            Id = "achievement",

                            Name = "成果",

                            Range = new CellRange(
                                new CellPosition(2, 3),
                                new CellPosition(2, 3))
                        },

                        new TemplateField
                        {
                            Id = "issue",

                            Name = "課題",

                            Range = new CellRange(
                                new CellPosition(2, 4),
                                new CellPosition(2, 4))
                        }
                    }
                }
            }
        };
    }

    private static DocumentSheet CreateSheet(
        string name = "History",
        bool isHidden = false)
    {
        return new DocumentSheet
        {
            Name = name,

            IsHidden = isHidden,

            Cells = new[]
            {
                CreateCell(1, 1, "対象外データ"),

                CreateCell(2, 3, "SQLを学習した。"),

                CreateCell(2, 4, "理解不足")
            }
        };
    }

    private HistoricalSheetSource CreateSource(
        string sheetName = "History")
    {
        return new HistoricalSheetSource
        {
            DocumentId = "document001",

            SheetName = sheetName,

            RecordDate = _targetDate.AddDays(-7)
        };
    }

    private HistoricalExtractionRequest CreateRequest()
    {
        return new HistoricalExtractionRequest
        {
            Scope = _scope,

            TemplateId = "template001",

            TargetDate = _targetDate,

            Template = CreateTemplate(),

            Document = new SpreadsheetDocument
            {
                FileName = "sample.xlsx",

                Sheets = new[]
                {
                    CreateSheet(),

                    CreateSheet("Current")
                }
            },

            Sources = new[]
            {
                CreateSource()
            }
        };
    }

    [Fact]
    public void Extract_ReturnsMappedFields()
    {
        var result = _extractor.Extract(
            CreateRequest());

        var example = Assert.Single(result);

        Assert.Equal(2, example.Fields.Count);

        Assert.Equal(
            "SQLを学習した。",
            example.Fields.Single(field =>
                field.FieldId == "achievement").Value);

        Assert.Equal(
            "理解不足",
            example.Fields.Single(field =>
                field.FieldId == "issue").Value);
    }

    [Fact]
    public void Extract_ExcludesUnmappedCells()
    {
        var result = _extractor.Extract(
            CreateRequest());

        Assert.DoesNotContain(
            result[0].Fields,
            field => field.Value.Contains(
                "対象外データ"));
    }

    [Fact]
    public void Extract_PreservesScope()
    {
        var result = _extractor.Extract(
            CreateRequest());

        Assert.Equal(_scope, result[0].Scope);
    }

    [Fact]
    public void Extract_PreservesTemplateId()
    {
        var result = _extractor.Extract(
            CreateRequest());

        Assert.Equal(
            "template001",
            result[0].TemplateId);
    }

    [Fact]
    public void Extract_GeneratesStableId()
    {
        var request = CreateRequest();

        var first = _extractor.Extract(request);

        var second = _extractor.Extract(request);

        Assert.Equal(first[0].Id, second[0].Id);
    }

    [Fact]
    public void Extract_GeneratesDifferentIdsForDifferentUsers()
    {
        var request = CreateRequest();

        var first = _extractor.Extract(request);

        var second = _extractor.Extract(
            request with
            {
                Scope = new MemoryScope(
                    "user002", "workspace")
            });

        Assert.NotEqual(first[0].Id, second[0].Id);
    }

    [Fact]
    public void Extract_FiltersTargetFields()
    {
        var request = CreateRequest() with
        {
            TargetFieldIds = new[]
            {
                "achievement"
            }
        };

        var result = _extractor.Extract(request);

        var field = Assert.Single(result[0].Fields);

        Assert.Equal("achievement", field.FieldId);
    }

    [Fact]
    public void Extract_RejectsUnknownField()
    {
        var request = CreateRequest() with
        {
            TargetFieldIds = new[]
            {
                "unknown"
            }
        };

        Assert.Throws<InvalidDataException>(
            () => _extractor.Extract(request));
    }

    [Fact]
    public void Extract_ExcludesCurrentSheet()
    {
        var request = CreateRequest() with
        {
            Sources = new[]
            {
                CreateSource("Current")
            }
        };

        Assert.Empty(_extractor.Extract(request));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(7)]
    public void Extract_ExcludesCurrentAndFutureDates(
        int days)
    {
        var request = CreateRequest() with
        {
            Sources = new[]
            {
                CreateSource() with
                {
                    RecordDate =
                        _targetDate.AddDays(days)
                }
            }
        };

        Assert.Empty(_extractor.Extract(request));
    }

    [Fact]
    public void Extract_IncludesLegacyRestrictedSources()
    {
        var request = CreateRequest() with
        {
            Sources = new[]
            {
                CreateSource() with
                {
                    Sensitivity =
                        MemorySensitivity.Restricted
                }
            }
        };

        Assert.Single(_extractor.Extract(request));
    }

    [Fact]
    public void Extract_ExcludesHiddenSheetsByDefault()
    {
        var request = CreateRequest();

        request = request with
        {
            Document = new SpreadsheetDocument
            {
                FileName = request.Document.FileName,

                Sheets = new[]
                {
                CreateSheet(isHidden: true)
            }
            }
        };

        Assert.Empty(_extractor.Extract(request));
    }

    [Fact]
    public void Extract_IncludesExplicitlyAllowedHiddenSheets()
    {
        var request = CreateRequest();

        request = request with
        {
            IncludeHiddenSheets = true,

            Document = new SpreadsheetDocument
            {
                FileName = request.Document.FileName,

                Sheets = new[]
                {
                CreateSheet(isHidden: true)
            }
            }
        };

        Assert.Single(_extractor.Extract(request));
    }

    [Fact]
    public void Extract_RejectsMissingSheet()
    {
        var request = CreateRequest() with
        {
            Sources = new[]
            {
                CreateSource("Missing")
            }
        };

        Assert.Throws<InvalidDataException>(
            () => _extractor.Extract(request));
    }

    [Fact]
    public void Extract_RejectsDuplicateSources()
    {
        var source = CreateSource();

        var request = CreateRequest() with
        {
            Sources = new[]
            {
                source, source
            }
        };

        Assert.Throws<InvalidDataException>(
            () => _extractor.Extract(request));
    }

    [Fact]
    public void Extract_RejectsExcessiveSourceCount()
    {
        var request = CreateRequest() with
        {
            MaximumSources = 1,

            Sources = new[]
            {
                CreateSource(),

                CreateSource("History2")
            }
        };

        Assert.Throws<InvalidDataException>(
            () => _extractor.Extract(request));
    }

    [Fact]
    public void Extract_RejectsExcessiveFieldLength()
    {
        var request = CreateRequest() with
        {
            MaximumFieldCharacters = 3
        };

        Assert.Throws<InvalidDataException>(
            () => _extractor.Extract(request));
    }

    [Fact]
    public void Extract_ReturnsEmptyWithoutSources()
    {
        var request = CreateRequest() with
        {
            Sources =
                Array.Empty<HistoricalSheetSource>()
        };

        Assert.Empty(_extractor.Extract(request));
    }

    [Fact]
    public void Extract_SupportsCancellation()
    {
        using var cts =
            new CancellationTokenSource();

        cts.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(
            () => _extractor.Extract(
                CreateRequest(),
                cts.Token));
    }

    [Fact]
    public void Extract_PreservesSensitivity()
    {
        var request = CreateRequest() with
        {
            Sources = new[]
            {
                CreateSource() with
                {
                    Sensitivity =
                        MemorySensitivity.Confidential
                }
            }
        };

        var result = _extractor.Extract(request);

        Assert.Equal(
            MemorySensitivity.Confidential,
            result[0].Sensitivity);
    }

    [Fact]
    public void Extract_CanBeAnalyzedByHistoricalAnalyzer()
    {
        var request = CreateRequest();

        var examples = _extractor.Extract(request);

        var analyzer = new HistoricalExampleAnalyzer();

        var result = analyzer.Analyze(
            new HistoricalAnalysisRequest
            {
                Scope = request.Scope,

                TemplateId = request.TemplateId,

                TargetDate = request.TargetDate,

                Examples = examples,

                Keywords = new[] { "SQL" }
            });

        Assert.Single(result.Examples);

        Assert.Equal(2, result.FieldStatistics.Count);

        Assert.Equal(1, result.AnalyzedExampleCount);
    }
}
