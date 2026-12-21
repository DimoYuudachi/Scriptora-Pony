using OjtAssistant.Application.Services.Memory;
using OjtAssistant.Application.Services.Workflow;
using OjtAssistant.Application.Services.Writing;
using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Workflow;
using OjtAssistant.Core.Models.Writing;
using OjtAssistant.Infrastructure.Excel;

namespace OjtAssistant.Tests.Workflow;

public sealed partial class TemplateWorkflowTests
{
    public TemplateWorkflowTests() { }
    private TemplateWorkflowTests(Guid run) => _root = Path.Combine(Path.GetTempPath(), "template-workflow", run.ToString("N"));

    public static class CrashWorker
    {
        private sealed class Extractor : IMemoryExtractor
        {
            public Task<MemoryExtractionResult> ExtractAsync(MemoryExtractionRequest request, CancellationToken token) =>
                Task.FromResult(new MemoryExtractionResult { Scope = request.Scope, SourceDraftId = request.Checkpoint.Draft.Id });
        }

        // The external crash harness owns the directory and terminates only its own child.
        public static async Task RunCrashWorkerAsync(Guid run, string stage, bool restart, Action pause)
        {
            var fixture = new TemplateWorkflowTests(run);
            var path = Path.Combine(fixture._root, "combined.xlsx");
            var manifest = Path.Combine(fixture._root, "reviews.json");
            void Fault(string point) { if (!restart && point == stage) pause(); }
            var publisher = fixture.Publisher(Fault);
            var history = new WeeklyHistoryMemoryService(fixture.Store,
                new SourceMemoryLearningService(fixture.Store, new Extractor(), new MemoryCandidateValidator()));
            var learned = 0;
            Task Learn(WorkflowCheckpoint item)
            {
                learned++;
                return history.LearnExportAsync(item, item.Draft.MemoryInstructions, new ClosedXmlSpreadsheetReader());
            }
            if (!restart)
            {
                var reviews = await fixture.WeeklyReviewsAsync(3);
                File.WriteAllText(manifest, System.Text.Json.JsonSerializer.Serialize(reviews));
                var published = await publisher.PublishAsync(reviews, path, _ => Fault("moved"));
                await publisher.LearnAsync(published[0], MemoryProcessingMode.Local, Learn);
                Fault("learned1");
                throw new InvalidOperationException("Fault was not reached.");
            }

            var saved = System.Text.Json.JsonSerializer.Deserialize<List<SheetReview>>(File.ReadAllText(manifest))!;
            var source = saved[0].Draft.SourceFilePath;
            var before = stage is "staged" or "pending1" or "pending2" or "pending3";
            Assert.Equal(!before, File.Exists(path));
            if (before)
            {
                Assert.Single(Directory.GetFiles(fixture._root, ".scriptora-*.xlsx"));
                await publisher.PublishAsync(saved, path, _ => { });
            }
            var digest = Hash(path);
            var recovered = new List<WorkflowCheckpoint>();
            await publisher.RecoverAsync(Scope, source, item => { recovered.Add(item); return Task.CompletedTask; });
            Assert.Equal(3, recovered.Count);
            Assert.All(recovered, c => Assert.True(c.IsCompleted && c.PublishedOutputHash == digest));
            if (stage == "learned1")
            {
                foreach (var item in recovered)
                    await publisher.LearnAsync(item, MemoryProcessingMode.Local, Learn, automatic: true);
                Assert.Equal(2, learned);
                Assert.Equal(3, (await fixture.Store.LoadAsync(Scope))!.Analyses.Count(a => a.SourceId.StartsWith("export:")));
            }
            await publisher.PublishAsync(saved, path, _ => Assert.Fail());
            Assert.Equal(digest, Hash(path));
            Assert.Equal(saved[0].Draft.SourceFileHash, Hash(source));
        }
    }

    private WorkbookPublisher Publisher(Action<string>? fault = null) =>
        new(new WorkflowRecoveryService(new FaultStore(Checkpoints, fault)), Workflow(new Provider()), Store,
            new SpreadsheetWritePlanner(), new FaultWriter(fault));

    private sealed class FaultWriter(Action<string>? fault) : ISpreadsheetWriter
    {
        public async Task<SpreadsheetWriteResult> WriteAsync(SpreadsheetWritePlan plan, CancellationToken token)
        {
            var result = await new ClosedXmlSpreadsheetWriter().WriteAsync(plan, token);
            fault?.Invoke("staged");
            return result;
        }
    }

    private sealed class FaultStore(IWorkflowCheckpointStore inner, Action<string>? fault) : IWorkflowCheckpointStore
    {
        private int pending, completed;
        public async Task SaveAsync(WorkflowCheckpoint item, long revision, CancellationToken token)
        {
            await inner.SaveAsync(item, revision, token);
            if (item.IsCompleted) fault?.Invoke("completed" + ++completed);
            else if (item.PendingOutputHash is not null) fault?.Invoke("pending" + ++pending);
        }
        public Task<WorkflowCheckpoint?> LoadAsync(MemoryScope scope, Guid id, CancellationToken token) =>
            inner.LoadAsync(scope, id, token);
        public Task<IReadOnlyList<WorkflowCheckpoint>> ListAsync(MemoryScope scope, CancellationToken token) =>
            inner.ListAsync(scope, token);
    }

