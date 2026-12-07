using OjtAssistant.Application.Services.Memory;
using OjtAssistant.Core.Models.Memory;
using Xunit;

namespace OjtAssistant.Tests.Memory;

public sealed class MemoryRetrieverTests
{
    private readonly StubMemoryStore _store = new();

    private readonly MemoryScope _scope =
        new("user001", "ojt");

    private MemoryRetriever CreateRetriever()
    {
        return new MemoryRetriever(
            _store,
            new MemoryAccessPolicy(),
            new MemoryRelevanceScorer());
    }

    private MemoryContextRequest CreateRequest()
    {
        return new MemoryContextRequest
        {
            Scope = _scope,

            TaskDescription = "SQLの学習報告",

            Keywords = new[] { "SQL" },

            MaximumSensitivity =
                MemorySensitivity.Internal
        };
    }

    private MemoryEntry CreateEntry(
        MemoryScope scope,
        string content)
    {
        return new MemoryEntry
        {
            Scope = scope,

            Title = "学習内容",

            Content = content,

            Category = MemoryCategory.HistoricalFact,

            Status = MemoryStatus.Confirmed,

            Sensitivity = MemorySensitivity.Internal
        };
    }

    private void AddSnapshot(
        MemoryScope scope,
        params MemoryEntry[] entries)
    {
        _store.Add(
            MemorySnapshot.CreateEmpty(scope) with
            {
                Entries = entries
            });
    }

    [Fact]
    public async Task RetrieveAsync_ReturnsEmptyWithoutMemory()
    {
        var result = await CreateRetriever()
            .RetrieveAsync(CreateRequest());

        Assert.Empty(result);
    }

    [Fact]
    public async Task RetrieveAsync_LoadsWorkspaceAndShared()
    {
        var shared = new MemoryScope(
            "user001", "shared");

        AddSnapshot(
            _scope,
            CreateEntry(_scope, "業務メモリ"));

        AddSnapshot(
            shared,
            CreateEntry(shared, "共通メモリ"));

        var result = await CreateRetriever()
            .RetrieveAsync(CreateRequest());

        Assert.Equal(2, result.Count);
    }

    [Fact]
    public async Task RetrieveAsync_TemplateRegistrationOnlyLoadsItsWorkspaceAndMatchesTemplate()
    {
        var templateId = Guid.NewGuid();
        var otherTemplate = Guid.NewGuid();
        var shared = new MemoryScope("user001", "shared");
        AddSnapshot(_scope, CreateEntry(_scope, "legacy"),
            CreateEntry(_scope, "first") with { TemplateRegistrationId = templateId },
            CreateEntry(_scope, "second") with { TemplateRegistrationId = otherTemplate });
        AddSnapshot(shared, CreateEntry(shared, "shared") with { TemplateRegistrationId = templateId });

        var result = await CreateRetriever()
            .RetrieveAsync(CreateRequest() with { TemplateRegistrationId = templateId });

        Assert.Equal("first", Assert.Single(result).Content);
        Assert.Equal(_scope, Assert.Single(_store.RequestedScopes));
    }

    [Fact]
    public async Task RetrieveAsync_DoesNotLoadOtherUsers()
    {
        var other = new MemoryScope(
            "user002", "ojt");

        AddSnapshot(
            other,
            CreateEntry(other, "OTHER_USER"));

        var result = await CreateRetriever()
            .RetrieveAsync(CreateRequest());

        Assert.Empty(result);

        Assert.DoesNotContain(
            other, _store.RequestedScopes);
    }

    [Fact]
    public async Task RetrieveAsync_DoesNotLoadOtherWorkspaces()
    {
        var other = new MemoryScope(
            "user001", "report");

        AddSnapshot(
            other,
            CreateEntry(other, "OTHER_WORKSPACE"));

        var result = await CreateRetriever()
            .RetrieveAsync(CreateRequest());

        Assert.Empty(result);

        Assert.DoesNotContain(
            other, _store.RequestedScopes);
    }

    [Fact]
    public async Task RetrieveAsync_RespectsEntryLimit()
    {
        AddSnapshot(
            _scope,
            CreateEntry(_scope, "内容1"),
            CreateEntry(_scope, "内容2"),
            CreateEntry(_scope, "内容3"));

        var request = CreateRequest() with
        {
            MaximumEntries = 1
        };

        var result = await CreateRetriever()
            .RetrieveAsync(request);

        Assert.Single(result);
    }

    [Fact]
    public async Task RetrieveAsync_SortsByRelevance()
    {
        AddSnapshot(
            _scope,
            CreateEntry(_scope, "Javaの学習"),
            CreateEntry(_scope, "SQLの学習"));

        var result = await CreateRetriever()
            .RetrieveAsync(CreateRequest());

        Assert.Equal(
            "SQLの学習",
            result[0].Content);
    }

    [Fact]
    public async Task RetrieveAsync_ExcludesPendingMemory()
    {
        var entry = CreateEntry(
            _scope, "未確認情報") with
        {
            Status = MemoryStatus.PendingReview
        };

        AddSnapshot(_scope, entry);

        var result = await CreateRetriever()
            .RetrieveAsync(CreateRequest());

        Assert.Empty(result);
    }

    [Fact]
    public async Task RetrieveAsync_SupportsCancellation()
    {
        using var cts =
            new CancellationTokenSource();

        cts.Cancel();

        await Assert.ThrowsAnyAsync<
            OperationCanceledException>(
                () => CreateRetriever().RetrieveAsync(
                    CreateRequest(),
                    cts.Token));
    }
}
