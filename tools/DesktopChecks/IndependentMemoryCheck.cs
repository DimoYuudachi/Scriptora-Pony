using System.IO;
using System.Text.Json;
using OjtAssistant.Application.Services.Memory;
using OjtAssistant.Application.Services.Templates;
using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.AI;
using OjtAssistant.Core.Models.Documents;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Templates;
using OjtAssistant.Infrastructure.Storage.Memory;
using OjtAssistant.Infrastructure.Storage.Templates;

internal static class IndependentMemoryCheck
{
    private static readonly MemoryScope Scope = new("synthetic", "phase6");
    private static readonly CellRange Layout = new(new(1, 1), new(2, 2));
    private static readonly CellRange Input = new(new(2, 2), new(2, 2));
    private static readonly string[] History = ["First", "Middle", "Last"];

    internal static async Task<int> RunAsync(string[] args)
    {
        if (args.Length != 3 || args[1] is not ("seed" or "read" or "resume" or "before-save" or
            "after-first" or "after-middle" or "after-last" or "before-merge")) return 2;
        bool interrupt = args[1] is not ("seed" or "read" or "resume");
        var options = new MemoryStorageOptions { RootDirectory = args[2] };
        var store = new JsonMemoryStore(options);
        var registry = new JsonTemplateRegistry(options);
        var analysis = new CachedTemplateAnalysisService(new JsonTemplateAnalysisCache(options),
            () => throw new InvalidOperationException("Template analysis must not run."));
        var templates = new TemplateLearningService(analysis, registry);
        var access = new TemplateMemoryAccessService(store, registry, new MemoryRetriever(store,
            new MemoryAccessPolicy(), new MemoryRelevanceScorer()));
        var request = new TemplateLearningRequest(Scope, "book", "unchanged", new TemplateAnalysisRequest
        {
            AllowAiProcessing = true, TargetSheetName = "Target", ReferenceSheetNames = History,
            Document = new SpreadsheetDocument
            {
                FileName = "synthetic.xlsx", Sheets = [MakeSheet("Target", ""), .. History.Select(name => MakeSheet(name, name))]
            }
        });
        var provider = new SyntheticProvider();
        var batchStore = new JsonTemplateLearningBatchStore(options);
        var boundary = new Interruption(store, batchStore, args[1]);
        var sync = new TemplateHistoryMemoryService(interrupt ? boundary : store, templates, () => new AiMemoryExtractor(provider,
            new MemoryCandidateValidator()), interrupt ? boundary : batchStore);
        string evidencePath = Path.Combine(options.RootDirectory, "expected-ids.json");
        Guid id;
        if (args[1] != "read")
        {
            string marker = Path.Combine(options.RootDirectory, "resume-template.txt");
            if (args[1] == "resume")
            {
                id = Guid.Parse(await File.ReadAllTextAsync(marker));
            }
            else
            {
                var definition = new TemplateDefinition
                {
                    Name = "Synthetic", TargetSheetName = "Target", ReferenceSheetNames = History,
                    Sections = [new() { Id = "section", Name = "Section", Fields = [new() { Id = "field", Name = "Field", Range = Input }] }]
                };
                var mapping = new TemplateSheetMapping(Layout, [new(1, 1)], new Dictionary<string, FieldBinding>
                    { ["field"] = new(FieldBindingState.Bound, Input) });
                var registration = await templates.ApproveAsync(request, definition, new Dictionary<string, FieldCondition>(),
                    new(mapping, History.ToDictionary(name => name, _ => mapping), "tester", DateTimeOffset.UtcNow));
                id = registration.Version.TemplateId;
                if (interrupt) await File.WriteAllTextAsync(marker, id.ToString());
            }
            var snapshot = await sync.SynchronizeAsync(request, id, "book");
            await access.ReviewAsync(Scope, id, snapshot.Entries.Select(entry =>
                new TemplateMemoryReviewChoice(entry.Id, entry.Revision, true, TemplateMemoryUse.StableFact)).ToArray());
            await File.WriteAllTextAsync(evidencePath, JsonSerializer.Serialize(new Expected(id,
                snapshot.Entries.Select(entry => entry.Id).Order().ToArray())));
            Console.WriteLine($"seeded={snapshot.Entries.Count} calls={provider.Calls} process={Environment.ProcessId}");
            bool exact = snapshot.Analyses.Count == 3 && snapshot.Analyses.All(record => record.Revision == 1 &&
                record.EntryIds.Count == 1 && snapshot.Entries.Single(e => e.Id == record.EntryIds[0]).Content ==
                    record.TemplateSource!.SheetName);
            return exact && snapshot.Entries.Count == 3 && (args[1] == "resume" || provider.Calls == 3) ? 0 : 1;
        }

        var expected = JsonSerializer.Deserialize<Expected>(await File.ReadAllTextAsync(evidencePath))!;
        id = expected.Template;
        var saved = await templates.TryReuseAsync(request, id);
        if (saved is null) return 1;
        await sync.SynchronizeAsync(request, id, "book");
        var query = new MemoryContextRequest { Scope = Scope, DocumentId = "book", TaskDescription = "synthetic" };
        var matched = await access.ReadAsync(query, id, TemplateMemoryUse.StableFact);
        bool correct = expected.Entries.SequenceEqual(matched.Select(entry => entry.Id).Order());
        bool isolated = (await access.ReadAsync(query with { DocumentId = "other" }, id, TemplateMemoryUse.StableFact)).Count == 0;
        Console.WriteLine($"matched={matched.Count}/{expected.Entries.Length} exactIds={correct} isolated={isolated} " +
            $"repeatExtractionCalls={provider.Calls} process={Environment.ProcessId}");
        return correct && isolated && provider.Calls == 0 ? 0 : 1;
    }

