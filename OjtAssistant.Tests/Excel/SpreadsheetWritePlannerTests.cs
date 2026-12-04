using OjtAssistant.Application.Services.Writing;
using OjtAssistant.Core.Models.Documents;
using OjtAssistant.Core.Models.Generation;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Templates;
using OjtAssistant.Core.Models.Writing;
using Xunit;

namespace OjtAssistant.Tests.Excel;

public sealed class SpreadsheetWritePlannerTests
    : IDisposable
{
    private readonly SpreadsheetWritePlanner
        _planner = new();

    private readonly MemoryScope _scope =
        new("user001", "workspace");

    private readonly string _directory;

    private readonly string _sourcePath;

    private readonly string _outputPath;

    public SpreadsheetWritePlannerTests()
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

        File.WriteAllText(
            _sourcePath, "test-source");
    }

    private SpreadsheetWriteRequest CreateRequest()
    {
        return new SpreadsheetWriteRequest
        {
            Scope = _scope,

            TemplateId = "template001",

            SourceFilePath = _sourcePath,

            OutputFilePath = _outputPath,

            Template = new TemplateDefinition
            {
                Name = "テスト",

                DocumentType = "report",

                TargetSheetName = "Report",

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
                            }
                        }
                    }
                }
            },

            Generation = new ContentGenerationResult
            {
                Scope = _scope,

                TemplateId = "template001",

                TargetDate = new DateOnly(
                    2026, 12, 1),

                Fields = new[]
                {
                    new GeneratedFieldValue
                    {
                        FieldId = "achievement",

                        Value = "SQLを学習した。"
                    }
                }
            },

            ApprovedFields = new[]
            {
                new ApprovedFieldValue
                {
                    FieldId = "achievement",

                    Position = new CellPosition(2, 3),

                    Value = "SQLを学習した。"
                }
            }
        };
    }

    [Fact]
    public async Task CreateAsync_ReturnsWritePlan()
    {
        var plan = await _planner.CreateAsync(
            CreateRequest());

        var operation = Assert.Single(plan.Operations);

        Assert.Equal("Report", operation.SheetName);

        Assert.Equal(2, operation.Position.Row);

        Assert.Equal(3, operation.Position.Column);

        Assert.Equal(64, plan.SourceFileHash.Length);
    }

    [Fact]
    public async Task CreateAsync_AllowsEditedContent()
    {
        var request = CreateRequest();

        request = request with
        {
            ApprovedFields = new[]
            {
                request.ApprovedFields[0] with
                {
                    Value = "SQLの基礎を学習した。"
                }
            }
        };

        var plan = await _planner.CreateAsync(request);

        Assert.Equal(
            "SQLの基礎を学習した。",
            plan.Operations[0].Value);
    }

    [Fact]
    public async Task CreateAsync_RejectsDifferentScope()
    {
        var request = CreateRequest() with
        {
            Scope = new MemoryScope(
                "user002", "workspace")
        };

        await Assert.ThrowsAsync<
            UnauthorizedAccessException>(
                () => _planner.CreateAsync(request));
    }

    [Fact]
    public async Task CreateAsync_RejectsDifferentTemplate()
    {
        var request = CreateRequest() with
        {
            TemplateId = "other"
        };

        await Assert.ThrowsAsync<InvalidDataException>(
            () => _planner.CreateAsync(request));
    }

    [Fact]
    public async Task CreateAsync_RejectsUnknownField()
    {
        var request = CreateRequest();

        request = request with
        {
            ApprovedFields = new[]
            {
                request.ApprovedFields[0] with
                {
                    FieldId = "unknown"
                }
            }
        };

        await Assert.ThrowsAsync<InvalidDataException>(
            () => _planner.CreateAsync(request));
    }

    [Fact]
    public async Task CreateAsync_RejectsOutOfRangeCell()
    {
        var request = CreateRequest();

        request = request with
        {
            ApprovedFields = new[]
            {
                request.ApprovedFields[0] with
                {
                    Position = new CellPosition(99, 99)
                }
            }
        };

        await Assert.ThrowsAsync<InvalidDataException>(
            () => _planner.CreateAsync(request));
    }

    [Fact]
    public async Task CreateAsync_RejectsDuplicateFields()
    {
        var request = CreateRequest();

        request = request with
        {
            ApprovedFields = new[]
            {
                request.ApprovedFields[0],
                request.ApprovedFields[0]
            }
        };

        await Assert.ThrowsAsync<InvalidDataException>(
            () => _planner.CreateAsync(request));
    }

    [Fact]
    public async Task CreateAsync_RejectsSourceOverwrite()
    {
        var request = CreateRequest() with
        {
            OutputFilePath = _sourcePath
        };

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _planner.CreateAsync(request));
    }

    [Fact]
    public async Task CreateAsync_RejectsExistingOutput()
    {
        File.WriteAllText(_outputPath, "existing");

        await Assert.ThrowsAsync<IOException>(
            () => _planner.CreateAsync(CreateRequest()));
    }

    [Fact]
    public async Task CreateAsync_RejectsEmptyApproval()
    {
        var request = CreateRequest() with
        {
            ApprovedFields =
                Array.Empty<ApprovedFieldValue>()
        };

        await Assert.ThrowsAsync<InvalidDataException>(
            () => _planner.CreateAsync(request));
    }

    [Fact]
    public async Task CreateAsync_RejectsExcessiveLength()
    {
        var request = CreateRequest();

        request = request with
        {
            ApprovedFields = new[]
            {
                request.ApprovedFields[0] with
                {
                    Value = new string('A', 32768)
                }
            }
        };

        await Assert.ThrowsAsync<InvalidDataException>(
            () => _planner.CreateAsync(request));
    }

    [Fact]
    public async Task CreateAsync_SupportsCancellation()
    {
        using var cts = new CancellationTokenSource();

        cts.Cancel();

        await Assert.ThrowsAnyAsync<
            OperationCanceledException>(
                () => _planner.CreateAsync(
                    CreateRequest(),
                    cts.Token));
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