    [Theory]
    [InlineData("staged", false)]
    [InlineData("pending1", false)]
    [InlineData("pending2", false)]
    [InlineData("pending3", false)]
    [InlineData("moved", true)]
    [InlineData("completed1", true)]
    [InlineData("completed2", true)]
    [InlineData("completed3", true)]
    public async Task WorkbookFaultRecovery(string stage, bool published)
    {
        var sheets = await WeeklyReviewsAsync(3);
        var path = Path.Combine(_root, "out.xlsx");
        var source = sheets[0].Draft.SourceFilePath;
        var original = Hash(source);
        void Inject(string point) { if (point == stage) throw new IOException(stage); }
        var error = await Assert.ThrowsAsync<IOException>(() =>
            Publisher(Inject).PublishAsync(sheets, path, _ => Inject("moved")));
        Assert.Equal(stage, error.Message);
        Assert.Equal(published, File.Exists(path));
        Assert.Empty(Directory.GetFiles(_root, ".scriptora-*.xlsx"));
        var digest = published ? Hash(path) : null;
        var writes = 0;
        var restarted = Publisher(point => { if (point == "staged") writes++; });
        var result = await restarted.PublishAsync(sheets, path, _ => { });
        Assert.Equal(published ? 0 : 1, writes);
        Assert.Equal(3, result.Count);
        Assert.Single(result.Select(c => c.Publication!.Id).Distinct());
        Assert.All(result, c =>
        {
            Assert.True(c.IsCompleted);
            Assert.Equal(sheets.Select(s => s.Draft.Id).Order(), c.Publication!.Members);
            Assert.Equal(Hash(path), c.PublishedOutputHash);
        });
        var again = await restarted.PublishAsync(sheets, path, _ => Assert.Fail());
        Assert.Equal(result.Select(c => c.Revision), again.Select(c => c.Revision));
        if (published) Assert.Equal(digest, Hash(path));
        Assert.Equal(original, Hash(source));
    }