    // Only the opt-in synthetic test process exits. The next invocation opens the same isolated files.
    private sealed class Interruption(JsonMemoryStore store, ITemplateLearningBatchStore batches, string point)
        : IMemoryStore, IMemoryAnalysisLock, ITemplateLearningBatchStore
    {
        public Task<IAsyncDisposable> AcquireAnalysisLockAsync(MemoryScope scope, string sourceId, CancellationToken token = default)
            => store.AcquireAnalysisLockAsync(scope, sourceId, token);

        public Task<MemorySnapshot?> LoadAsync(MemoryScope scope, CancellationToken token = default)
            => store.LoadAsync(scope, token);

        public async Task<MemorySnapshot> SaveAsync(MemorySnapshot snapshot, long version, string summary,
            CancellationToken token = default)
        {
            var result = await store.SaveAsync(snapshot, version, summary, token);
            if ((point, result.Analyses.Count) is ("after-first", 1) or ("after-middle", 2) or ("after-last", 3))
                Environment.Exit(73);
            return result;
        }

        public Task<TemplateLearningBatch?> LoadAsync(MemoryScope scope, string key, CancellationToken token)
            => batches.LoadAsync(scope, key, token);

        public async Task SaveAsync(MemoryScope scope, string key, TemplateLearningBatch batch, CancellationToken token)
        {
            if (point == "before-save" && batch.Sources[0].SheetName == "Middle") Environment.Exit(73);
            await batches.SaveAsync(scope, key, batch, token);
            if (point == "before-merge" && batch.Sources[0].SheetName == "Last") Environment.Exit(73);
        }
    }

    private static DocumentSheet MakeSheet(string name, string data) => new()
    {
        Name = name, UsedRange = Layout,
        Cells =
        [
            new() { Position = new(1, 1), DataType = CellDataType.Text, DisplayText = "Header" },
            new() { Position = Input.Start, DataType = data.Length == 0 ? CellDataType.Empty : CellDataType.Text, DisplayText = data }
        ]
    };

    private sealed record Expected(Guid Template, Guid[] Entries);

    private sealed class SyntheticProvider : IAiProvider
    {
        public int Calls { get; private set; }
        public Task<AiResponse> GenerateAsync(AiRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;
            using var payload = JsonDocument.Parse(request.Messages[^1].Content);
            var source = payload.RootElement[0];
            return Task.FromResult(new AiResponse
            {
                Content = JsonSerializer.Serialize(new { candidates = new[] { new
                {
                    fieldId = source.GetProperty("fieldId"), kind = "StableFact", title = "Synthetic fact",
                    content = source.GetProperty("text")
                } } })
            });
        }
    }
}
