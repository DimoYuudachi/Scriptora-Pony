using ClosedXML.Excel;
using OjtAssistant.Application.Services.Workflow;
using OjtAssistant.Application.Services.Writing;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Writing;
using OjtAssistant.Infrastructure.Excel;
using Xunit;
using OjtAssistant.Application.Services.Memory;
using OjtAssistant.Tests.Memory;

namespace OjtAssistant.Tests.Workflow;

public sealed class DocumentWorkflowServiceTests
    : IDisposable
{
    private readonly string _directory;

    private readonly string _sourcePath;

    private readonly string _outputPath;

    private readonly WorkflowTestFactory.StubContentGenerator
        _generator = new();

    private readonly WorkflowTestFactory.StubSpreadsheetWriter
        _writer = new();

    private readonly DocumentWorkflowService _service;

    public DocumentWorkflowServiceTests()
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

        WorkflowTestFactory.CreateWorkbook(
            _sourcePath);

        _service = new DocumentWorkflowService(
            _generator,
            new SpreadsheetWritePlanner(),
            _writer);
    }

    [Fact]
    public async Task GenerateDraftAsync_ReturnsDraft()
    {
        var request =
            WorkflowTestFactory.CreateRequest();

        var draft = await _service.GenerateDraftAsync(
            _sourcePath,
            request);

        Assert.Equal(request.Scope, draft.Scope);

        Assert.Equal(
            request.TemplateId,
            draft.TemplateId);

        Assert.Equal(64, draft.SourceFileHash.Length);

        Assert.Single(draft.Generation.Fields);

        Assert.Equal(1, _generator.CallCount);
    }

    [Fact]
    public async Task GenerateDraftAsync_DoesNotWriteFile()
    {
        await _service.GenerateDraftAsync(
            _sourcePath,
            WorkflowTestFactory.CreateRequest());

        Assert.Equal(0, _writer.CallCount);

        Assert.False(File.Exists(_outputPath));
    }

    [Fact]
    public async Task GenerateDraftAsync_PreservesSource()
    {
        var before = File.ReadAllBytes(_sourcePath);

        await _service.GenerateDraftAsync(
            _sourcePath,
            WorkflowTestFactory.CreateRequest());

        Assert.Equal(
            before,
            File.ReadAllBytes(_sourcePath));
    }

    [Fact]
    public async Task GenerateDraftAsync_RejectsMissingFile()
    {
        await Assert.ThrowsAsync<FileNotFoundException>(
            () => _service.GenerateDraftAsync(
                Path.Combine(_directory, "missing.xlsx"),
                WorkflowTestFactory.CreateRequest()));

        Assert.Equal(0, _generator.CallCount);
    }

    [Fact]
    public async Task GenerateDraftAsync_RejectsUnsupportedFormat()
    {
        await Assert.ThrowsAsync<NotSupportedException>(
            () => _service.GenerateDraftAsync(
                Path.Combine(_directory, "sample.txt"),
                WorkflowTestFactory.CreateRequest()));

        Assert.Equal(0, _generator.CallCount);
    }

    [Fact]
    public async Task GenerateDraftAsync_RejectsDifferentScope()
    {
        _generator.Handler = request =>
            WorkflowTestFactory.CreateGeneration(request)
            with
            {
                Scope = new MemoryScope(
                    "other-user",
                    "workspace")
            };

        await Assert.ThrowsAsync<
            UnauthorizedAccessException>(
                () => _service.GenerateDraftAsync(
                    _sourcePath,
                    WorkflowTestFactory.CreateRequest()));
    }

    [Fact]
    public async Task GenerateDraftAsync_RejectsDifferentTemplate()
    {
        _generator.Handler = request =>
            WorkflowTestFactory.CreateGeneration(request)
            with
            {
                TemplateId = "other-template"
            };

        await Assert.ThrowsAsync<InvalidDataException>(
            () => _service.GenerateDraftAsync(
                _sourcePath,
                WorkflowTestFactory.CreateRequest()));
    }

    [Fact]
    public async Task GenerateDraftAsync_RejectsDifferentDate()
    {
        _generator.Handler = request =>
            WorkflowTestFactory.CreateGeneration(request)
            with
            {
                TargetDate =
                    request.TargetDate.AddDays(7)
            };

        await Assert.ThrowsAsync<InvalidDataException>(
            () => _service.GenerateDraftAsync(
                _sourcePath,
                WorkflowTestFactory.CreateRequest()));
    }

    [Fact]
    public async Task GenerateDraftAsync_RejectsModifiedSource()
    {
        _generator.Handler = request =>
        {
            File.AppendAllText(
                _sourcePath, "modified");

            return WorkflowTestFactory
                .CreateGeneration(request);
        };

        await Assert.ThrowsAsync<InvalidDataException>(
            () => _service.GenerateDraftAsync(
                _sourcePath,
                WorkflowTestFactory.CreateRequest()));
    }

    [Fact]
    public async Task GenerateDraftAsync_SupportsCancellation()
    {
        using var cts =
            new CancellationTokenSource();

        cts.Cancel();

        await Assert.ThrowsAnyAsync<
            OperationCanceledException>(
                () => _service.GenerateDraftAsync(
                    _sourcePath,
                    WorkflowTestFactory.CreateRequest(),
                    cts.Token));

        Assert.Equal(0, _generator.CallCount);
    }

    [Fact]
    public async Task ExportAsync_CallsWriter()
    {
        var draft = await _service.GenerateDraftAsync(
            _sourcePath,
            WorkflowTestFactory.CreateRequest());

        var request =
            WorkflowTestFactory.CreateExportRequest(
                draft,
                _outputPath);

        var result = await _service.ExportAsync(request);

        Assert.Equal(1, _writer.CallCount);

        Assert.Equal(1, result.WrittenCellCount);

        Assert.NotNull(_writer.LastPlan);
    }

    [Fact]
    public async Task ExportAsync_UsesApprovedContent()
    {
        var draft = await _service.GenerateDraftAsync(
            _sourcePath,
            WorkflowTestFactory.CreateRequest());

        await _service.ExportAsync(
            WorkflowTestFactory.CreateExportRequest(
                draft,
                _outputPath));

        var plan = Assert.IsType<SpreadsheetWritePlan>(
            _writer.LastPlan);

        var operation = Assert.Single(plan.Operations);

        Assert.Equal(
            "SQLの基礎を学習した。",
            operation.Value);
    }

    [Fact]
    public async Task ExportAsync_DoesNotCallAiAgain()
    {
        var draft = await _service.GenerateDraftAsync(
            _sourcePath,
            WorkflowTestFactory.CreateRequest());

        await _service.ExportAsync(
            WorkflowTestFactory.CreateExportRequest(
                draft,
                _outputPath));

        Assert.Equal(1, _generator.CallCount);
    }

    [Fact]
    public async Task ExportAsync_RejectsDifferentUser()
    {
        var draft = await _service.GenerateDraftAsync(
            _sourcePath,
            WorkflowTestFactory.CreateRequest());

        var request =
            WorkflowTestFactory.CreateExportRequest(
                draft,
                _outputPath)
            with
            {
                Scope = new MemoryScope(
                    "other-user",
                    "workspace")
            };

        await Assert.ThrowsAsync<
            UnauthorizedAccessException>(
                () => _service.ExportAsync(request));

        Assert.Equal(0, _writer.CallCount);
    }

    [Fact]
    public async Task ExportAsync_RejectsEmptyApproval()
    {
        var draft = await _service.GenerateDraftAsync(
            _sourcePath,
            WorkflowTestFactory.CreateRequest());

        var request =
            WorkflowTestFactory.CreateExportRequest(
                draft,
                _outputPath)
            with
            {
                ApprovedFields =
                    Array.Empty<ApprovedFieldValue>()
            };

        await Assert.ThrowsAsync<InvalidDataException>(
            () => _service.ExportAsync(request));

        Assert.Equal(0, _writer.CallCount);
    }

    [Fact]
    public async Task ExportAsync_RejectsModifiedSource()
    {
        var draft = await _service.GenerateDraftAsync(
            _sourcePath,
            WorkflowTestFactory.CreateRequest());

        File.AppendAllText(
            _sourcePath, "modified");

        await Assert.ThrowsAsync<InvalidDataException>(
            () => _service.ExportAsync(
                WorkflowTestFactory.CreateExportRequest(
                    draft,
                    _outputPath)));

        Assert.Equal(0, _writer.CallCount);
    }

    [Fact]
    public async Task ExportAsync_RejectsSourceOverwrite()
    {
        var draft = await _service.GenerateDraftAsync(
            _sourcePath,
            WorkflowTestFactory.CreateRequest());

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _service.ExportAsync(
                WorkflowTestFactory.CreateExportRequest(
                    draft,
                    _sourcePath)));

        Assert.Equal(0, _writer.CallCount);
    }

    [Fact]
    public async Task ExportAsync_SupportsCancellation()
    {
        var draft = await _service.GenerateDraftAsync(
            _sourcePath,
            WorkflowTestFactory.CreateRequest());

        using var cts =
            new CancellationTokenSource();

        cts.Cancel();

        await Assert.ThrowsAnyAsync<
            OperationCanceledException>(
                () => _service.ExportAsync(
                    WorkflowTestFactory.CreateExportRequest(
                        draft,
                        _outputPath),
                    cts.Token));

        Assert.Equal(0, _writer.CallCount);
    }

    [Fact]
    public async Task Workflow_CreatesRealExcelFile()
    {
        var service = new DocumentWorkflowService(
            _generator,
            new SpreadsheetWritePlanner(),
            new ClosedXmlSpreadsheetWriter());

        var before = File.ReadAllBytes(_sourcePath);

        var draft = await service.GenerateDraftAsync(
            _sourcePath,
            WorkflowTestFactory.CreateRequest());

        var result = await service.ExportAsync(
            WorkflowTestFactory.CreateExportRequest(
                draft,
                _outputPath));

        Assert.True(File.Exists(_outputPath));

        Assert.Equal(1, result.WrittenCellCount);

        using var workbook =
            new XLWorkbook(_outputPath);

        var sheet = workbook.Worksheet("Report");

        Assert.Equal(
            "SQLの基礎を学習した。",
            sheet.Cell("B2").GetString());

        Assert.True(
            sheet.Cell("B2").Style.Font.Bold);

        Assert.Equal(
            "成果",
            sheet.Cell("A2").GetString());

        Assert.Equal(
            before,
            File.ReadAllBytes(_sourcePath));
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

    [Fact]
    public async Task GenerateDraftAsync_AttachesConfirmedMemory()
    {
        var request = WorkflowTestFactory.CreateRequest();

        request = request with
        {
            MaximumSensitivity = MemorySensitivity.Internal,

            AdditionalInstructions =
                "簡潔な日本語で記載してください。"
        };

        var entry = new MemoryEntry
        {
            Scope = request.Scope,
            Title = "簡潔な日本語",
            Content = "簡潔な日本語で記載する。",
            Category = MemoryCategory.Preference,
            Status = MemoryStatus.Confirmed
        };

        var pending = entry with
        {
            Id = Guid.NewGuid(),
            Status = MemoryStatus.PendingReview
        };

        var store = new StubMemoryStore();

        store.Add(
            MemorySnapshot.CreateEmpty(request.Scope) with
            {
                Entries = new[] { entry, pending }
            });

        var policy = new MemoryAccessPolicy();

        var retriever = new MemoryRetriever(
            store,
            policy,
            new MemoryRelevanceScorer());

        var builder = new MemoryContextBuilder(
            store,
            retriever,
            policy);

        _generator.Handler = actualRequest =>
        {
            Assert.NotNull(actualRequest.Memory);

            var memory = Assert.Single(
                actualRequest.Memory.Entries);

            Assert.Equal(entry.Id, memory.Id);
            Assert.Equal(entry.Content, memory.Content);
            Assert.Equal(request.Scope, memory.Scope);

            return WorkflowTestFactory.CreateGeneration(
                actualRequest);
        };

        var service = new DocumentWorkflowService(
            _generator,
            new SpreadsheetWritePlanner(),
            _writer,
            memoryContextBuilder: builder);

        await service.GenerateDraftAsync(
            _sourcePath,
            request);

        Assert.Equal(1, _generator.CallCount);
    }

    [Fact]
    public async Task GenerateDraftAsync_WorksWithoutSavedMemory()
    {
        var request = WorkflowTestFactory.CreateRequest();

        var store = new StubMemoryStore();
        var policy = new MemoryAccessPolicy();

        var retriever = new MemoryRetriever(
            store,
            policy,
            new MemoryRelevanceScorer());

        var builder = new MemoryContextBuilder(
            store,
            retriever,
            policy);

        _generator.Handler = actualRequest =>
        {
            Assert.NotNull(actualRequest.Memory);
            Assert.Empty(actualRequest.Memory.Entries);

            return WorkflowTestFactory.CreateGeneration(
                actualRequest);
        };

        var service = new DocumentWorkflowService(
            _generator,
            new SpreadsheetWritePlanner(),
            _writer,
            memoryContextBuilder: builder);

        await service.GenerateDraftAsync(
            _sourcePath,
            request);

        Assert.Equal(1, _generator.CallCount);
    }
}
