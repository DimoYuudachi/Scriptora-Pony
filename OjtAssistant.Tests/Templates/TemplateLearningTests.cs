using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using OjtAssistant.Application.Services.Templates;
using OjtAssistant.Core.Models.Documents;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Templates;
using OjtAssistant.Infrastructure.Excel;
using OjtAssistant.Infrastructure.Storage.Memory;
using OjtAssistant.Infrastructure.Storage.Templates;

namespace OjtAssistant.Tests.Templates;

public sealed class TemplateLearningTests : IDisposable
{
    private static readonly MemoryScope Owner = new("owner", "test");
    private static readonly DateTimeOffset ConfirmedAt = DateTimeOffset.UnixEpoch;
    private static readonly CellRange Entry = Range(2, 2);
    private static readonly CellRange Layout = Range(1, 1, 3, 3);
    private readonly MemoryStorageOptions _storage = new()
    {
        RootDirectory = Path.Combine(Path.GetTempPath(), "template-learning-tests", Guid.NewGuid().ToString("N"))
    };

    [Theory]
    [InlineData("ojt.xlsx", "OJT_261207", "OJT_261130", 2, 4, 2, 4, FieldDataType.Percentage)]
    [InlineData("daily.xlsx", "本日", "前日", 3, 2, 3, 2, FieldDataType.Number)]
    [InlineData("goals.xlsx", "当期", "前期", 4, 2, 5, 3, FieldDataType.Text)]
    [InlineData("test.xlsx", "今回", "前回", 5, 3, 5, 3, FieldDataType.Text)]
    [InlineData("expense.xlsx", "申請", "前回申請", 3, 2, 3, 2, FieldDataType.Number)]
    public async Task FiveWorkbookFixturesSupportSelectedHistoryAndBlankOnlyWithoutChangingSource(
        string file, string targetName, string historyName, int row, int column, int endRow, int endColumn,
        FieldDataType type)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "TestData", "TemplateLearning", file);
        var before = SHA256.HashData(File.ReadAllBytes(path));
        var document = new ClosedXmlSpreadsheetReader().Read(path);
        var range = Range(row, column, endRow, endColumn);
        foreach (bool useHistory in new[] { false, true })
        {
            var request = new TemplateLearningRequest(Owner, file, Convert.ToHexString(before), new TemplateAnalysisRequest
            {
                Document = document, TargetSheetName = targetName, ReferenceSheetNames = useHistory ? [historyName] : [],
                AllowAiProcessing = true
            });
            var evidence = useHistory
                ? new TemplateEvidenceReference(TemplateEvidenceKind.HistoricalLayout, historyName, range)
                : new TemplateEvidenceReference(TemplateEvidenceKind.TargetLayout, targetName, Range(1, 1));
            var definition = Definition(request, Field(range, type, [evidence]));
            var stub = Provider(definition);
            var service = Service(stub);
            var proposal = await service.AnalyzeAsync(request);
            Assert.Equal(evidence.Kind, Assert.Single(proposal.Evidence).Kind);
            Assert.Equal(request.ContentVersion, Assert.Single(proposal.Evidence).ContentVersion);
            var approved = await service.ApproveAsync(request, proposal.Definition, new Dictionary<string, FieldCondition>(),
                Review(request, range));
            Assert.Null(Assert.Single(approved.Bindings).Period);
            Assert.NotEqual("field", Assert.Single(approved.Version.Definition.GetAllFields()).Id);
            var reopened = await Service().TryReuseAsync(request, approved.Version.TemplateId);
            Assert.NotNull(reopened);
            Assert.Equal(range, Assert.Single(Assert.Single(reopened.Bindings).Target.Fields).Value.Range);
        }
        Assert.Equal(before, SHA256.HashData(File.ReadAllBytes(path)));
    }

    [Fact]
    public async Task DrawingEvidenceIsScopedPersistedAndInvalidatedOnEdit()
    {
        TemplateLearningRequest DrawingRequest(string text)
        {
            var document = Document();
            var original = document.Sheets.First();
            var sheet = new DocumentSheet { Name = original.Name, UsedRange = original.UsedRange, Cells = original.Cells,
                DrawingTexts = [new(42, "Instructions", text)] };
            return Request(new SpreadsheetDocument { FileName = document.FileName, Sheets = [sheet, .. document.Sheets.Skip(1)] });
        }
        var request = DrawingRequest("SYNTHETIC_SHAPE_TEXT");
        var field = Field(Entry, evidence: [new(TemplateEvidenceKind.TargetLayout, "Target", null, 42)]);
        var provider = Provider(Definition(request, field));
        var service = Service(provider);
        var proposal = await service.AnalyzeAsync(request);
        Assert.Contains("SYNTHETIC_SHAPE_TEXT", provider.LastRequest!.Messages.Last().Content);
        Assert.Equal(42u, Assert.Single(proposal.Evidence).ShapeId);
        var approved = await service.ApproveAsync(request, proposal.Definition, new Dictionary<string, FieldCondition>(), Review(request, Entry));
        var reopened = await Service().TryReuseAsync(request, approved.Version.TemplateId);
        Assert.Equal(42u, Assert.Single(reopened!.GetEvidence()).ShapeId);
        Assert.True((await service.AnalyzeAsync(request)).FromCache);
        var changed = DrawingRequest("CHANGED_SHAPE_TEXT");
        Assert.False((await service.AnalyzeAsync(changed)).FromCache);
        Assert.Null(await service.TryReuseAsync(changed, approved.Version.TemplateId));
        var missing = Field(Entry, evidence: [new(TemplateEvidenceKind.TargetLayout, "Target", null, 43)]);
        await Assert.ThrowsAsync<TemplateAnalysisException>(() => service.ApproveAsync(request,
            Definition(request, missing), new Dictionary<string, FieldCondition>(), Review(request, Entry)));
    }

    [Fact]
    public async Task LocalCandidatesKeepStructureRecommendationsSeparateFromConfirmedBindings()
    {
        var request = Request(Document());
        var service = Service();
        var definition = Definition(request, Field(Entry));
        var conditions = new Dictionary<string, FieldCondition>();
        await service.ApproveAsync(request, definition, conditions, Review(request, Entry));
        Assert.NotNull(Assert.Single(await service.FindCandidatesAsync(request)).ReusableBinding);
        var copy = request with { DocumentId = "another-document" };
        Assert.Null(Assert.Single(await service.FindCandidatesAsync(copy)).ReusableBinding);
        Assert.Empty(await service.FindCandidatesAsync(request with { Scope = new("another-owner", "test") }));
        await service.ApproveAsync(request, definition, conditions, Review(request, Entry));
        var ambiguous = await service.FindCandidatesAsync(request);
        Assert.Equal(2, ambiguous.Count);
        Assert.All(ambiguous, candidate => Assert.NotNull(candidate.ReusableBinding));
    }

    [Fact]
    public async Task StructuralAnalysisRedactsHistoryAndInvalidatesCacheOnlyWhenInputsChange()
    {
        var request = Request(Document(historyText: "SYNTHETIC_PAST_EVENT"));
        var definition = Definition(request, Field(Entry, evidence:
            [new(TemplateEvidenceKind.HistoricalLayout, "History", Entry)]));
        var stub = Provider(definition);
        var service = Service(stub);

        Assert.False((await service.AnalyzeAsync(request)).FromCache);
        var prompt = Assert.Single(stub.LastRequest!.Messages, message => message.Role == OjtAssistant.Core.Models.AI.AiRole.User).Content;
        Assert.Contains("History", prompt);
        Assert.DoesNotContain("SYNTHETIC_PAST_EVENT", prompt);
        Assert.DoesNotContain("UNSELECTED_SHEET", prompt);
        Assert.DoesNotContain("HIDDEN_SHEET", prompt);

        var changedValue = request with
        {
            ContentVersion = "second-observation",
            Analysis = request.Analysis with { Document = Document(historyText: "OTHER_PAST_EVENT") }
        };
        var reused = await Service().AnalyzeAsync(changedValue);
        Assert.True(reused.FromCache);
        Assert.Equal(changedValue.ContentVersion, Assert.Single(reused.Evidence).ContentVersion);

        var layoutChanged = changedValue with { Analysis = changedValue.Analysis with
            { Document = Document(historyText: "OTHER_PAST_EVENT", historyFormat: "0%") } };
        Assert.False((await service.AnalyzeAsync(layoutChanged)).FromCache);
        Assert.Equal(2, stub.CallCount);
        Assert.False((await service.AnalyzeAsync(layoutChanged, refresh: true)).FromCache);
        Assert.Equal(3, stub.CallCount);

        await Assert.ThrowsAsync<TemplateAnalysisException>(() => service.AnalyzeAsync(request with
        {
            Analysis = request.Analysis with { AllowAiProcessing = false }
        }));
        Assert.Equal(3, stub.CallCount);
    }

    [Fact]
    public async Task CacheCannotCrossUsersAndInvalidEvidenceDoesNotReplaceValidEntry()
    {
        var request = Request(Document());
        var definition = Definition(request, Field(Entry));
        await Service(Provider(definition)).AnalyzeAsync(request);

        var other = request with { Scope = new MemoryScope("other", Owner.WorkspaceId) };
        var otherProvider = Provider(definition);
        Assert.False((await Service(otherProvider).AnalyzeAsync(other)).FromCache);
        Assert.Equal(1, otherProvider.CallCount);

        var invalid = Definition(request, Field(Entry, evidence:
            [new(TemplateEvidenceKind.HistoricalLayout, "UNSELECTED_SHEET", Entry)]));
        await Assert.ThrowsAsync<TemplateAnalysisException>(() =>
            Service(Provider(invalid)).AnalyzeAsync(request, refresh: true));
        Assert.True((await Service().AnalyzeAsync(request)).FromCache);
    }

    [Theory]
    [InlineData(TemplateEvidenceKind.TargetLayout, "History", 2)]
    [InlineData(TemplateEvidenceKind.HistoricalLayout, "History", 99)]
    [InlineData(TemplateEvidenceKind.HistoricalLayout, "HIDDEN_SHEET", 2)]
    public async Task InvalidEvidenceRoleOrCoordinatesAreRejected(TemplateEvidenceKind kind, string sheet, int row)
    {
        var request = Request(Document());
        var proposal = Definition(request, Field(Entry, evidence: [new(kind, sheet, Range(row, 2))]));
        await Assert.ThrowsAsync<TemplateAnalysisException>(() => Service(Provider(proposal)).AnalyzeAsync(request));
    }

    [Fact]
    public async Task ExplicitReviewCanCorrectTypeAndAddMissingFieldWithIndependentHistoricalCoordinates()
    {
        var request = Request(Document());
        var incomplete = Definition(request, Field(Entry));
        var proposal = await Service(Provider(incomplete)).AnalyzeAsync(request);
        Assert.Single(proposal.Definition.GetAllFields());
        var second = Range(3, 2);
        var corrected = Definition(request, Field(Entry, FieldDataType.Number), new TemplateField
        {
            Id = "missing", Name = "Additional slot", Range = second, DataType = FieldDataType.Text
        });
        var review = Review(request, Entry);
        var revised = review with
        {
            Target = review.Target with { Fields = new Dictionary<string, FieldBinding>
            {
                ["field"] = new(FieldBindingState.Bound, Entry),
                ["missing"] = new(FieldBindingState.Bound, second)
            } },
            History = new Dictionary<string, TemplateSheetMapping>
            {
                ["History"] = review.History["History"] with { Fields = new Dictionary<string, FieldBinding>
                {
                    ["field"] = new(FieldBindingState.Bound, second),
                    ["missing"] = new(FieldBindingState.Absent)
                } }
            }
        };
        var approved = await Service().ApproveAsync(request, corrected,
            new Dictionary<string, FieldCondition> { ["missing"] = new("field", true) }, revised);
        var fields = approved.Version.Definition.GetAllFields().ToArray();
        Assert.Equal(FieldDataType.Number, fields[0].DataType);
        Assert.Equal(fields[0].Id, approved.Version.Conditions[fields[1].Id].InputId);
        Assert.Equal(second, Assert.Single(Assert.Single(approved.Bindings).History).Fields[fields[0].Id].Range);
    }

    [Fact]
    public async Task ReuseRequiresSameOwnerSelectionAndLayoutAndExplicitRebindPreservesOtherDocuments()
    {
        var request = Request(Document());
        var saved = await ApproveAsync(request);
        var id = saved.Version.TemplateId;
        var fieldId = Assert.Single(saved.Version.Definition.GetAllFields()).Id;

        Assert.Null(await Service().TryReuseAsync(request with { Scope = new MemoryScope("another", "test") }, id));
        Assert.Null(await Service().TryReuseAsync(request with { Scope = new MemoryScope("owner", "another") }, id));
        Assert.Null(await Service().TryReuseAsync(request with { Analysis = request.Analysis with { ReferenceSheetNames = [] } }, id));
        Assert.Null(await Service().TryReuseAsync(request with { Analysis = request.Analysis with { Document = Document(label: "Changed layout") } }, id));
        Assert.Null(await Service().TryReuseAsync(request with { Analysis = request.Analysis with { Document = Document(historyFormat: "0%") } }, id));
        Assert.NotNull(await Service().TryReuseAsync(request with { ContentVersion = "changed-values" }, id));

        var copy = request with { DocumentId = "new-book" };
        Assert.Null(await Service().TryReuseAsync(copy, id));
        var review = Review(copy, Entry, fieldId);
        await Service().RebindAsync(copy, id, 1, review);
        Assert.NotNull(await Service().TryReuseAsync(copy, id));
        Assert.NotNull(await Service().TryReuseAsync(request, id));
        Assert.Equal(2, (await Registry().LoadAsync(Owner, id))!.Bindings.Count);
    }

    [Fact]
    public async Task RebindingDoesNotChangeApprovedEvidenceAndFrequencyReturnsCountsOnly()
    {
        var request = Request(Document());
        var definition = Definition(request, Field(Entry, evidence:
            [new(TemplateEvidenceKind.HistoricalLayout, "History", Entry)]));
        var approved = await Service().ApproveAsync(request, definition, new Dictionary<string, FieldCondition>(),
            Review(request, Entry));
        var id = approved.Version.TemplateId;
        var fieldId = Assert.Single(approved.Version.Definition.GetAllFields()).Id;
        var updated = request with
        {
            ContentVersion = "new-content",
            Analysis = request.Analysis with { Document = Document(historyText: "NEW_SYNTHETIC_EVENT") }
        };
        await Service().RebindAsync(updated, id, 1, Review(updated, Entry, fieldId));
        var reopened = await Service().TryReuseAsync(updated, id);
        Assert.Equal("new-content", Assert.Single(reopened!.Bindings).ContentVersion);
        var evidence = Assert.Single(reopened.GetEvidence());
        Assert.Equal(request.ContentVersion, evidence.ContentVersion);
        Assert.Equal(fieldId, evidence.FieldId);
        var frequency = await Service().ReadHistoricalFrequencyAsync(updated, id);
        Assert.Equal(new FieldFillFrequency(1, 1, 0), frequency![fieldId]);
    }

    [Fact]
    public async Task ManualApprovalCannotOverrideFixedLabelOrFormulaProtection()
    {
        var withDefaults = Request(new SpreadsheetDocument
        {
            FileName = "protected.xlsx",
            Sheets = [new DocumentSheet { Name = "Target", UsedRange = Layout, Cells =
                [new DocumentCell { Position = new(3, 3), Formula = "=1" }] }]
        });
        var request = withDefaults with { Analysis = withDefaults.Analysis with { ReferenceSheetNames = [] } };
        foreach (var protectedRange in new[] { Range(1, 1), Range(3, 3) })
        {
            await Assert.ThrowsAsync<TemplateAnalysisException>(() => Service().ApproveAsync(request,
                Definition(request, Field(protectedRange)), new Dictionary<string, FieldCondition>(), Review(request, protectedRange)));
        }
        Assert.False(Directory.Exists(_storage.RootDirectory));
    }

    [Fact]
    public async Task ConcurrentPublishKeepsOneVersionAndItsBindingAndAllowsReadingEarlierVersion()
    {
        var request = Request(Document());
        var first = await ApproveAsync(request);
        var id = first.Version.TemplateId;
        var field = Assert.Single(first.Version.Definition.GetAllFields());
        var definition = Definition(request, field);
        var review = Review(request, Entry, field.Id);

        async Task<bool> Publish()
        {
            try
            {
                await Service().ApproveAsync(request, definition, first.Version.Conditions, review, id, expectedVersion: 1);
                return true;
            }
            catch (TemplateVersionConflictException) { return false; }
        }
        var outcomes = await Task.WhenAll(Publish(), Publish());
        Assert.Single(outcomes, succeeded => succeeded);
        var reopened = await Registry().LoadAsync(Owner, id);
        Assert.Equal(2, reopened!.Version.Number);
        Assert.Equal(field.Id, Assert.Single(reopened.Version.Definition.GetAllFields()).Id);
        Assert.Equal("book", Assert.Single(reopened.Bindings).DocumentId);
        Assert.Equal(1, (await Registry().LoadAsync(Owner, id, 1))!.Version.Number);
    }

    [Fact]
    public async Task FailedAtomicPublishAndOrphanTemporaryFileLeavePreviousVersionReadable()
    {
        var request = Request(Document());
        var first = await ApproveAsync(request);
        var id = first.Version.TemplateId;
        var versionFile = Directory.GetFiles(_storage.RootDirectory, "version-0000000001.json", SearchOption.AllDirectories).Single();
        var bytes = File.ReadAllBytes(versionFile);
        var dir = Path.GetDirectoryName(versionFile)!;
        // Simulate an interrupted write and block the next atomic rename.
        var orphan = Path.Combine(dir, ".orphan.tmp");
        File.WriteAllText(orphan, "{");
        var obstruction = Path.Combine(dir, "version-0000000002.json");
        Directory.CreateDirectory(obstruction);
        var next = first.Version.PublishNext(first.Version.Definition, first.Version.StructureFingerprint,
            first.Version.Conditions, "reviewer", ConfirmedAt.AddSeconds(1));
        await Assert.ThrowsAnyAsync<IOException>(() => Registry().PublishAsync(next, Assert.Single(first.Bindings)));
        Assert.Equal(bytes, File.ReadAllBytes(versionFile));
        Assert.Equal(orphan, Assert.Single(Directory.GetFiles(dir, "*.tmp")));
        Assert.Equal(1, (await Registry().LoadAsync(Owner, id))!.Version.Number);

        Directory.Delete(obstruction);
        await Registry().PublishAsync(next, Assert.Single(first.Bindings));
        Assert.Equal(2, (await Registry().LoadAsync(Owner, id))!.Version.Number);
    }

    [Fact]
    public async Task CancellationAndInvalidStorageDoNotSilentlyReplaceAnApprovedVersion()
    {
        var request = Request(Document());
        var first = await ApproveAsync(request);
        var id = first.Version.TemplateId;
        var versionFile = Directory.GetFiles(_storage.RootDirectory, "version-0000000001.json", SearchOption.AllDirectories).Single();
        var bytes = File.ReadAllBytes(versionFile);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Registry().SaveBindingAsync(Owner, id, 1,
            Assert.Single(first.Bindings), cancellation.Token));
        Assert.Equal(bytes, File.ReadAllBytes(versionFile));

        var second = first.Version.PublishNext(first.Version.Definition, first.Version.StructureFingerprint,
            first.Version.Conditions, "reviewer", ConfirmedAt.AddSeconds(1));
        await Registry().PublishAsync(second, Assert.Single(first.Bindings));
        var secondFile = Directory.GetFiles(_storage.RootDirectory, "version-0000000002.json", SearchOption.AllDirectories).Single();
        File.WriteAllText(secondFile, "{");
        await Assert.ThrowsAsync<InvalidDataException>(() => Registry().LoadAsync(Owner, id));
        Assert.Equal(1, (await Registry().LoadAsync(Owner, id, 1))!.Version.Number);
        await Assert.ThrowsAsync<InvalidDataException>(() => Registry().SaveBindingAsync(Owner, id, 2,
            Assert.Single(first.Bindings)));
        Assert.Equal("{", File.ReadAllText(secondFile));
    }

    private async Task<TemplateRegistration> ApproveAsync(TemplateLearningRequest request) =>
        await Service().ApproveAsync(request, Definition(request, Field(Entry)),
            new Dictionary<string, FieldCondition>(), Review(request, Entry));

    private JsonTemplateRegistry Registry() => new(_storage);

    private TemplateLearningService Service(StubAiProvider? provider = null) => new(
        new CachedTemplateAnalysisService(new JsonTemplateAnalysisCache(_storage),
            () => provider is null ? throw new InvalidOperationException("Unexpected analysis.")
                : new AiTemplateAnalyzer(provider)), Registry());

    private static StubAiProvider Provider(TemplateDefinition definition)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter());
        return new StubAiProvider(JsonSerializer.Serialize(definition, options));
    }

    private static TemplateLearningRequest Request(SpreadsheetDocument document) =>
        new(Owner, "book", "fake-content-version", new TemplateAnalysisRequest
        {
            Document = document, TargetSheetName = "Target", ReferenceSheetNames = ["History"], AllowAiProcessing = true
        });

    private static TemplateDefinition Definition(TemplateLearningRequest request, params TemplateField[] fields) => new()
    {
        Name = "Reviewed template", TargetSheetName = request.Analysis.TargetSheetName,
        ReferenceSheetNames = request.Analysis.ReferenceSheetNames,
        Sections = [new TemplateSection { Id = "section", Name = "Section", Fields = fields }]
    };

    private static TemplateField Field(CellRange range, FieldDataType type = FieldDataType.Text,
        IReadOnlyList<TemplateEvidenceReference>? evidence = null) =>
        new() { Id = "field", Name = "Field", Range = range, DataType = type, Evidence = evidence };

    private static TemplateBindingReview Review(TemplateLearningRequest request, CellRange range, string id = "field")
    {
        TemplateSheetMapping Mapping(string sheetName)
        {
            var sheet = request.Analysis.Document.Sheets.Single(sheet => sheet.Name == sheetName);
            return new TemplateSheetMapping(sheet.UsedRange!, [new(1, 1)],
                new Dictionary<string, FieldBinding> { [id] = new(FieldBindingState.Bound, range) });
        }
        return new TemplateBindingReview(Mapping(request.Analysis.TargetSheetName),
            request.Analysis.ReferenceSheetNames.ToDictionary(name => name, Mapping), "reviewer", ConfirmedAt);
    }

    private static SpreadsheetDocument Document(string label = "Fixed label",
        string historyText = "History value", string? historyFormat = null) => new()
    {
        FileName = "synthetic.xlsx",
        Sheets =
        [
            new DocumentSheet { Name = "Target", UsedRange = Layout, Cells = [Text(1, 1, label)] },
            new DocumentSheet { Name = "History", UsedRange = Layout, Cells = [Text(1, 1, label), Text(2, 2, historyText, historyFormat)] },
            new DocumentSheet { Name = "UNSELECTED_SHEET", UsedRange = Layout, Cells = [Text(2, 2, "unselected")] },
            new DocumentSheet { Name = "HIDDEN_SHEET", UsedRange = Layout, IsHidden = true, Cells = [Text(2, 2, "hidden")] }
        ]
    };

    private static DocumentCell Text(int row, int column, string text, string? format = null) =>
        new() { Position = new(row, column), DataType = CellDataType.Text, DisplayText = text, RawValue = text,
            Style = new CellStyle { NumberFormat = format } };

    private static CellRange Range(int row, int column, int? endRow = null, int? endColumn = null) =>
        new(new(row, column), new(endRow ?? row, endColumn ?? column));

    public void Dispose()
    {
        if (Directory.Exists(_storage.RootDirectory))
            Directory.Delete(_storage.RootDirectory, recursive: true);
    }
}
