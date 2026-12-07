using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Validation;
using OjtAssistant.Infrastructure.Storage.Memory;
using Xunit;

namespace OjtAssistant.Tests.Memory;

public sealed class JsonMemoryStoreTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(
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

    private MemorySnapshot CreateSnapshot(
        MemoryScope? scope = null)
    {
        scope ??= _scope;

        return MemorySnapshot.CreateEmpty(scope)
            with
        {
            Entries = new[]
                {
                    new MemoryEntry
                    {
                        Scope = scope,

                        Title = "記載ルール",

                        Content = "事実のみを記載する。",

                        Category =
                            MemoryCategory.TemplateRule,

                        Source = MemorySource.UserInput,

                        Status = MemoryStatus.Confirmed
                    }
                }
        };
    }

    [Fact]
    public async Task LoadAsync_ReturnsNullForNewScope()
    {
        var store = CreateStore();

        var result =
            await store.LoadAsync(_scope);

        Assert.Null(result);
    }

    [Fact]
    public async Task SaveAsync_PrunesOldVersionsAndRetainsFallback()
    {
        var store = CreateStore();
        var snapshot = CreateSnapshot();
        for (var index = 0; index < 22; index++)
            snapshot = await store.SaveAsync(snapshot, snapshot.Version, "更新");

        var versions = await store.GetVersionsAsync(_scope);
        Assert.Equal(20, versions.Count);
        Assert.Null(await store.LoadVersionAsync(_scope, 2));
        Assert.NotNull(await store.LoadVersionAsync(_scope, 21));
        Assert.Equal(22, (await store.LoadAsync(_scope))!.Version);
    }

    [Fact]
    public async Task SaveAsync_CreatesFirstVersion()
    {
        var store = CreateStore();

        var saved = await store.SaveAsync(
            CreateSnapshot(),
            0,
            "初回保存");

        Assert.Equal(1L, saved.Version);
    }

    [Fact]
    public async Task LoadAsync_RestoresSavedMemory()
    {
        var store = CreateStore();

        var saved = await store.SaveAsync(
            CreateSnapshot(),
            0,
            "初回保存");

        // 別のインスタンスから読み込む
        var anotherStore = CreateStore();

        var loaded =
            await anotherStore.LoadAsync(_scope);

        Assert.NotNull(loaded);

        Assert.Equal(saved.Version, loaded.Version);

        Assert.Equal(saved.Scope, loaded.Scope);

        Assert.Equal(
            saved.Entries[0].Id,
            loaded.Entries[0].Id);

        Assert.Equal(
            saved.Entries[0].Content,
            loaded.Entries[0].Content);
    }

    [Fact]
    public async Task SaveAsync_IncrementsVersion()
    {
        var store = CreateStore();

        var first = await store.SaveAsync(
            CreateSnapshot(),
            0,
            "初回保存");

        var second = await store.SaveAsync(
            first,
            1,
            "更新");

        Assert.Equal(2L, second.Version);
    }

    [Fact]
    public async Task SaveAsync_RejectsStaleVersion()
    {
        var store = CreateStore();

        var snapshot = CreateSnapshot();

        await store.SaveAsync(
            snapshot, 0, "初回保存");

        var exception =
            await Assert.ThrowsAsync<
                MemoryConcurrencyException>(
                () => store.SaveAsync(
                    snapshot,
                    0,
                    "競合する更新"));

        Assert.Equal(0L, exception.ExpectedVersion);

        Assert.Equal(1L, exception.ActualVersion);
    }

    [Fact]
    public async Task LoadAsync_IsolatesUsers()
    {
        var store = CreateStore();

        await store.SaveAsync(
            CreateSnapshot(),
            0,
            "初回保存");

        var otherScope =
            new MemoryScope(
                "user002", "workspace");

        var result =
            await store.LoadAsync(otherScope);

        Assert.Null(result);
    }

    [Fact]
    public async Task LoadAsync_IsolatesWorkspaces()
    {
        var store = CreateStore();

        await store.SaveAsync(
            CreateSnapshot(),
            0,
            "初回保存");

        var otherScope =
            new MemoryScope(
                "user001", "other-workspace");

        var result =
            await store.LoadAsync(otherScope);

        Assert.Null(result);
    }

    [Fact]
    public async Task GetVersionsAsync_ReturnsHistory()
    {
        var store = CreateStore();

        var first = await store.SaveAsync(
            CreateSnapshot(),
            0,
            "初回保存");

        await store.SaveAsync(
            first, 1, "更新");

        var versions =
            await store.GetVersionsAsync(_scope);

        Assert.Equal(2, versions.Count);

        Assert.Equal(2L, versions[0].Version);

        Assert.Equal(1L, versions[1].Version);

        Assert.Equal("更新", versions[0].ChangeSummary);
    }

    [Fact]
    public async Task LoadVersionAsync_ReadsOldVersion()
    {
        var store = CreateStore();

        var first = await store.SaveAsync(
            CreateSnapshot(),
            0,
            "初回保存");

        var updated = first with
        {
            Entries = new[]
            {
                first.Entries[0] with
                {
                    Content = "更新後の内容"
                }
            }
        };

        await store.SaveAsync(
            updated, 1, "更新");

        var old = await store.LoadVersionAsync(
            _scope, 1);

        Assert.NotNull(old);

        Assert.Equal(
            "事実のみを記載する。",
            old.Entries[0].Content);
    }

    [Fact]
    public async Task RestoreAsync_CreatesNewVersion()
    {
        var store = CreateStore();

        var first = await store.SaveAsync(
            CreateSnapshot(),
            0,
            "初回保存");

        var updated = first with
        {
            Entries = new[]
            {
                first.Entries[0] with
                {
                    Content = "更新後の内容"
                }
            }
        };

        await store.SaveAsync(
            updated, 1, "更新");

        var restored = await store.RestoreAsync(
            _scope,
            sourceVersion: 1,
            expectedCurrentVersion: 2);

        Assert.Equal(3L, restored.Version);

        Assert.Equal(
            first.Entries[0].Content,
            restored.Entries[0].Content);

        var versions =
            await store.GetVersionsAsync(_scope);

        Assert.Equal(3, versions.Count);

        Assert.Equal(
            1L,
            versions[0].RestoredFromVersion);
    }

    [Fact]
    public async Task SaveAsync_PreservesCheckpoint()
    {
        var store = CreateStore();

        var snapshot = CreateSnapshot();

        var checkpoint = new TaskCheckpoint
        {
            Scope = _scope,

            TaskId = "weekly-report",

            TaskName = "週次報告",

            CurrentStage = "review",

            NextAction = "生成結果を確認する。",

            Status = CheckpointStatus.WaitingForUser,

            RelatedMemoryIds = new[]
            {
                snapshot.Entries[0].Id
            }
        };

        snapshot = snapshot with
        {
            Checkpoints = new[] { checkpoint }
        };

        await store.SaveAsync(
            snapshot, 0, "作業状態の保存");

        var loaded =
            await CreateStore().LoadAsync(_scope);

        Assert.NotNull(loaded);

        var restored =
            Assert.Single(loaded.Checkpoints);

        Assert.Equal(checkpoint.Id, restored.Id);

        Assert.True(restored.CanResume);

        Assert.Equal(
            checkpoint.NextAction,
            restored.NextAction);
    }

    [Fact]
    public async Task SaveAsync_RejectsInvalidScope()
    {
        var store = CreateStore();

        var snapshot = CreateSnapshot();

        var invalid = snapshot with
        {
            Entries = new[]
            {
                snapshot.Entries[0] with
                {
                    Scope = new MemoryScope(
                        "user002", "workspace")
                }
            }
        };

        await Assert.ThrowsAsync<
            MemoryValidationException>(
            () => store.SaveAsync(
                invalid, 0, "不正なデータ"));
    }

    [Fact]
    public async Task SaveAsync_ConcurrentWritersDoNotOverwrite()
    {
        var firstStore = CreateStore();

        var secondStore = CreateStore();

        var snapshot = CreateSnapshot();

        var results = await Task.WhenAll(
            TrySaveAsync(firstStore, snapshot),
            TrySaveAsync(secondStore, snapshot));

        Assert.Single(results, saved => saved);

        Assert.Single(results, saved => !saved);

        var versions =
            await firstStore.GetVersionsAsync(_scope);

        Assert.Single(versions);
    }

    [Fact]
    public async Task SaveAsync_LeavesNoTemporaryFiles()
    {
        var store = CreateStore();

        await store.SaveAsync(
            CreateSnapshot(),
            0,
            "初回保存");

        var files = Directory.GetFiles(
            _directory,
            "*.tmp",
            SearchOption.AllDirectories);

        Assert.Empty(files);
    }

    [Fact]
    public async Task SaveAsync_SupportsCancellation()
    {
        var store = CreateStore();

        using var cts =
            new CancellationTokenSource();

        cts.Cancel();

        await Assert.ThrowsAnyAsync<
            OperationCanceledException>(
            () => store.SaveAsync(
                CreateSnapshot(),
                0,
                "キャンセル",
                cts.Token));

        Assert.Null(
            await store.LoadAsync(_scope));
    }

    [Fact]
    public async Task LoadAsync_RejectsCorruptedFile()
    {
        var store = CreateStore();

        await store.SaveAsync(
            CreateSnapshot(),
            0,
            "初回保存");

        var path = Directory.GetFiles(
            _directory,
            "version-*.json",
            SearchOption.AllDirectories)
            .Single();

        await File.WriteAllTextAsync(
            path, "{invalid-json");

        await Assert.ThrowsAsync<
            System.Text.Json.JsonException>(
            () => store.LoadAsync(_scope));
    }

    private static async Task<bool> TrySaveAsync(
        JsonMemoryStore store,
        MemorySnapshot snapshot)
    {
        try
        {
            await store.SaveAsync(
                snapshot, 0, "同時保存");

            return true;
        }
        catch (MemoryConcurrencyException)
        {
            return false;
        }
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
