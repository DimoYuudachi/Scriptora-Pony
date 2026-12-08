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

namespace OjtAssistant.Tests.Memory;

public sealed class TemplateMemoryTests : IDisposable
{
    private static readonly MemoryScope Scope = new("user", "workspace");
    private const string DocumentId = "book";
    private const string ObserverId = "copy-a";
    private static readonly CellRange Layout = new(new(1, 1), new(3, 3));
    private static readonly CellRange Entry = new(new(2, 2), new(2, 2));
    private static readonly CellRange Moved = new(new(2, 3), new(2, 3));
    private static readonly DateTimeOffset Approval = DateTimeOffset.UnixEpoch.AddDays(1);
    private readonly MemoryStorageOptions _options = new()
    {
        RootDirectory = Path.Combine(Path.GetTempPath(), "template-memory-tests", Guid.NewGuid().ToString("N"))
    };

    private JsonMemoryStore Disk => new(_options);
    private ITemplateRegistry Registry => new JsonTemplateRegistry(_options);

    [Fact]
    public async Task ClassificationConfirmationAndPermissionsAreIndependentAndPayloadExcludesEvidence()
    {
        var request = Request(Sheet("Earlier", "HISTORICAL_EVENT_CANARY"));
        var version = (await ApproveAsync(request)).Version;
        var provider = new Provider { Reply = (_, id, _) => Candidates(id, "HistoricalEvent", "StableFact", "WritingStyle", "FieldRule") };
        var result = await Synchronizer(Disk, provider).SynchronizeAsync(request, version.TemplateId, ObserverId);
        Assert.Equal(4, result.Entries.Count);
        Assert.Equal(3, result.SchemaVersion);
        Assert.All(result.Entries, entry =>
        {
            Assert.Equal(MemoryStatus.PendingReview, entry.Status);
            Assert.Null(entry.TemplateMemory!.Grant);
        });
        var access = Access(Disk);
        var query = Query();
        Assert.Empty(await access.ReadAsync(query, version.TemplateId, TemplateMemoryUse.StableFact));
        var historical = result.Entries.Single(entry => entry.TemplateMemory!.Kind == TemplateMemoryKind.HistoricalEvent);
        await Assert.ThrowsAsync<InvalidOperationException>(() => access.ReviewAsync(Scope, version.TemplateId,
            historical.Id, 1, true, TemplateMemoryUse.StableFact));

        var fact = result.Entries.Single(entry => entry.TemplateMemory!.Kind == TemplateMemoryKind.StableFact);
        await access.ReviewAsync(Scope, version.TemplateId, fact.Id, 1, approved: true);
        Assert.Empty(await access.ReadAsync(query, version.TemplateId, TemplateMemoryUse.StableFact));
        await access.ReviewAsync(Scope, version.TemplateId, fact.Id, 2, approved: true, TemplateMemoryUse.StableFact);
        var reusable = Assert.Single(await access.ReadAsync(query, version.TemplateId, TemplateMemoryUse.StableFact));
        Assert.Equal("StableFact content", reusable.Content);
        Assert.DoesNotContain("HISTORICAL_EVENT_CANARY", JsonSerializer.Serialize(reusable));
        Assert.Empty(await access.ReadAsync(query, version.TemplateId, TemplateMemoryUse.WritingStyle));
        Assert.Empty(await Retriever(Disk).RetrieveAsync(query with { TemplateRegistrationId = version.TemplateId }));
        Assert.Empty(await Retriever(Disk).RetrieveAsync(query));
    }

