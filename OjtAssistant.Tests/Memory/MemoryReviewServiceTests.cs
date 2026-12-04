using OjtAssistant.Application.Services.Memory;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Infrastructure.Storage.Memory;
using Xunit;

namespace OjtAssistant.Tests.Memory;

public sealed class MemoryReviewServiceTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "OjtAssistantTests",
        Guid.NewGuid().ToString("N"));

    private readonly MemoryScope _scope =
        new("user001", "workspace");

    private JsonMemoryStore CreateStore()
    {
        return new JsonMemoryStore(
            new MemoryStorageOptions
            {
                RootDirectory = _directory
            });
    }

    private async Task<MemorySnapshot> PrepareAsync(
        MemoryStatus status = MemoryStatus.PendingReview)
    {
        var snapshot = MemorySnapshot.CreateEmpty(_scope)
            with
        {
            Entries = new[]
                {
                    new MemoryEntry
                    {
                        Scope = _scope,
                        Title = "記載ルール",
                        Content = "事実のみを記載する。",
                        Category = MemoryCategory.TemplateRule,
                        Source = MemorySource.AiInference,
                        Status = status
                    },
                    new MemoryEntry
                    {
                        Scope = _scope,
                        Title = "既存の記憶",
                        Content = "簡潔に記載する。",
                        Status = MemoryStatus.Confirmed
                    }
                }
        };

        return await CreateStore().SaveAsync(
            snapshot,
            0,
            "初回保存");
    }

    [Theory]
    [InlineData(true, MemoryStatus.Confirmed)]
    [InlineData(false, MemoryStatus.Rejected)]
    public async Task ReviewAsync_PersistsReview(
        bool approved,
        MemoryStatus expectedStatus)
    {
        var original = await PrepareAsync();

        var entry = original.Entries[0];

        var service = new MemoryReviewService(
            CreateStore());

        await service.ReviewAsync(
            _scope,
            entry.Id,
            approved);

        var saved = await CreateStore()
            .LoadAsync(_scope);

        Assert.NotNull(saved);
        Assert.Equal(original.Version + 1, saved.Version);
        Assert.Equal(2, saved.Entries.Count);

        var reviewed = Assert.Single(
    saved.Entries,
    item => item.Id == entry.Id);

        Assert.Equal(expectedStatus, reviewed.Status);
        Assert.Equal(entry.Revision + 1, reviewed.Revision);
        Assert.Equal(entry.Title, reviewed.Title);
        Assert.Equal(entry.Content, reviewed.Content);
        Assert.Equal(entry.CreatedAt, reviewed.CreatedAt);
        Assert.Equal(entry.Source, reviewed.Source);
        Assert.Equal(entry.Scope, reviewed.Scope);

        Assert.True(
            reviewed.UpdatedAt >= entry.UpdatedAt);

        var unchanged = Assert.Single(
    saved.Entries,
    item => item.Id == original.Entries[1].Id);

        Assert.Equal(
            original.Entries[1].Status,
            unchanged.Status);

        Assert.Equal(
            original.Entries[1].Revision,
            unchanged.Revision);

        Assert.Equal(
            original.Entries[1].Content,
            unchanged.Content);
    }

    [Theory]
    [InlineData(MemoryStatus.Confirmed)]
    [InlineData(MemoryStatus.Rejected)]
    [InlineData(MemoryStatus.Archived)]
    public async Task ReviewAsync_RejectsInvalidStatus(
        MemoryStatus status)
    {
        var original = await PrepareAsync(status);

        var service = new MemoryReviewService(
            CreateStore());

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.ReviewAsync(
                _scope,
                original.Entries[0].Id,
                true));

        var saved = await CreateStore()
            .LoadAsync(_scope);

        Assert.NotNull(saved);
        Assert.Equal(original.Version, saved.Version);
        Assert.Equal(status, saved.Entries[0].Status);
    }

    [Fact]
    public async Task ReviewAsync_RejectsUnknownMemory()
    {
        var original = await PrepareAsync();

        var service = new MemoryReviewService(
            CreateStore());

        await Assert.ThrowsAsync<KeyNotFoundException>(
            () => service.ReviewAsync(
                _scope,
                Guid.NewGuid(),
                true));

        var saved = await CreateStore()
            .LoadAsync(_scope);

        Assert.NotNull(saved);
        Assert.Equal(original.Version, saved.Version);
    }

    [Theory]
    [InlineData("other-user", "workspace")]
    [InlineData("user001", "other-workspace")]
    public async Task ReviewAsync_RejectsDifferentScope(
        string userId,
        string workspaceId)
    {
        var original = await PrepareAsync();

        var otherScope = new MemoryScope(
            userId,
            workspaceId);

        var service = new MemoryReviewService(
            CreateStore());

        await Assert.ThrowsAsync<KeyNotFoundException>(
            () => service.ReviewAsync(
                otherScope,
                original.Entries[0].Id,
                true));

        var saved = await CreateStore()
            .LoadAsync(_scope);

        Assert.NotNull(saved);
        Assert.Equal(original.Version, saved.Version);

        Assert.Equal(
            MemoryStatus.PendingReview,
            saved.Entries[0].Status);

        Assert.Null(
            await CreateStore().LoadAsync(otherScope));
    }

    [Fact]
    public async Task ReviewAsync_RespectsCancellation()
    {
        var original = await PrepareAsync();

        var service = new MemoryReviewService(
            CreateStore());

        using var cancellation =
            new CancellationTokenSource();

        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.ReviewAsync(
                _scope,
                original.Entries[0].Id,
                true,
                cancellation.Token));

        var saved = await CreateStore()
            .LoadAsync(_scope);

        Assert.NotNull(saved);
        Assert.Equal(original.Version, saved.Version);

        Assert.Equal(
            MemoryStatus.PendingReview,
            saved.Entries[0].Status);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
