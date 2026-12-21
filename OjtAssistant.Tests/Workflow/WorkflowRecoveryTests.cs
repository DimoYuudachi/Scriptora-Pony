using OjtAssistant.Application.Services.Workflow;
using OjtAssistant.Application.Services.Writing;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Workflow;
using OjtAssistant.Core.Models.Writing;
using OjtAssistant.Infrastructure.Excel;
using OjtAssistant.Infrastructure.Storage;
using OjtAssistant.Infrastructure.Storage.Memory;
using OjtAssistant.Infrastructure.Storage.Templates;
using Xunit;

namespace OjtAssistant.Tests.Workflow;

public sealed class WorkflowRecoveryTests
    : IDisposable
{
    private readonly string _directory;

    private readonly string _storageDirectory;

    private readonly string _sourcePath;

    private readonly string _outputPath;

    private readonly JsonWorkflowCheckpointStore _store;

    private readonly WorkflowRecoveryService _recovery;

    private readonly WorkflowTestFactory.StubContentGenerator
        _generator = new();

    private readonly DocumentWorkflowService _workflow;

    public WorkflowRecoveryTests()
    {
        _directory = Path.Combine(
            Path.GetTempPath(),
            "OjtAssistantTests",
            Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(_directory);

        _storageDirectory = Path.Combine(
            _directory,
            "Workflow");

        _sourcePath = Path.Combine(
            _directory,
            "source.xlsx");

        _outputPath = Path.Combine(
            _directory,
            "output.xlsx");

        WorkflowTestFactory.CreateWorkbook(
            _sourcePath);

        _store = new JsonWorkflowCheckpointStore(
            _storageDirectory);

        _recovery = new WorkflowRecoveryService(
            _store);

        _workflow = new DocumentWorkflowService(
            _generator,
            new SpreadsheetWritePlanner(),
            new ClosedXmlSpreadsheetWriter(),
            _recovery);
    }

    private Task<WorkflowDraft> GenerateAsync()
    {
        return _workflow.GenerateDraftAsync(
            _sourcePath,
            WorkflowTestFactory.CreateRequest());
    }

    private async Task<WorkflowCheckpoint>
        SaveReviewAsync(WorkflowDraft draft)
    {
        var request =
            WorkflowTestFactory.CreateExportRequest(
                draft,
                _outputPath);

        return await _recovery.SaveReviewAsync(
            draft.Scope,
            draft.Id,
            1,
            request.ApprovedFields);
    }

    [Fact]
    public async Task GenerateAsync_SavesCheckpoint()
    {
        var draft = await GenerateAsync();

        var checkpoint = await _store.LoadAsync(
            draft.Scope,
            draft.Id);

        Assert.NotNull(checkpoint);

        Assert.Equal(
            draft.Id,
            checkpoint.Draft.Id);

        Assert.Equal(1L, checkpoint.Revision);

        Assert.False(checkpoint.IsCompleted);
    }

    [Fact]
    public async Task ResumeAsync_RestoresAfterRestart()
    {
        var draft = await GenerateAsync();

        // アプリケーションの再起動を再現する
        var newStore =
            new JsonWorkflowCheckpointStore(
                _storageDirectory);

        var newRecovery =
            new WorkflowRecoveryService(newStore);

        var restored = await newRecovery.ResumeAsync(
            draft.Scope,
            draft.Id);

        Assert.Equal(
            draft.Id,
            restored.Draft.Id);

        Assert.Equal(
            draft.SourceFileHash,
            restored.Draft.SourceFileHash);

        Assert.Equal(
            draft.Generation.Fields[0].Value,
            restored.Draft.Generation.Fields[0].Value);
    }

    [Fact]
    public async Task ResumeAsync_DoesNotCallAiAgain()
    {
        var draft = await GenerateAsync();

        await _recovery.ResumeAsync(
            draft.Scope,
            draft.Id);

        Assert.Equal(1, _generator.CallCount);
    }

    [Fact]
    public async Task SaveReviewAsync_PersistsApproval()
    {
        var draft = await GenerateAsync();

        var updated = await SaveReviewAsync(draft);

        Assert.Equal(2L, updated.Revision);

        var restored = await _recovery.ResumeAsync(
            draft.Scope,
            draft.Id);

        var approved = Assert.Single(
            restored.ApprovedFields);

        Assert.Equal(
            "SQLの基礎を学習した。",
            approved.Value);
    }

    [Fact]
    public async Task SaveReviewAsync_RejectsStaleRevision()
    {
        var draft = await GenerateAsync();

        var updated = await SaveReviewAsync(draft);

        await Assert.ThrowsAsync<
            InvalidOperationException>(
                () => _recovery.SaveReviewAsync(
                    draft.Scope,
                    draft.Id,
                    1,
                    updated.ApprovedFields));
    }

    [Fact]
    public async Task LoadAsync_IsolatesUsers()
    {
        var draft = await GenerateAsync();

        var otherScope = new MemoryScope(
            "other-user",
            "workspace");

        var result = await _store.LoadAsync(
            otherScope,
            draft.Id);

        Assert.Null(result);
    }

    [Fact]
    public async Task ListAsync_IsolatesUsers()
    {
        await GenerateAsync();

        var otherScope = new MemoryScope(
            "other-user",
            "workspace");

        var results = await _store.ListAsync(
            otherScope);

        Assert.Empty(results);
    }

    [Fact]
    public async Task ListPendingAsync_ReturnsPendingTasks()
    {
        var first = await GenerateAsync();

        await GenerateAsync();

        var results =
            await _recovery.ListPendingAsync(
                first.Scope);

        Assert.Equal(2, results.Count);
    }

    [Fact]
    public async Task ResumeAsync_RejectsModifiedSource()
    {
        var draft = await GenerateAsync();

        File.AppendAllText(
            _sourcePath,
            "modified");

        await Assert.ThrowsAsync<InvalidDataException>(
            () => _recovery.ResumeAsync(
                draft.Scope,
                draft.Id));
    }

    [Fact]
    public async Task ResumeAsync_RejectsMissingSource()
    {
        var draft = await GenerateAsync();

        File.Delete(_sourcePath);

        await Assert.ThrowsAsync<FileNotFoundException>(
            () => _recovery.ResumeAsync(
                draft.Scope,
                draft.Id));
    }

    [Fact]
    public async Task SaveDraftAsync_RejectsDuplicateDraft()
    {
        var draft = await GenerateAsync();

        await Assert.ThrowsAsync<
            InvalidOperationException>(
                () => _recovery.SaveDraftAsync(draft));
    }

    [Fact]
    public async Task SaveReviewAsync_RejectsUnknownField()
    {
        var draft = await GenerateAsync();

        var request =
            WorkflowTestFactory.CreateExportRequest(
                draft,
                _outputPath);

        var fields = new[]
        {
            request.ApprovedFields[0] with
            {
                FieldId = "unknown"
            }
        };

        await Assert.ThrowsAsync<InvalidDataException>(
            () => _recovery.SaveReviewAsync(
                draft.Scope,
                draft.Id,
                1,
                fields));
    }

    [Fact]
    public async Task WeeklyWorkflowPublishesWorkbookAndCompletesCheckpoint()
    {
        var draft = await GenerateAsync();
        var request = WorkflowTestFactory.CreateExportRequest(draft, _outputPath);
        var weekly = new WeeklyDocumentWorkflow(_workflow, new ClosedXmlSpreadsheetReader(),
            new JsonTemplateAnalysisCache(new MemoryStorageOptions { RootDirectory = _storageDirectory }),
            _recovery, _store);
        string? publishedPath = null;

        var checkpoint = await weekly.ExportAsync(draft, request.ApprovedFields, _outputPath, path =>
        {
            Assert.True(File.Exists(path));
            publishedPath = path;
        });

        Assert.Equal(_outputPath, publishedPath);
        Assert.True(checkpoint.IsCompleted);
        Assert.True((await _store.LoadAsync(draft.Scope, draft.Id))!.IsCompleted);
        Assert.Empty(Directory.EnumerateFiles(_directory, ".scriptora-*.xlsx"));
    }

    [Fact]
    public async Task LegacyWeeklyCompletionWithoutPublicationOrDigestStaysOutsideGroupRecovery()
    {
        var draft = await GenerateAsync();
        var reviewed = await SaveReviewAsync(draft);
        var result = await _workflow.ExportAsync(WorkflowTestFactory.CreateExportRequest(draft, _outputPath));
        await _recovery.CompleteAsync(draft.Scope, draft.Id, reviewed.Revision, result);
        var file = Directory.EnumerateFiles(_storageDirectory, "*.json", SearchOption.AllDirectories).Single();
        var node = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(file))!.AsObject();
        Assert.False(node.ContainsKey("Publication"));
        Assert.False(node.ContainsKey("LearningFailed"));
        node["Draft"]!.AsObject().Remove("WeeklyProcessingMode");
        await File.WriteAllTextAsync(file, node.ToJsonString());
        var saved = Assert.Single(await new JsonWorkflowCheckpointStore(_storageDirectory).ListAsync(draft.Scope));
        Assert.True(saved.IsCompleted);
        Assert.Null(saved.PublishedOutputHash);
        Assert.Null(saved.Publication);
        Assert.Null(saved.Draft.WeeklyProcessingMode);
    }

    [Fact]
    public async Task PublishedExportRecoversAfterRestartWithoutRepeatingTheWrite()
    {
        var draft = await GenerateAsync();
        var reviewed = await SaveReviewAsync(draft);
        var stagedPath = Path.Combine(_directory, "staged.xlsx");
        var result = await _workflow.ExportAsync(WorkflowTestFactory.CreateExportRequest(draft, stagedPath));
        await _recovery.PrepareExportAsync(reviewed, _outputPath, result);

        var restartedStore = new JsonWorkflowCheckpointStore(_storageDirectory);
        var restartedRecovery = new WorkflowRecoveryService(restartedStore);
        var pending = Assert.Single(await restartedStore.ListAsync(draft.Scope));
        Assert.Null(await restartedRecovery.RecoverPublishedExportAsync(pending));
        await File.WriteAllTextAsync(_outputPath, "unrelated");
        Assert.Null(await restartedRecovery.RecoverPublishedExportAsync(pending));
        File.Move(stagedPath, _outputPath, overwrite: true);

        var recovered = await restartedRecovery.RecoverPublishedExportAsync(pending);
        Assert.NotNull(recovered);
        Assert.True(recovered.IsCompleted);
        Assert.Equal(_outputPath, recovered.OutputFilePath);
        Assert.Equal(recovered.Revision, (await restartedRecovery.RecoverPublishedExportAsync(pending))!.Revision);
    }

    [Fact]
    public async Task CompleteAsync_MarksTaskCompleted()
    {
        var draft = await GenerateAsync();

        var reviewed = await SaveReviewAsync(draft);

        var result = await _workflow.ExportAsync(
            WorkflowTestFactory.CreateExportRequest(
                draft,
                _outputPath));

        var completed = await _recovery.CompleteAsync(
            draft.Scope,
            draft.Id,
            reviewed.Revision,
            result);

        Assert.True(completed.IsCompleted);

        Assert.Equal(3L, completed.Revision);

        Assert.Equal(
            _outputPath,
            completed.OutputFilePath);
    }

    [Fact]
    public async Task ListPendingAsync_ExcludesCompletedTasks()
    {
        var draft = await GenerateAsync();

        var reviewed = await SaveReviewAsync(draft);

        var result = await _workflow.ExportAsync(
            WorkflowTestFactory.CreateExportRequest(
                draft,
                _outputPath));

        await _recovery.CompleteAsync(
            draft.Scope,
            draft.Id,
            reviewed.Revision,
            result);

        var pending =
            await _recovery.ListPendingAsync(
                draft.Scope);

        Assert.Empty(pending);
    }

    [Fact]
    public async Task CompleteAsync_RejectsMissingOutput()
    {
        var draft = await GenerateAsync();

        var reviewed = await SaveReviewAsync(draft);

        var result = new SpreadsheetWriteResult
        {
            PlanId = Guid.NewGuid(),

            OutputFilePath = _outputPath,

            WrittenCellCount = 1
        };

        await Assert.ThrowsAsync<FileNotFoundException>(
            () => _recovery.CompleteAsync(
                draft.Scope,
                draft.Id,
                reviewed.Revision,
                result));
    }

    [Fact]
    public async Task ResumeAsync_RejectsCompletedTask()
    {
        var draft = await GenerateAsync();

        var reviewed = await SaveReviewAsync(draft);

        var result = await _workflow.ExportAsync(
            WorkflowTestFactory.CreateExportRequest(
                draft,
                _outputPath));

        await _recovery.CompleteAsync(
            draft.Scope,
            draft.Id,
            reviewed.Revision,
            result);

        await Assert.ThrowsAsync<
            InvalidOperationException>(
                () => _recovery.ResumeAsync(
                    draft.Scope,
                    draft.Id));
    }

    [Fact]
    public async Task LoadAsync_RejectsUnsupportedSchema()
    {
        var draft = await GenerateAsync();

        var path = Directory
            .EnumerateFiles(
                _storageDirectory,
                "*.json",
                SearchOption.AllDirectories)
            .Single();

        var json = await File.ReadAllTextAsync(path);

        var node = System.Text.Json.Nodes.JsonNode
            .Parse(json)!;

        node["SchemaVersion"] = 999;

        await File.WriteAllTextAsync(
            path,
            node.ToJsonString());

        await Assert.ThrowsAsync<NotSupportedException>(
            () => _store.LoadAsync(
                draft.Scope,
                draft.Id));
    }

    [Fact]
    public async Task ResumeAsync_SupportsCancellation()
    {
        var draft = await GenerateAsync();

        using var cts =
            new CancellationTokenSource();

        cts.Cancel();

        await Assert.ThrowsAnyAsync<
            OperationCanceledException>(
                () => _recovery.ResumeAsync(
                    draft.Scope,
                    draft.Id,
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
