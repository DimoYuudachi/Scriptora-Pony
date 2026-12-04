using OjtAssistant.Application.Services.Memory;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Workflow;
using OjtAssistant.Infrastructure.Storage.Memory;
using OjtAssistant.Tests.Workflow;
using Xunit;

namespace OjtAssistant.Tests.Memory;

public sealed class MemoryUpdateServiceTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "OjtAssistantTests",
        Guid.NewGuid().ToString("N"));

    private JsonMemoryStore CreateStore()
    {
        return new JsonMemoryStore(
            new MemoryStorageOptions
            {
                RootDirectory = _directory
            });
    }

    private static MemoryExtractionRequest CreateRequest()
    {
        var request = WorkflowTestFactory.CreateRequest();

        var generation =
            WorkflowTestFactory.CreateGeneration(request);

        var draft = new WorkflowDraft
        {
            Scope = request.Scope,
            TemplateId = request.TemplateId,
            Template = request.Template,
            Generation = generation,
            SourceFilePath = "source.xlsx",
            SourceFileHash = new string('A', 64)
        };

        var exportRequest =
            WorkflowTestFactory.CreateExportRequest(
                draft,
                "output.xlsx");

        return new MemoryExtractionRequest
        {
            Scope = request.Scope,

            Checkpoint = new WorkflowCheckpoint
            {
                Draft = draft,
                IsCompleted = true,
                OutputFilePath = "output.xlsx",
                ApprovedFields = exportRequest.ApprovedFields
            },

            ExplicitInstructions = new[]
            {
                "簡潔な日本語で記載してください。"
            }
        };
    }

    private static MemoryCandidate CreateCandidate()
    {
        return new MemoryCandidate
        {
            Kind = MemoryCandidateKind.UserPreference,
            Title = "文章の表現",
            Content = "簡潔な日本語で記載する。",
            Evidence = "簡潔な日本語で記載してください。",
            Confidence = 0.95,
            IsExplicitlyStated = true
        };
    }

    private static MemoryExtractionResult CreateResult(
        MemoryExtractionRequest request,
        params MemoryCandidate[] candidates)
    {
        return new MemoryExtractionResult
        {
            Scope = request.Scope,
            SourceDraftId = request.Checkpoint.Draft.Id,
            Candidates = candidates
        };
    }

    [Theory]
    [InlineData(
        MemoryCandidateKind.UserPreference,
        MemoryCategory.Preference)]
    [InlineData(
        MemoryCandidateKind.WritingRule,
        MemoryCategory.TemplateRule)]
    [InlineData(
        MemoryCandidateKind.BusinessKnowledge,
        MemoryCategory.BusinessKnowledge)]
    [InlineData(
        MemoryCandidateKind.CorrectionExperience,
        MemoryCategory.Feedback)]
    [InlineData(
        MemoryCandidateKind.TaskBackground,
        MemoryCategory.Task)]
    public async Task UpdateAsync_PersistsCandidate(
        MemoryCandidateKind kind,
        MemoryCategory category)
    {
        var service = new MemoryUpdateService(
            CreateStore(),
            new MemoryCandidateValidator());

        var request = CreateRequest();

        var candidate = CreateCandidate() with
        {
            Kind = kind
        };

        await service.UpdateAsync(
            request,
            CreateResult(request, candidate));

        var saved = await CreateStore()
            .LoadAsync(request.Scope);

        Assert.NotNull(saved);
        Assert.Equal(1L, saved.Version);
        Assert.Equal(request.Scope, saved.Scope);

        var entry = Assert.Single(saved.Entries);

        Assert.Equal(candidate.Title, entry.Title);
        Assert.Equal(candidate.Content, entry.Content);
        Assert.Equal(category, entry.Category);
        Assert.Equal(request.Scope, entry.Scope);
        Assert.Equal(MemorySource.AiInference, entry.Source);
        Assert.Equal(MemoryStatus.PendingReview, entry.Status);

        Assert.Equal(
            request.Checkpoint.Draft.Id.ToString("D"),
            entry.SourceReference);
    }

    [Fact]
    public async Task UpdateAsync_DoesNotSaveDuplicate()
    {
        var service = new MemoryUpdateService(
            CreateStore(),
            new MemoryCandidateValidator());

        var request = CreateRequest();
        var result = CreateResult(request, CreateCandidate());

        var first = await service.UpdateAsync(request, result);

        var second = await service.UpdateAsync(request, result);

        Assert.Equal(first.Version, second.Version);

        Assert.Equal(
            Assert.Single(first.Entries).Id,
            Assert.Single(second.Entries).Id);

        var saved = await CreateStore()
            .LoadAsync(request.Scope);

        Assert.NotNull(saved);
        Assert.Equal(1L, saved.Version);
        Assert.Single(saved.Entries);
    }

    [Fact]
    public async Task UpdateAsync_PreservesExistingMemory()
    {
        var service = new MemoryUpdateService(
            CreateStore(),
            new MemoryCandidateValidator());

        var request = CreateRequest();

        var first = await service.UpdateAsync(
            request,
            CreateResult(request, CreateCandidate()));

        var candidate = CreateCandidate() with
        {
            Title = "記載方針",
            Content = "長文を避ける。"
        };

        var second = await service.UpdateAsync(
            request,
            CreateResult(request, candidate));

        Assert.Equal(2L, second.Version);
        Assert.Equal(2, second.Entries.Count);

        Assert.Contains(
            second.Entries,
            entry => entry.Id == first.Entries[0].Id);

        Assert.Contains(
            second.Entries,
            entry => entry.Content == candidate.Content);
    }

    [Fact]
    public async Task UpdateAsync_DoesNotSaveEmptyResult()
    {
        var store = CreateStore();

        var service = new MemoryUpdateService(
            store,
            new MemoryCandidateValidator());

        var request = CreateRequest();

        var snapshot = await service.UpdateAsync(
            request,
            CreateResult(request));

        Assert.Empty(snapshot.Entries);
        Assert.Equal(0L, snapshot.Version);
        Assert.Null(await store.LoadAsync(request.Scope));
    }

    [Fact]
    public async Task UpdateAsync_RejectsDifferentScope()
    {
        var store = CreateStore();

        var service = new MemoryUpdateService(
            store,
            new MemoryCandidateValidator());

        var request = CreateRequest();

        var result = CreateResult(
            request,
            CreateCandidate()) with
        {
            Scope = new MemoryScope(
                "other-user",
                request.Scope.WorkspaceId)
        };

        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => service.UpdateAsync(request, result));

        Assert.Null(await store.LoadAsync(request.Scope));
        Assert.Null(await store.LoadAsync(result.Scope));
    }

    [Fact]
    public async Task UpdateAsync_RejectsFabricatedEvidence()
    {
        var store = CreateStore();

        var service = new MemoryUpdateService(
            store,
            new MemoryCandidateValidator());

        var request = CreateRequest();

        var candidate = CreateCandidate() with
        {
            Evidence = "AWSの資格を取得した。"
        };

        await Assert.ThrowsAsync<InvalidDataException>(
            () => service.UpdateAsync(
                request,
                CreateResult(request, candidate)));

        Assert.Null(await store.LoadAsync(request.Scope));
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
