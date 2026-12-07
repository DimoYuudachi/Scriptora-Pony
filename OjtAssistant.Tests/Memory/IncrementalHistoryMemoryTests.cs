using System.Text.Json;
using System.Text.Json.Nodes;
using ClosedXML.Excel;
using OjtAssistant.Application.Services.Memory;
using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.AI;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Infrastructure.Excel;
using OjtAssistant.Infrastructure.Storage.Memory;
using OjtAssistant.Infrastructure.Storage;
using OjtAssistant.Infrastructure.Storage.Templates;
using OjtAssistant.Application.Services.Generation;
using OjtAssistant.Core.Models.Templates;
using OjtAssistant.Core.Models.Workflow;
using OjtAssistant.Core.Models.Generation;
using OjtAssistant.Core.Models.Writing;

namespace OjtAssistant.Tests.Memory;

public sealed class IncrementalHistoryMemoryTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "OjtIncremental-" + Guid.NewGuid());
    private readonly MemoryScope scope = new("owner", "workspace");
    private readonly MockAi ai = new();
    private string Book => Path.Combine(root, "reports.xlsx");
    private JsonMemoryStore Store => new(new MemoryStorageOptions { RootDirectory = Path.Combine(root, "memory") });
    private WeeklyHistoryMemoryService Service => new(Store, new SourceMemoryLearningService(Store,
        new AiMemoryExtractor(ai, new MemoryCandidateValidator()), new MemoryCandidateValidator()));
    private Task Sync(string? path = null, MemoryScope? owner = null, DateOnly? cutoff = null) => Service.SynchronizeAsync(
        new ClosedXmlSpreadsheetReader().Read(path ?? Book), path ?? Book, cutoff ?? new DateOnly(2026, 11, 23), owner ?? scope);

    public IncrementalHistoryMemoryTests()
    {
        Directory.CreateDirectory(root);
        using var book = new XLWorkbook();
        Add(book, "OJT_261102", "調査結果Aを整理した。");
        Add(book, "OJT_261109", "レビューで修正した。");
        Add(book, "OJT_261123", "");
        book.SaveAs(Book);
    }
    private static void Add(XLWorkbook book, string name, string value)
    {
        var sheet = book.AddWorksheet(name);
        sheet.Cell("D4").Value = "目標"; sheet.Cell("E4").Value = "習得度";
        sheet.Cell("G4").Value = "やれるようになったこと"; sheet.Cell("H4").Value = "課題";
        sheet.Cell("B5").Value = "業務"; sheet.Cell("C5").Value = "調査";
        sheet.Cell("D5").Value = "処理を理解する"; sheet.Cell("G5").Value = value;
    }
    private void Change(Action<XLWorkbook> action)
    { using var book = new XLWorkbook(Book); action(book); book.Save(); }

    [Fact]
    public async Task BoundedBatchLearnsEachReportAndSkipsUnchangedReportsOnRestart()
    {
        WeeklyHistoryMemoryService CreateService() => new(Store, new SourceMemoryLearningService(Store,
            new AiMemoryExtractor(ai, new MemoryCandidateValidator()), new MemoryCandidateValidator()), reportBatchSize: 3);
        var reader = new ClosedXmlSpreadsheetReader();
        var cutoff = new DateOnly(2026, 11, 23);

        await CreateService().SynchronizeAsync(reader.Read(Book), Book, cutoff, scope);
        Assert.Equal(1, ai.Calls);
        var saved = (await Store.LoadAsync(scope))!;
        Assert.Equal(2, saved.Analyses.Count);
        Assert.Equal(2, saved.Entries.Select(entry => entry.RecordDate).Distinct().Count());

        await CreateService().SynchronizeAsync(reader.Read(Book), Book, cutoff, scope);
        Assert.Equal(1, ai.Calls);
        Assert.Equal(saved.Version, (await Store.LoadAsync(scope))!.Version);
    }

    [Fact]
    public async Task MalformedBatchFallsBackToIndividualReports()
    {
        ai.InvalidBatch = true;
        var service = new WeeklyHistoryMemoryService(Store, new SourceMemoryLearningService(Store,
            new AiMemoryExtractor(ai, new MemoryCandidateValidator()), new MemoryCandidateValidator()), reportBatchSize: 3);

        await service.SynchronizeAsync(new ClosedXmlSpreadsheetReader().Read(Book), Book,
            new DateOnly(2026, 11, 23), scope);

        Assert.Equal(3, ai.Calls);
        Assert.Equal(2, (await Store.LoadAsync(scope))!.Analyses.Count);
    }

    [Fact]
    public async Task RestartDoesNotAnalyzeUnchangedHistoryOrCreateVersions()
    {
        await Sync(); var first = await Store.LoadAsync(scope);
        await Sync();
        Assert.Equal(2, ai.Calls);
        var loaded = await Store.LoadAsync(scope);
        Assert.Equal(first!.Version, loaded!.Version);
        Assert.Equal(2, loaded.Analyses.Count);
        Assert.All(loaded.Entries, entry => { Assert.Equal(MemoryStatus.Confirmed, entry.Status); Assert.NotEmpty(entry.Evidence!); });
    }

    [Fact]
    public async Task AChangedReportObservedAtTheCutoffIsLearnedLater()
    {
        await Sync();
        Change(book => book.Worksheet("OJT_261109").Cell("G5").Value = "変更したレビュー結果");
        await Sync(cutoff: new DateOnly(2026, 11, 9));
        Assert.Equal(2, ai.Calls);
        await Sync();
        Assert.Equal(3, ai.Calls);
        Assert.Contains((await Store.LoadAsync(scope))!.Entries, entry => entry.Content == "変更したレビュー結果");
    }

    [Fact]
    public async Task AddedAndModifiedReportsOnlyAnalyzeTheirChanges()
    {
        await Sync();
        var old = await Store.LoadAsync(scope);
        Change(book => Add(book, "OJT_261116", "仕様を確認した。"));
        await Sync(); Assert.Equal(3, ai.Calls);
        var timestamp = File.GetLastWriteTimeUtc(Book);
        Change(book => book.Worksheet("OJT_261102").Cell("G5").Value = "調査結果Bを整理した。");
        File.SetLastWriteTimeUtc(Book, timestamp);
        await Sync(); Assert.Equal(4, ai.Calls);
        var latest = await Store.LoadAsync(scope);
        Assert.Contains(latest!.Entries, entry => entry.Content.Contains("調査結果B"));
        Assert.DoesNotContain(latest.Entries, entry => entry.Content.Contains("調査結果A"));
        Assert.Equal(2, latest.Analyses.Single(record => record.SourceId.EndsWith("OJT_261102")).Revision);
        Assert.Contains((await Store.LoadVersionAsync(scope, old!.Version))!.Entries, entry => entry.Content.Contains("調査結果A"));
        await Sync(); Assert.Equal(4, ai.Calls);
    }

    [Fact]
    public async Task TimestampAndZipChangesDoNotInvalidateLogicalReportContent()
    {
        await Sync();
        Change(book => book.Properties.Comments = "metadata only");
        File.SetLastWriteTimeUtc(Book, DateTime.UtcNow.AddHours(1));
        await Sync(); Assert.Equal(2, ai.Calls);
        await Sync(cutoff: new DateOnly(2026, 11, 30));
        Assert.Equal(2, ai.Calls); // Newly eligible blank template has no content to send to AI.
        await Sync(cutoff: new DateOnly(2026, 11, 30)); Assert.Equal(2, ai.Calls);
    }

    [Fact]
    public async Task DeletedAndClearedReportsRemoveTheirOldMemories()
    {
        await Sync();
        Change(book => { book.Worksheet("OJT_261102").Delete(); book.Worksheet("OJT_261109").Cell("G5").Clear(); });
        await Sync();
        var latest = await Store.LoadAsync(scope);
        Assert.Empty(latest!.Entries);
        Assert.Single(latest.Analyses);
        Assert.Empty(latest.Analyses[0].EntryIds);
        Assert.Equal(2, ai.Calls);
    }

    [Fact]
    public async Task ConcurrentRunsAnalyzeEachSourceOnce()
    {
        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Sync()));
        Assert.Equal(2, ai.Calls);
        Assert.Equal(2, (await Store.LoadAsync(scope))!.Analyses.Count);
    }

    [Fact]
    public async Task MidwayFailureResumesWithoutRepeatingCompletedReports()
    {
        ai.FailOnCall = 2;
        await Assert.ThrowsAsync<IOException>(() => Sync());
        Assert.Single((await Store.LoadAsync(scope))!.Analyses);
        ai.FailOnCall = null;
        await Sync(); Assert.Equal(3, ai.Calls);
        Assert.Equal(2, (await Store.LoadAsync(scope))!.Analyses.Count);
    }

    [Fact]
    public async Task EmptyAiResultIsRecordedAndNotReanalyzed()
    {
        ai.Empty = true;
        await Sync(); await Sync();
        var saved = await Store.LoadAsync(scope);
        Assert.Empty(saved!.Entries);
        Assert.Equal(2, saved.Analyses.Count);
        Assert.Equal(2, ai.Calls);
    }

    [Fact]
    public async Task InvalidSourceIsCorrectedWithoutWeakeningEvidenceChecks()
    {
        ai.InvalidOnCall = 1;
        await Sync();
        Assert.Equal(3, ai.Calls);
        Assert.All((await Store.LoadAsync(scope))!.Entries, entry => Assert.Contains(entry.Evidence!, entry.Content));
    }

    [Fact]
    public async Task RepeatedInvalidEvidenceDoesNotMarkSourceComplete()
    {
        ai.AlwaysInvalid = true;
        await Assert.ThrowsAsync<InvalidDataException>(() => Sync());
        Assert.Null(await Store.LoadAsync(scope));
        ai.AlwaysInvalid = false;
        await Sync(); Assert.Equal(4, ai.Calls);
    }

    [Fact]
    public async Task LongSourceIsChunkedAndPersistsWithValidEvidence()
    {
        Change(book => book.Worksheet("OJT_261102").Cell("G5").Value = string.Concat(Enumerable.Repeat("長い原文を確認した。", 500)));
        await Sync();
        var saved = await Store.LoadAsync(scope);
        Assert.All(saved!.Entries, entry => Assert.InRange(entry.Evidence!.Length, 1, 2000));
    }

    [Fact]
    public async Task CorruptLatestVersionRecoversAndReanalyzesOnlyLostSource()
    {
        await Sync();
        var before = await Store.LoadAsync(scope);
        var latest = Directory.GetFiles(Path.Combine(root, "memory"), "version-*.json", SearchOption.AllDirectories).Order().Last();
        await File.WriteAllTextAsync(latest, "{unfinished");
        var previous = Directory.GetFiles(Path.Combine(root, "memory"), "version-*.json", SearchOption.AllDirectories).Order().Reverse().Skip(1).First();
        await File.WriteAllTextAsync(previous, "{unfinished");
        Assert.NotNull(await Store.LoadAsync(scope));
        await Sync();
        Assert.Equal(3, ai.Calls);
        var after = await Store.LoadAsync(scope);
        Assert.True(after!.Version > before!.Version);
        Assert.Equal(2, after.Analyses.Count);
        Assert.Equal("{unfinished", await File.ReadAllTextAsync(latest));
    }

    [Fact]
    public async Task OldSchemaIsReadableAndUpgradedOnNextCommit()
    {
        await Sync();
        var latest = Directory.GetFiles(Path.Combine(root, "memory"), "version-*.json", SearchOption.AllDirectories).Order().Last();
        var json = JsonNode.Parse(await File.ReadAllTextAsync(latest))!;
        json["snapshot"]!["schemaVersion"] = 1;
        json.AsObject().Remove("snapshotHash");
        json["snapshot"]!.AsObject().Remove("analyses");
        json["snapshot"]!.AsObject().Remove("documentAliases");
        await File.WriteAllTextAsync(latest, json.ToJsonString());
        var old = await Store.LoadAsync(scope);
        Assert.Equal(1, old!.SchemaVersion);
        var upgraded = await Store.SaveAsync(old, old.Version, "upgrade");
        Assert.Equal(2, upgraded.SchemaVersion);
        Assert.Equal(old.Entries.Select(entry => entry.Id), upgraded.Entries.Select(entry => entry.Id));
    }

    [Fact]
    public async Task UsersAndDocumentsRemainIsolatedButKnownCopiesReuseHistory()
    {
        await Sync();
        var other = new MemoryScope("another", "workspace");
        Assert.Null(await Store.LoadAsync(other));
        await Sync(owner: other); Assert.Equal(4, ai.Calls);
        var copy = Path.Combine(root, "exported.xlsx"); File.Copy(Book, copy);
        await Service.RegisterCopyAsync(scope, Book, copy);
        await Sync(copy); Assert.Equal(4, ai.Calls);
        var unrelated = Path.Combine(root, "unrelated.xlsx"); File.Copy(Book, unrelated);
        await Sync(unrelated); Assert.Equal(6, ai.Calls);
        var documentId = await Service.ResolveDocumentIdAsync(scope, Book);
        var retriever = new MemoryRetriever(Store, new MemoryAccessPolicy(), new MemoryRelevanceScorer());
        var context = await retriever.RetrieveAsync(new MemoryContextRequest {
            Scope = scope, DocumentId = documentId, BeforeDate = new DateOnly(2026, 11, 9), TaskDescription = "調査",
            MaximumSensitivity = MemorySensitivity.Internal
        });
        var entry = Assert.Single(context);
        Assert.Equal(documentId, entry.DocumentId);
        Assert.DoesNotContain("レビュー", entry.Content);
    }

    [Fact]
    public async Task CancellationLeavesNoCompletionMarkerAndCanRetry()
    {
        ai.Block = true;
        using var cancellation = new CancellationTokenSource();
        var run = Service.SynchronizeAsync(new ClosedXmlSpreadsheetReader().Read(Book), Book, new DateOnly(2026, 11, 23), scope, cancellation.Token);
        await ai.Started.Task;
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.Null(await Store.LoadAsync(scope));
        ai.Block = false;
        await Sync(); Assert.Equal(3, ai.Calls);
    }

    [Fact]
    public async Task FailedExportLearningRecoversAfterRestartAndOldCopyDoesNotUndoIt()
    {
        await Sync();
        var original = new ClosedXmlSpreadsheetReader().Read(Book);
        var template = WeeklyReportLearner.Learn(original, "OJT_261123");
        var field = template.GetAllFields().Single();
        var output = Path.Combine(root, "completed.xlsx");
        using (var book = new XLWorkbook(Book)) {
            book.Worksheet("OJT_261123").Cell("G5").Value = "今週の調査を完了した。"; book.SaveAs(output);
        }
        var checkpoint = new WorkflowCheckpoint {
            IsCompleted = true, OutputFilePath = output,
            ApprovedFields = [new ApprovedFieldValue { FieldId = field.Id, Position = field.Range.Start, Value = "今週の調査を完了した。" }],
            Draft = new WorkflowDraft {
                Scope = scope, TemplateId = "weekly", Template = template, SourceFilePath = Book, SourceFileHash = new string('A', 64),
                Generation = new ContentGenerationResult { Scope = scope, TemplateId = "weekly", TargetDate = new DateOnly(2026, 11, 23) }
            }
        };
        var checkpoints = new JsonWorkflowCheckpointStore(Path.Combine(root, "workflow"));
        await checkpoints.SaveAsync(checkpoint, 0);
        ai.FailOnCall = 3;
        await Assert.ThrowsAsync<IOException>(() => Service.LearnExportAsync(checkpoint, [], new ClosedXmlSpreadsheetReader()));
        ai.FailOnCall = null;
        await Service.RecoverExportsAsync(scope, Book, new DateOnly(2026, 11, 30),
            new JsonWorkflowCheckpointStore(Path.Combine(root, "workflow")), new ClosedXmlSpreadsheetReader());
        Assert.Equal(4, ai.Calls);
        await Sync(cutoff: new DateOnly(2026, 11, 30));
        Assert.Contains((await Store.LoadAsync(scope))!.Entries, entry => entry.Content.Contains("今週の調査を完了した。"));
        await Service.RecoverExportsAsync(scope, Book, new DateOnly(2026, 11, 30), checkpoints, new ClosedXmlSpreadsheetReader());
        await Sync(output, cutoff: new DateOnly(2026, 11, 30));
        Assert.Equal(4, ai.Calls);
    }

    [Fact]
    public async Task CacheRejectsForeignScopeAndModifiedDefinition()
    {
        var options = new MemoryStorageOptions { RootDirectory = Path.Combine(root, "cache") };
        var cache = new JsonTemplateAnalysisCache(options);
        var key = new string('A', 64);
        var definition = new TemplateDefinition { Name = "weekly", TargetSheetName = "OJT_261123" };
        await cache.SaveAsync(scope, key, definition);
        var other = new MemoryScope("other", "workspace");
        Assert.Null(await cache.LoadAsync(other, key));
        await cache.SaveAsync(other, key, definition);
        var a = Directory.GetFiles(options.RootDirectory, key + ".json", SearchOption.AllDirectories).Single(path => path.Contains("user-owner"));
        var b = Directory.GetFiles(options.RootDirectory, key + ".json", SearchOption.AllDirectories).Single(path => path.Contains("user-other"));
        File.Copy(a, b, true);
        Assert.Null(await cache.LoadAsync(other, key));
        var json = JsonNode.Parse(await File.ReadAllTextAsync(a))!;
        json["definition"]!["targetSheetName"] = "different";
        await File.WriteAllTextAsync(a, json.ToJsonString());
        Assert.Null(await cache.LoadAsync(scope, key));
    }

    [Fact]
    public async Task FutureSchemaIsNotSilentlyDowngradedOrOverwritten()
    {
        await Sync();
        var latest = Directory.GetFiles(Path.Combine(root, "memory"), "version-*.json", SearchOption.AllDirectories).Order().Last();
        var json = JsonNode.Parse(await File.ReadAllTextAsync(latest))!;
        json["snapshot"]!["schemaVersion"] = 999;
        await File.WriteAllTextAsync(latest, json.ToJsonString());
        await Assert.ThrowsAsync<NotSupportedException>(() => Store.LoadAsync(scope));
        await Assert.ThrowsAsync<NotSupportedException>(() => Sync());
    }

    [Fact]
    public async Task ValidJsonWithModifiedMemoryFailsChecksumAndRecovers()
    {
        await Sync();
        var latest = Directory.GetFiles(Path.Combine(root, "memory"), "version-*.json", SearchOption.AllDirectories).Order().Last();
        var json = JsonNode.Parse(await File.ReadAllTextAsync(latest))!;
        json["snapshot"]!["entries"]![0]!["content"] = "incorrect change";
        await File.WriteAllTextAsync(latest, json.ToJsonString());
        var recovered = await Store.LoadAsync(scope);
        Assert.DoesNotContain(recovered!.Entries, entry => entry.Content == "incorrect change");
        Assert.DoesNotContain(await Store.GetVersionsAsync(scope), version => version.Version == json["snapshot"]!["version"]!.GetValue<long>());
    }

    private sealed class MockAi : IAiProvider
    {
        public int Calls;
        public bool InvalidBatch;
        public int? FailOnCall;
        public int? InvalidOnCall;
        public bool AlwaysInvalid;
        public bool Empty;
        public bool Block;
        public TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<AiResponse> GenerateAsync(AiRequest request, CancellationToken token = default)
        {
            var call = Interlocked.Increment(ref Calls);
            Started.TrySetResult();
            if (Block) await Task.Delay(Timeout.Infinite, token);
            if (call == FailOnCall) throw new IOException("mock interruption");
            using var input = JsonDocument.Parse(request.Messages[1].Content);
            if (input.RootElement.ValueKind == JsonValueKind.Array)
            {
                if (InvalidBatch) return new AiResponse { ModelName = "mock-memory", Content = "[]" };
                var reports = input.RootElement.EnumerateArray().Select(report =>
                {
                    var item = report.GetProperty("sources")[0];
                    return new
                    {
                        reportId = report.GetProperty("reportId").GetInt32(),
                        candidates = new[] { new { kind = "WritingRule", title = "記入例",
                            content = item.GetProperty("text").GetString(), sourceId = item.GetProperty("sourceId").GetString(),
                            confidence = 0.9, isExplicitlyStated = true } }
                    };
                });
                return new AiResponse { ModelName = "mock-memory", Content = JsonSerializer.Serialize(new { reports }) };
            }
            var source = input.RootElement.GetProperty("sources")[0];
            var id = AlwaysInvalid || call == InvalidOnCall ? "does-not-exist" : source.GetProperty("sourceId").GetString();
            return new AiResponse { ModelName = "mock-memory", Content = Empty ? "{\"candidates\":[]}" : JsonSerializer.Serialize(new {
                candidates = new[] { new { kind = "WritingRule", title = "記入例", content = source.GetProperty("text").GetString(), sourceId = id, confidence = 0.9, isExplicitlyStated = true } }
            }) };
        }
    }
    public void Dispose()
    {
        var full = Path.GetFullPath(root);
        if (!full.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(full).StartsWith("OjtIncremental-"))
            throw new InvalidOperationException("Unexpected test directory");
        Directory.Delete(full, true);
    }
}
