using OjtAssistant.Application.Services.Memory;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Workflow;
using OjtAssistant.Infrastructure.Storage.Memory;
using OjtAssistant.Tests.Templates;
using OjtAssistant.Tests.Workflow;
using Xunit;

namespace OjtAssistant.Tests.Memory;

public sealed class WorkflowMemoryServiceTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "OjtAssistantTests",
        Guid.NewGuid().ToString("N"));

    private const string ValidResponse = """
    {
      "candidates": [
        {
          "kind": "UserPreference",
          "title": "文章の表現",
          "content": "簡潔な日本語で記載する。",
          "evidence": "簡潔な日本語で記載してください。",
          "confidence": 0.95,
          "isExplicitlyStated": true
        }
      ]
    }
    """;

    private static readonly string[] Instructions =
    {
        "簡潔な日本語で記載してください。"
    };

    private JsonMemoryStore CreateStore()
    {
        return new JsonMemoryStore(
            new MemoryStorageOptions
            {
                RootDirectory = _directory
            });
    }

    private WorkflowMemoryService CreateService(
        StubAiProvider provider)
    {
        var store = CreateStore();
        var validator = new MemoryCandidateValidator();

        return new WorkflowMemoryService(
            store,
            new AiMemoryExtractor(provider, validator),
            new MemoryUpdateService(store, validator));
    }

    private static WorkflowCheckpoint CreateCheckpoint()
    {
        var request = WorkflowTestFactory.CreateRequest();

        var draft = new WorkflowDraft
        {
            Scope = request.Scope,
            TemplateId = request.TemplateId,
            Template = request.Template,

            Generation =
                WorkflowTestFactory.CreateGeneration(request),

            SourceFilePath = "source.xlsx",
            SourceFileHash = new string('A', 64)
        };

        var exportRequest =
            WorkflowTestFactory.CreateExportRequest(
                draft,
                "output.xlsx");

        return new WorkflowCheckpoint
        {
            Draft = draft,
            IsCompleted = true,
            OutputFilePath = "output.xlsx",
            ApprovedFields = exportRequest.ApprovedFields
        };
    }

    [Fact]
    public async Task LearnAsync_PersistsExtractedMemory()
    {
        var provider = new StubAiProvider(ValidResponse);
        var service = CreateService(provider);
        var checkpoint = CreateCheckpoint();

        await service.LearnAsync(
            checkpoint,
            Instructions);

        var saved = await CreateStore()
            .LoadAsync(checkpoint.Draft.Scope);

        Assert.NotNull(saved);
        Assert.Equal(1L, saved.Version);

        var entry = Assert.Single(saved.Entries);

        Assert.Equal("文章の表現", entry.Title);
        Assert.Equal(
            "簡潔な日本語で記載する。",
            entry.Content);

        Assert.Equal(
            MemoryStatus.PendingReview,
            entry.Status);

        Assert.Equal(
            checkpoint.Draft.Scope,
            entry.Scope);

        Assert.Equal(1, provider.CallCount);
    }

    [Fact]
    public async Task LearnAsync_DoesNotDuplicateMemory()
    {
        var provider = new StubAiProvider(ValidResponse);
        var service = CreateService(provider);
        var checkpoint = CreateCheckpoint();

        var first = await service.LearnAsync(
            checkpoint,
            Instructions);

        var second = await service.LearnAsync(
            checkpoint,
            Instructions);

        Assert.Equal(first.Version, second.Version);

        Assert.Equal(
            Assert.Single(first.Entries).Id,
            Assert.Single(second.Entries).Id);
    }

    [Fact]
    public async Task LearnAsync_PersistsMemoryWithIndexedOriginalEvidence()
    {
        var provider = new StubAiProvider(ValidResponse.Replace(
            "\"evidence\": \"簡潔な日本語で記載してください。\"", "\"sourceId\": \"instruction:0\""));
        var checkpoint = CreateCheckpoint();
        await CreateService(provider).LearnAsync(checkpoint, Instructions);
        var saved = await CreateStore().LoadAsync(checkpoint.Draft.Scope);
        var entry = Assert.Single(saved!.Entries);
        Assert.Equal("簡潔な日本語で記載する。", entry.Content);
        Assert.Equal(checkpoint.Draft.Scope, entry.Scope);
        Assert.Equal(1, provider.CallCount);
    }

    [Fact]
    public async Task LearnAsync_RejectsIncompleteTask()
    {
        var provider = new StubAiProvider(ValidResponse);
        var service = CreateService(provider);

        var checkpoint = CreateCheckpoint() with
        {
            IsCompleted = false
        };

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.LearnAsync(
                checkpoint,
                Instructions));

        Assert.Equal(0, provider.CallCount);

        Assert.Null(await CreateStore()
            .LoadAsync(checkpoint.Draft.Scope));
    }

    [Fact]
    public async Task LearnAsync_DoesNotSaveInvalidResponse()
    {
        var provider = new StubAiProvider("invalid json");
        var service = CreateService(provider);
        var checkpoint = CreateCheckpoint();

        await Assert.ThrowsAsync<InvalidDataException>(
            () => service.LearnAsync(
                checkpoint,
                Instructions));

        Assert.Null(await CreateStore()
            .LoadAsync(checkpoint.Draft.Scope));
    }

    [Fact]
    public async Task LearnAsync_RemembersCompletedEmptyAnalysis()
    {
        var provider = new StubAiProvider("""{"candidates":[]}""");
        var service = CreateService(provider);
        var checkpoint = CreateCheckpoint();

        var result = await service.LearnAsync(
            checkpoint,
            Instructions);

        Assert.Empty(result.Entries);
        Assert.Equal(1L, result.Version);
        var restored = await CreateStore().LoadAsync(checkpoint.Draft.Scope);
        Assert.Single(restored!.Analyses);
        await service.LearnAsync(checkpoint, Instructions);
        Assert.Equal(1, provider.CallCount);
    }

    [Fact]
    public async Task LearnedMemory_CanBeReviewedAndRetrieved()
    {
        var provider = new StubAiProvider(ValidResponse);
        var service = CreateService(provider);
        var checkpoint = CreateCheckpoint();

        var snapshot = await service.LearnAsync(
            checkpoint,
            Instructions);

        var entry = Assert.Single(snapshot.Entries);

        var store = CreateStore();
        var accessPolicy = new MemoryAccessPolicy();

        var retriever = new MemoryRetriever(
            store,
            accessPolicy,
            new MemoryRelevanceScorer());

        var builder = new MemoryContextBuilder(
            store,
            retriever,
            accessPolicy);

        var request = new MemoryContextRequest
        {
            Scope = checkpoint.Draft.Scope,
            TaskDescription = "簡潔な日本語で文章を作成する",
            Keywords = new[] { "簡潔", "日本語" },
            MaximumSensitivity = MemorySensitivity.Internal,
            IncludeSharedMemory = false,
            IncludeCheckpoint = false
        };

        // 確認前は利用できない
        var before = await builder.BuildAsync(request);

        Assert.Empty(before.Entries);

        // 記憶を承認する
        var reviewService = new MemoryReviewService(store);

        await reviewService.ReviewAsync(
            checkpoint.Draft.Scope,
            entry.Id,
            true);

        // 承認後は新しいタスクで利用できる
        var after = await builder.BuildAsync(request);

        var retrieved = Assert.Single(after.Entries);

        Assert.Equal(entry.Id, retrieved.Id);
        Assert.Equal(entry.Content, retrieved.Content);
        Assert.Equal(
            MemoryStatus.Confirmed,
            retrieved.Status);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