    [Fact]
    public async Task ContractAfterUpgradeAllowsMoveAndRenameButDeniesChangedRulesAndRemovedFields()
    {
        var original = Request(Sheet("Earlier", "Historical text"));
        var first = (await ApproveAsync(original)).Version;
        var provider = new Provider { Reply = (_, id, _) => Candidates(id, "FieldRule") };
        var snapshot = await Synchronizer(Disk, provider).SynchronizeAsync(original, first.TemplateId, ObserverId);
        var entry = Assert.Single(snapshot.Entries);
        var access = Access(Disk);
        await access.ReviewAsync(Scope, first.TemplateId, entry.Id, 1, true, TemplateMemoryUse.FieldRule);

        var movedRequest = RequestWithTarget(Moved, Sheet("Earlier", "Historical text", Moved));
        var field = first.Definition.GetAllFields().Single();
        var second = await ApproveAsync(movedRequest, first, Moved, field.Id, name: "Renamed");
        Assert.Equal(2, second.Version.Number);
        Assert.Single(await access.ReadAsync(Query(), first.TemplateId, TemplateMemoryUse.FieldRule));

        var third = await ApproveAsync(movedRequest, second.Version, Moved, field.Id, instructions: "Different field rule");
        Assert.Empty(await access.ReadAsync(Query(), first.TemplateId, TemplateMemoryUse.FieldRule));
        var fourth = await ApproveAsync(movedRequest, third.Version, Moved, "replacement");
        Assert.DoesNotContain(fourth.Version.Definition.GetAllFields(), candidate => candidate.Id == field.Id);
        Assert.Empty(await access.ReadAsync(Query(), first.TemplateId, TemplateMemoryUse.FieldRule));
    }