    [Fact]
    public async Task WorkbookProtectsFilesAndMembership()
    {
        var sheets = await WeeklyReviewsAsync(3);
        var publisher = Publisher();
        var path = Path.Combine(_root, "out.xlsx");
        var source = sheets[0].Draft.SourceFilePath;
        var original = Hash(source);
        Task Publish(string target) => publisher.PublishAsync(sheets, target, _ => { });
        await Assert.ThrowsAsync<IOException>(() => Publish(source));
        File.WriteAllText(path, "foreign");
        await Assert.ThrowsAsync<IOException>(() => Publish(path));
        Assert.Equal("foreign", File.ReadAllText(path));
        File.Delete(path);
        var other = sheets[1] with { Draft = sheets[1].Draft with { Scope = new MemoryScope("other", "test") } };
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => publisher.PublishAsync([sheets[0], other], path, _ => { }));
        var copy = Path.Combine(_root, "another.xlsx");
        File.Copy(source, copy);
        var another = sheets[1].Draft with { Id = Guid.NewGuid(), SourceFilePath = copy };
        await Recovery.SaveDraftAsync(another);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            publisher.PublishAsync([sheets[0], sheets[1] with { Draft = another }], path, _ => Assert.Fail()));
        Assert.False(File.Exists(path));
        var moves = 0;
        await Task.WhenAll(Enumerable.Range(0, 2).Select(_ =>
            Publisher().PublishAsync(sheets, path, _ => Interlocked.Increment(ref moves))));
        Assert.Equal(1, moves);
        await Assert.ThrowsAsync<InvalidDataException>(() => publisher.PublishAsync(sheets[..2], path, _ => { }));
        Assert.Equal(original, Hash(source));
        File.AppendAllText(path, "changed");
        var changed = Hash(path);
        await Assert.ThrowsAsync<InvalidDataException>(() => Publish(path));
        var calls = 0;
        await publisher.RecoverAsync(Scope, source, _ => { calls++; return Task.CompletedTask; });
        Assert.Equal(0, calls);
        Assert.Equal(changed, Hash(path));
        File.Delete(path);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Publish(path));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task WorkbookRecoveryIsolatesDamagedGroupAndRejectsUnauthorizedLearning()
    {
        var reviews = await WeeklyReviewsAsync(3);
        var publisher = Publisher();
        var source = reviews[0].Draft.SourceFilePath;
        var good = Path.Combine(_root, "valid.xlsx");
        var bad = Path.Combine(_root, "changed.xlsx");
        var first = await publisher.PublishAsync(reviews, good, _ => { });
        var next = new List<SheetReview>();
        foreach (var review in reviews)
        {
            var clone = review.Draft with { Id = Guid.NewGuid(), WeeklyProcessingMode = null };
            await Recovery.SaveDraftAsync(clone);
            next.Add(review with { Draft = clone });
        }
        var denied = await publisher.PublishAsync(next, bad, _ => { });
        var requests = 0;
        Task Learn(WorkflowCheckpoint _) { requests++; return Task.CompletedTask; }
        Assert.Equal(WorkbookLearningState.NotRequired,
            await publisher.LearnAsync(denied[0], MemoryProcessingMode.ExternalAi, Learn));
        Assert.Equal(0, requests);
        File.AppendAllText(bad, "modified");
        var restored = new List<Guid>();
        await publisher.RecoverAsync(Scope, source, item =>
        {
            restored.Add(item.Draft.Id);
            return Task.CompletedTask;
        });
        Assert.Equal(first.Select(i => i.Draft.Id).Order(), restored.Order());
        await Assert.ThrowsAsync<InvalidDataException>(() => publisher.LearnAsync(first[0] with
        {
            Publication = first[0].Publication! with { ConnectionHash = "changed" }
        }, MemoryProcessingMode.Local, Learn));
        Assert.Equal(0, requests);
    }

    [Fact]
    public async Task WorkbookRejectsChangedSource()
    {
        var sheets = await WeeklyReviewsAsync(3);
        var source = sheets[0].Draft.SourceFilePath;
        File.AppendAllText(source, "changed");
        var changed = Hash(source);
        var path = Path.Combine(_root, "out.xlsx");
        await Assert.ThrowsAsync<InvalidDataException>(() => Publisher().PublishAsync(sheets, path, _ => { }));
        Assert.Equal(changed, Hash(source));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task WorkbookEmptyReviewRequiresNoLearning()
    {
        var source = NewTypedFixture();
        using (var book = new ClosedXML.Excel.XLWorkbook(source))
        {
            book.Worksheet("Target").CopyTo("Second");
            book.Save();
        }
        var sheets = new List<SheetReview>();
        foreach (var name in new[] { "Target", "Second" })
        {
            var registration = await ApproveTemplateAsync(source, name,
                [Field("n", Core.Models.Templates.FieldDataType.Number, AddressRange("B4"))]);
            var draft = await Workflow(new Provider()).GenerateAsync(Selection(source, name, registration), Input("en-US"));
            sheets.Add(new(draft, []));
        }
        var publisher = Publisher();
        var path = Path.Combine(_root, "empty.xlsx");
        var completed = await publisher.PublishAsync(sheets, path, _ => { });
        Assert.Equal(Hash(source), Hash(path));
        foreach (var item in completed)
            Assert.Equal(WorkbookLearningState.NotRequired, await publisher.LearnAsync(item, MemoryProcessingMode.Local,
                _ => throw new InvalidOperationException()));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    public async Task WorkbookIndependentLearning(int failureMask)
    {
        var sheets = await WeeklyReviewsAsync(3);
        var source = sheets[0].Draft.SourceFilePath;
        var path = Path.Combine(_root, "out.xlsx");
        var publisher = Publisher();
        var items = await publisher.PublishAsync(sheets, path, _ => { });
        var calls = new int[3];
        async Task Learn(WorkflowCheckpoint item)
        {
            var index = sheets.FindIndex(s => s.Draft.Id == item.Draft.Id);
            if (++calls[index] == 1 && (failureMask & (1 << index)) != 0) throw new IOException("offline");
            var snapshot = await Store.LoadAsync(Scope) ?? MemorySnapshot.CreateEmpty(Scope);
            var record = new MemoryAnalysisRecord { SourceId = "export:" + item.Draft.Id,
                ContentHash = item.PublishedOutputHash!, AnalyzerVersion = "test" };
            await Store.SaveAsync(snapshot with { Analyses = [.. snapshot.Analyses, record] }, snapshot.Version, "test");
        }
        const MemoryProcessingMode mode = MemoryProcessingMode.Local;
        Assert.Equal(WorkbookLearningState.Pending, await publisher.LearnAsync(items[0], MemoryProcessingMode.ExternalAi, Learn));
        await publisher.RecoverAsync(Scope, source, c => publisher.LearnAsync(c, mode, Learn, automatic: true));
        Assert.Equal([1, 1, 1], calls);
        var restarted = Publisher();
        for (var i = 0; i < 3; i++)
        {
            var failed = (failureMask & (1 << i)) != 0;
            var state = await restarted.LearnAsync(items[i], mode, Learn, automatic: true);
            Assert.Equal(failed ? WorkbookLearningState.Failed : WorkbookLearningState.Succeeded, state);
            if (failed) Assert.Equal(WorkbookLearningState.Succeeded, await restarted.LearnAsync(items[i], mode, Learn));
            Assert.Equal(WorkbookLearningState.Succeeded, await restarted.LearnAsync(items[i], mode, Learn));
            Assert.Equal(failed ? 2 : 1, calls[i]);
        }
        Assert.Equal(3, (await Store.LoadAsync(Scope))!.Analyses.Count);
    }
}