    [Fact]
    public async Task ExpiredPermissionAndOtherUsersWorkspacesTemplatesAndDocumentsHaveNoAccess()
    {
        var request = Request(Sheet("Earlier", "Historical text"));
        var first = (await ApproveAsync(request)).Version;
        var second = (await ApproveAsync(request)).Version;
        var provider = new Provider { Reply = (_, id, _) => Candidates(id, "StableFact") };
        var saved = await Synchronizer(Disk, provider).SynchronizeAsync(request, first.TemplateId, ObserverId);
        var entry = Assert.Single(saved.Entries);
        var access = Access(Disk);
        var confirmed = await access.ReviewAsync(Scope, first.TemplateId, entry.Id, 1, true, TemplateMemoryUse.StableFact);
        Assert.Empty(await access.ReadAsync(Query(), second.TemplateId, TemplateMemoryUse.StableFact));
        Assert.Empty(await access.ReadAsync(Query() with { DocumentId = "other" }, first.TemplateId, TemplateMemoryUse.StableFact));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => access.ReadAsync(Query() with { Scope = new MemoryScope("other", "workspace") },
            first.TemplateId, TemplateMemoryUse.StableFact));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => access.ReadAsync(Query() with { Scope = new MemoryScope("user", "other") },
            first.TemplateId, TemplateMemoryUse.StableFact));

        entry = Assert.Single(confirmed.Entries);
        await Disk.SaveAsync(confirmed with { Entries = [entry with { TemplateMemory = entry.TemplateMemory! with
        {
            Grant = new TemplateMemoryGrant(TemplateMemoryUse.StableFact, Approval, Approval.AddDays(1))
        } }] }, confirmed.Version, "expire grant");
        Assert.Empty(await access.ReadAsync(Query(), first.TemplateId, TemplateMemoryUse.StableFact));
    }

    [Fact]
    public async Task AuthorizationRollback_CorruptLatestCannotReviveGrantEvenAfterAnotherSave()
    {
        var (id, granted, revoked) = await GrantThenRevokeAsync();
        var file = Directory.GetFiles(_options.RootDirectory, $"version-{revoked.Version:D20}.json",
            SearchOption.AllDirectories).Single();
        File.WriteAllText(file, "{");
        var recovered = (await Disk.LoadAsync(Scope))!;
        Assert.Equal(granted.Version, recovered.Version);
        Assert.NotNull(Assert.Single(recovered.Entries).TemplateMemory!.Grant);
        Assert.Empty(await Access(Disk).ReadAsync(Query(), id, TemplateMemoryUse.StableFact));
        await Assert.ThrowsAsync<InvalidDataException>(() => Access(Disk).ReviewAsync(Scope, id,
            Assert.Single(recovered.Entries).Id, Assert.Single(recovered.Entries).Revision, true, TemplateMemoryUse.StableFact));
        await Disk.SaveAsync(recovered, recovered.Version, "legacy recovery save");
        Assert.Empty(await Access(Disk).ReadAsync(Query(), id, TemplateMemoryUse.StableFact));
    }

    [Fact]
    public async Task AuthorizationRollback_ExplicitRestoreDiscardsGrant()
    {
        var (id, granted, revoked) = await GrantThenRevokeAsync();
        var restored = await Disk.RestoreAsync(Scope, granted.Version, revoked.Version);
        Assert.Equal(MemoryStatus.Confirmed, Assert.Single(restored.Entries).Status);
        Assert.Null(Assert.Single(restored.Entries).TemplateMemory!.Grant);
        Assert.Empty(await Access(Disk).ReadAsync(Query(), id, TemplateMemoryUse.StableFact));
    }

    private async Task<(Guid Id, MemorySnapshot Granted, MemorySnapshot Revoked)> GrantThenRevokeAsync()
    {
        var request = Request(Sheet("Earlier", "Background"));
        var version = (await ApproveAsync(request)).Version;
        var provider = new Provider { Reply = (_, id, _) => Candidates(id, "StableFact") };
        var saved = await Synchronizer(Disk, provider).SynchronizeAsync(request, version.TemplateId, ObserverId);
        var entry = Assert.Single(saved.Entries);
        var access = Access(Disk);
        var granted = await access.ReviewAsync(Scope, version.TemplateId, entry.Id, entry.Revision, true, TemplateMemoryUse.StableFact);
        Assert.Single(await access.ReadAsync(Query(), version.TemplateId, TemplateMemoryUse.StableFact));
        var revoked = await access.ReviewAsync(Scope, version.TemplateId, entry.Id, entry.Revision + 1, true);
        return (version.TemplateId, granted, revoked);
    }

    [Fact]
    public async Task IncrementalRunLearnsOnlyAddedOrChangedSourcesAndDoesNotWriteOnHit()
    {
        var request = Request(Sheet("Earlier", "one"), Sheet("Other", "two"));
        var version = (await ApproveAsync(request)).Version;
        var disk = new CountingStore(Disk);
        var provider = new Provider();
        var service = Synchronizer(disk, provider);
        var first = await service.SynchronizeAsync(request, version.TemplateId, ObserverId);
        Assert.Equal(2, provider.Inputs.Count);
        Assert.Equal(1, disk.Writes);
        Assert.Equal(2, first.Analyses.Count);
        Assert.Equal(first.Version, (await service.SynchronizeAsync(request, version.TemplateId, ObserverId)).Version);
        Assert.Equal(2, provider.Inputs.Count);
        Assert.Equal(1, disk.Writes);

        var changed = Request(Sheet("Earlier", "changed"), Sheet("Other", "two"), Sheet("Added", "three"));
        await RebindAsync(changed, version);
        var second = await service.SynchronizeAsync(changed, version.TemplateId, ObserverId);
        Assert.Equal(new[] { "one", "two", "changed", "three" }, provider.Inputs);
        Assert.Equal(2, disk.Writes);
        Assert.Equal(3, second.Analyses.Count);
        Assert.Equal(2, second.Analyses.Single(record => record.TemplateSource!.SheetName == "Earlier").Revision);
        Assert.Equal(1, second.Analyses.Single(record => record.TemplateSource!.SheetName == "Other").Revision);
    }

    [Fact]
    public async Task PartialObservationAndOtherCopiesCannotDeleteSharedOrReferencedMemory()
    {
        var initial = Request(Sheet("Earlier", "identical"), Sheet("Other", "identical"));
        var version = (await ApproveAsync(initial)).Version;
        var provider = new Provider();
        var service = Synchronizer(Disk, provider);
        var first = await service.SynchronizeAsync(initial, version.TemplateId, ObserverId);
        var entry = Assert.Single(first.Entries);
        Assert.All(first.Analyses, record => Assert.Equal(entry.Id, Assert.Single(record.EntryIds)));

        var otherOnly = Request(Sheet("Other", "identical"));
        await RebindAsync(otherOnly, version);
        var partial = await service.SynchronizeAsync(otherOnly, version.TemplateId, ObserverId);
        Assert.Equal(first.Version, partial.Version);
        var otherCopy = await service.SynchronizeAsync(otherOnly, version.TemplateId, "copy-b", completeWorkbook: true);
        Assert.Equal(2, otherCopy.Analyses.Count);

        var deleted = await service.SynchronizeAsync(otherOnly, version.TemplateId, ObserverId, completeWorkbook: true);
        Assert.Single(deleted.Analyses);
        Assert.Equal(entry.Id, Assert.Single(deleted.Entries).Id);
        var checkpoint = new TaskCheckpoint
        {
            Scope = Scope, TaskId = "preserved", TaskName = "Review", CurrentStage = "draft",
            TemplateRegistrationId = version.TemplateId, RelatedMemoryIds = [entry.Id], NextAction = "Continue"
        };
        await Disk.SaveAsync(deleted with { Checkpoints = [checkpoint] }, deleted.Version, "preserve checkpoint");
        var none = Request();
        await RebindAsync(none, version);
        var final = await service.SynchronizeAsync(none, version.TemplateId, ObserverId, completeWorkbook: true);
        Assert.Empty(final.Analyses);
        Assert.Equal(MemoryStatus.Archived, Assert.Single(final.Entries).Status);
        Assert.Equal(entry.Id, Assert.Single(Assert.Single(final.Checkpoints).RelatedMemoryIds));
    }

    [Fact]
    public async Task UnchangedOldCopyCannotOverwriteNewerLearning()
    {
        var original = Request(Sheet("Earlier", "old"));
        var version = (await ApproveAsync(original)).Version;
        var provider = new Provider();
        var service = Synchronizer(Disk, provider);
        await service.SynchronizeAsync(original, version.TemplateId, ObserverId);
        var changed = Request(Sheet("Earlier", "new"));
        var newer = await service.SynchronizeAsync(changed, version.TemplateId, "copy-b");
        var repeated = await service.SynchronizeAsync(original, version.TemplateId, ObserverId);
        Assert.Equal(newer.Version, repeated.Version);
        Assert.Equal(new[] { "old", "new" }, provider.Inputs);
        Assert.Equal("new", Assert.Single(repeated.Entries).Evidence);
    }

    [Fact]
    public async Task InvalidAiResponseCancellationAndFailedSaveLeaveNoCompletionAndRetryRepairs()
    {
        var request = Request(Sheet("Earlier", "one"));
        var version = (await ApproveAsync(request)).Version;
        var disk = new CountingStore(Disk);
        var injected = new Provider { Reply = (_, id, _) => JsonSerializer.Serialize(new
        {
            candidates = new[] { new { fieldId = id, kind = "StableFact", title = "title", content = "value",
                approved = true, permission = "StableFact" } }
        }) };
        await Assert.ThrowsAsync<JsonException>(() =>
            Synchronizer(disk, injected).SynchronizeAsync(request, version.TemplateId, ObserverId));
        Assert.Null(await Disk.LoadAsync(Scope));
        using var source = new CancellationTokenSource();
        var canceled = new Provider { Reply = (_, id, _) => { source.Cancel(); return Candidates(id, "StableFact"); } };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Synchronizer(disk, canceled).SynchronizeAsync(request, version.TemplateId, ObserverId, cancellationToken: source.Token));
        Assert.Null(await Disk.LoadAsync(Scope));

        var working = new Provider();
        var service = Synchronizer(disk, working);
        disk.FailWrite = true;
        await Assert.ThrowsAsync<IOException>(() => service.SynchronizeAsync(request, version.TemplateId, ObserverId));
        Assert.Null(await Disk.LoadAsync(Scope));
        disk.ConflictOnce = true;
        var saved = await service.SynchronizeAsync(request, version.TemplateId, ObserverId);
        Assert.Single(saved.Analyses);
        Assert.Single(saved.Entries);
        Assert.Single(saved.AnalyzedSourceObservations);
        Assert.Equal(2, working.Inputs.Count);
        Assert.Equal(1, disk.Writes);
    }

    [Fact]
    public async Task ConcurrentSynchronizationUsesOneExtractionAndCommit()
    {
        var request = Request(Sheet("Earlier", "one"));
        var version = (await ApproveAsync(request)).Version;
        var provider = new Provider();
        var store = new CountingStore(Disk);
        await Task.WhenAll(Synchronizer(store, provider).SynchronizeAsync(request, version.TemplateId, ObserverId),
            Synchronizer(store, provider).SynchronizeAsync(request, version.TemplateId, ObserverId));
        Assert.Single(provider.Inputs);
        Assert.Equal(1, store.Writes);
    }

    [Fact]
    public async Task MigrationPreviewIsReadOnlyAndRepeatAndRollbackPreserveLegacyAndLaterWrites()
    {
        var request = Request();
        var version = (await ApproveAsync(request)).Version;
        var initial = await StageLegacyAsync(includeAnalysis: true);
        Assert.Equal(2, initial.SchemaVersion);
        var old = Assert.Single(initial.Entries);
        var oldAnalysis = Assert.Single(initial.Analyses);
        var selection = Selection(version, old, oldAnalysis);
        var plan = new TemplateMemoryMigrationPlan(Scope, Guid.NewGuid(), version.TemplateId, version.Number, DocumentId, [selection]);
        var store = new CountingStore(Disk);
        var migration = new TemplateMemoryMigrationService(store, Registry);
        var preview = await migration.PreviewAsync(plan);
        Assert.Equal(1, preview.Eligible);
        Assert.Equal(0, preview.AlreadyMigrated);
        Assert.Empty(preview.Issues);
        Assert.Equal(0, store.Writes);
        var copied = await migration.ApplyAsync(plan);
        Assert.Equal(3, copied.SchemaVersion);
        var copy = copied.Entries.Single(entry => entry.Id != old.Id);
        Assert.Equal(MemoryStatus.PendingReview, copy.Status);
        Assert.Equal(old.Sensitivity, copy.Sensitivity);
        Assert.Equal(old.RecordDate, copy.RecordDate);
        Assert.Null(copy.TemplateMemory!.Grant);
        var repeated = await migration.ApplyAsync(plan with { BatchId = Guid.NewGuid() });
        Assert.Equal(copied.Version, repeated.Version);

        var unrelated = new MemoryEntry { Scope = Scope, Title = "later", Content = "independent write" };
        await Disk.SaveAsync(repeated with { Entries = repeated.Entries.Append(unrelated).ToArray() }, repeated.Version, "concurrent unrelated change");
        var rolledBack = await migration.RollbackAsync(Scope, version.TemplateId, plan.BatchId);
        Assert.Equal(2, rolledBack.SchemaVersion);
        Assert.Equal(2, rolledBack.Entries.Count);
        var legacy = rolledBack.Entries.Single(entry => entry.Id == old.Id);
        Assert.Equal(JsonSerializer.Serialize(old), JsonSerializer.Serialize(legacy));
        Assert.Equal(JsonSerializer.Serialize(oldAnalysis), JsonSerializer.Serialize(Assert.Single(rolledBack.Analyses)));
        Assert.Contains(rolledBack.Entries, entry => entry.Id == unrelated.Id);
        Assert.Equal(rolledBack.Version, (await migration.RollbackAsync(Scope, version.TemplateId, plan.BatchId)).Version);
        Assert.Equal(2, store.Writes);
    }

    [Fact]
    public async Task CorruptLatestSnapshotFallsBackAndOnlyLostSourceIsRelearned()
    {
        var request = Request(Sheet("Earlier", "one"), Sheet("Other", "two"));
        var version = (await ApproveAsync(request)).Version;
        var provider = new Provider();
        var service = Synchronizer(Disk, provider);
        var first = await service.SynchronizeAsync(request, version.TemplateId, ObserverId);
        var changed = Request(Sheet("Earlier", "changed"), Sheet("Other", "two"));
        var latest = await service.SynchronizeAsync(changed, version.TemplateId, ObserverId);
        var file = Directory.GetFiles(_options.RootDirectory, $"version-{latest.Version:D20}.json",
            SearchOption.AllDirectories).Single();
        File.WriteAllText(file, "{");

        Assert.Equal(first.Version, (await Disk.LoadAsync(Scope))!.Version);
        var recovered = await service.SynchronizeAsync(changed, version.TemplateId, ObserverId);
        Assert.True(recovered.Version > latest.Version);
        Assert.Equal(new[] { "one", "two", "changed", "changed" }, provider.Inputs);
        Assert.Equal(2, recovered.Analyses.Count);
    }

    [Fact]
    public async Task RollbackKeepsIndependentlyReviewedCopyAndRemovesOnlyItsMigrationLink()
    {
        var version = (await ApproveAsync(Request())).Version;
        var initial = await StageLegacyAsync(includeAnalysis: true);
        var selection = Selection(version, Assert.Single(initial.Entries), Assert.Single(initial.Analyses));
        var plan = new TemplateMemoryMigrationPlan(Scope, Guid.NewGuid(), version.TemplateId, 1, DocumentId, [selection]);
        var service = new TemplateMemoryMigrationService(Disk, Registry);
        var migrated = await service.ApplyAsync(plan);
        var copy = migrated.Entries.Single(entry => entry.TemplateRegistrationId == version.TemplateId);
        await Access(Disk).ReviewAsync(Scope, version.TemplateId, copy.Id, copy.Revision, true, TemplateMemoryUse.FieldRule);
        var backedOut = await service.RollbackAsync(Scope, version.TemplateId, plan.BatchId);
        Assert.Single(backedOut.Analyses);
        Assert.Equal(2, backedOut.Entries.Count);
        Assert.Equal(copy.Id, Assert.Single(await Access(Disk).ReadAsync(Query(), version.TemplateId, TemplateMemoryUse.FieldRule)).Id);
        Assert.Null(backedOut.Entries.Single(entry => entry.Id == copy.Id).SourceReference);
    }

    [Fact]
    public async Task MigrationRejectsStaleEntryRevisionWithoutPartialWrite()
    {
        var version = (await ApproveAsync(Request())).Version;
        var initial = await StageLegacyAsync(includeAnalysis: true);
        var selection = Selection(version, Assert.Single(initial.Entries), Assert.Single(initial.Analyses));
        var plan = new TemplateMemoryMigrationPlan(Scope, Guid.NewGuid(), version.TemplateId, 1, DocumentId,
            [selection with { EntryRevision = selection.EntryRevision + 1 }]);
        var store = new CountingStore(Disk);
        var migration = new TemplateMemoryMigrationService(store, Registry);
        var preview = await migration.PreviewAsync(plan);
        Assert.Equal(0, preview.Eligible);
        Assert.Single(preview.Issues);
        await Assert.ThrowsAsync<InvalidOperationException>(() => migration.ApplyAsync(plan));
        Assert.Equal(0, store.Writes);
        Assert.Equal(initial.Version, (await Disk.LoadAsync(Scope))!.Version);
    }

    [Fact]
    public async Task SchemaOneWithoutSourceProvenanceLoadsAndRequiresExplicitReviewBeforeMigration()
    {
        var approved = (await ApproveAsync(Request())).Version;
        var legacy = await StageLegacyAsync(includeAnalysis: false);
        var file = Directory.GetFiles(_options.RootDirectory, "version-00000000000000000001.json", SearchOption.AllDirectories)
            .Single(path => !path.Contains("ApprovedTemplates", StringComparison.Ordinal));
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(file))!.AsObject();
        json.Remove("snapshotHash");
        json["snapshot"]!["schemaVersion"] = 1;
        json["snapshot"]!.AsObject().Remove("analyses");
        File.WriteAllText(file, json.ToJsonString());
        Assert.Equal(1, (await Disk.LoadAsync(Scope))!.SchemaVersion);

        var selection = new LegacyMemorySelection("report:book:OJT_261130", new string('A', 64), 1,
            Assert.Single(legacy.Entries).Id, 1, Assert.Single(approved.Definition.GetAllFields()).Id, TemplateMemoryKind.FieldRule);
        var plan = new TemplateMemoryMigrationPlan(Scope, Guid.NewGuid(), approved.TemplateId, 1, DocumentId, [selection]);
        var preview = await new TemplateMemoryMigrationService(Disk, Registry).PreviewAsync(plan);
        Assert.Equal(0, preview.Eligible);
        Assert.Single(preview.Issues);
        Assert.Equal(1, (await Disk.LoadAsync(Scope))!.Version);
    }

    private static LegacyMemorySelection Selection(TemplateVersion version, MemoryEntry entry, MemoryAnalysisRecord source) =>
        new(source.SourceId, source.ContentHash, source.Revision, entry.Id, entry.Revision,
            Assert.Single(version.Definition.GetAllFields()).Id, TemplateMemoryKind.FieldRule);

    private async Task<MemorySnapshot> StageLegacyAsync(bool includeAnalysis)
    {
        const string source = "report:book:OJT_261130";
        var entry = new MemoryEntry
        {
            Scope = Scope, Title = "old", Content = "legacy OJT", Status = MemoryStatus.Confirmed,
            DocumentId = DocumentId, RecordDate = new DateOnly(2026, 11, 30), SourceReference = source
        };
        var snapshot = MemorySnapshot.CreateEmpty(Scope) with
        {
            Entries = [entry],
            Analyses = includeAnalysis ? [new MemoryAnalysisRecord
            {
                SourceId = source, ContentHash = new string('A', 64), AnalyzerVersion = "legacy",
                DocumentId = DocumentId, EntryIds = [entry.Id]
            }] : []
        };
        return await Disk.SaveAsync(snapshot, 0, "seed old OJT");
    }

    private TemplateHistoryMemoryService Synchronizer(IMemoryStore store, Provider provider) =>
        new(store, Learning(), () => new AiMemoryExtractor(provider, new MemoryCandidateValidator()));

    private TemplateMemoryAccessService Access(IMemoryStore store) => new(store, Registry, Retriever(store));

    private static MemoryRetriever Retriever(IMemoryStore store) =>
        new(store, new MemoryAccessPolicy(), new MemoryRelevanceScorer());

    private static MemoryContextRequest Query() => new()
    {
        Scope = Scope, DocumentId = DocumentId, TaskDescription = "test", MaximumSensitivity = MemorySensitivity.Internal
    };

    private TemplateLearningService Learning() => new(
        new CachedTemplateAnalysisService(new JsonTemplateAnalysisCache(_options),
            () => throw new InvalidOperationException("Template analysis should not be called.")), Registry);

    private Task<TemplateRegistration> ApproveAsync(TemplateLearningRequest request, TemplateVersion? latest = null,
        CellRange? range = null, string id = "temporary", string name = "Input", string instructions = "")
    {
        var targetRange = range ?? Entry;
        var definition = new TemplateDefinition
        {
            Name = "Test", TargetSheetName = "Target", ReferenceSheetNames = request.Analysis.ReferenceSheetNames,
            Sections = [new TemplateSection { Id = "section", Name = "Section", Fields = [new TemplateField
            {
                Id = id, Name = name, Range = targetRange, Instructions = instructions
            }] }]
        };
        return Learning().ApproveAsync(request, definition, new Dictionary<string, FieldCondition>(),
            Review(request, id, targetRange), latest?.TemplateId, latest?.Number ?? 0);
    }

    private Task<TemplateRegistration> RebindAsync(TemplateLearningRequest request, TemplateVersion version) =>
        Learning().RebindAsync(request, version.TemplateId, version.Number,
            Review(request, version.Definition.GetAllFields().Single().Id, Entry));

    private static TemplateBindingReview Review(TemplateLearningRequest request, string field, CellRange range)
    {
        var mapping = new TemplateSheetMapping(Layout, [new(1, 1)], new Dictionary<string, FieldBinding>
        {
            [field] = new(FieldBindingState.Bound, range)
        });
        return new TemplateBindingReview(mapping,
            request.Analysis.ReferenceSheetNames.ToDictionary(name => name, _ => mapping), "tester", Approval);
    }

    private static TemplateLearningRequest Request(params DocumentSheet[] history) => RequestWithTarget(Entry, history);

    private static TemplateLearningRequest RequestWithTarget(CellRange target, params DocumentSheet[] history) =>
        new(Scope, DocumentId, "synthetic-content", new TemplateAnalysisRequest
        {
            TargetSheetName = "Target", ReferenceSheetNames = history.Select(sheet => sheet.Name).ToArray(),
            AllowAiProcessing = true, Document = new SpreadsheetDocument
            {
                FileName = "test.xlsx", Sheets = [Sheet("Target", null, target), .. history]
            }
        });

    private static DocumentSheet Sheet(string name, string? value, CellRange? range = null) => new()
    {
        Name = name, UsedRange = Layout,
        Cells =
        [
            new DocumentCell { Position = new(1, 1), DataType = CellDataType.Text, DisplayText = "Label" },
            new DocumentCell { Position = (range ?? Entry).Start, DataType = value is null ? CellDataType.Empty : CellDataType.Text,
                RawValue = value ?? "", DisplayText = value ?? "" }
        ]
    };

    private static string Candidates(string fieldId, params string[] kinds) => JsonSerializer.Serialize(new
    {
        candidates = kinds.Select(kind => new { fieldId, kind, title = kind, content = kind + " content" })
    });

    private sealed class Provider : IAiProvider
    {
        public List<string> Inputs { get; } = [];
        public Func<string, string, CancellationToken, string>? Reply { get; init; }

        public Task<AiResponse> GenerateAsync(AiRequest request, CancellationToken cancellationToken = default)
        {
            using var json = JsonDocument.Parse(request.Messages.Last().Content);
            var field = json.RootElement[0];
            var text = field.GetProperty("text").GetString()!;
            var id = field.GetProperty("fieldId").GetString()!;
            Inputs.Add(text);
            return Task.FromResult(new AiResponse
            {
                Content = Reply?.Invoke(text, id, cancellationToken) ?? Candidates(id, "HistoricalEvent")
            });
        }
    }

    private sealed class CountingStore(JsonMemoryStore store) : IMemoryStore, IMemoryAnalysisLock
    {
        public int Writes { get; private set; }
        public bool FailWrite { get; set; }
        public bool ConflictOnce { get; set; }

        public Task<MemorySnapshot?> LoadAsync(MemoryScope scope, CancellationToken token = default) =>
            store.LoadAsync(scope, token);

        public Task<IAsyncDisposable> AcquireAnalysisLockAsync(MemoryScope scope, string sourceId, CancellationToken token = default) =>
            store.AcquireAnalysisLockAsync(scope, sourceId, token);

        public async Task<MemorySnapshot> SaveAsync(MemorySnapshot snapshot, long expectedVersion, string changeSummary,
            CancellationToken token = default)
        {
            if (FailWrite)
            {
                FailWrite = false;
                throw new IOException("Simulated write failure.");
            }
            if (ConflictOnce)
            {
                ConflictOnce = false;
                throw new MemoryConcurrencyException(expectedVersion, expectedVersion + 1);
            }
            var saved = await store.SaveAsync(snapshot, expectedVersion, changeSummary, token);
            Writes++;
            return saved;
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(_options.RootDirectory))
            Directory.Delete(_options.RootDirectory, recursive: true);
    }
}
