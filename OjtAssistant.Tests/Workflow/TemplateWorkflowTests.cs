using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using ClosedXML.Excel;
using OjtAssistant.Application.Services.Generation;
using OjtAssistant.Application.Services.Memory;
using OjtAssistant.Application.Services.Templates;
using OjtAssistant.Application.Services.Workflow;
using OjtAssistant.Application.Services.Writing;
using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.AI;
using OjtAssistant.Core.Models.Documents;
using OjtAssistant.Core.Models.Generation;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Templates;
using OjtAssistant.Core.Models.Workflow;
using OjtAssistant.Core.Models.Writing;
using OjtAssistant.Infrastructure.Excel;
using OjtAssistant.Infrastructure.Storage;
using OjtAssistant.Infrastructure.Storage.Memory;
using OjtAssistant.Infrastructure.Storage.Templates;

namespace OjtAssistant.Tests.Workflow;

public sealed class TemplateWorkflowTests : IDisposable
{
    private static readonly MemoryScope Scope = new("workflow-user", "test");
    private static readonly CellPosition Label = new(1, 1);
    private readonly string _root = Path.Combine(Path.GetTempPath(), "template-workflow", Guid.NewGuid().ToString("N"));
    private MemoryStorageOptions Options => new() { RootDirectory = Path.Combine(_root, "memory") };
    private JsonMemoryStore Store => new(Options);
    private JsonWorkflowCheckpointStore Checkpoints => new(Path.Combine(_root, "checkpoints"));
    private WorkflowRecoveryService Recovery => new(Checkpoints);
    private ITemplateRegistry Registry => new JsonTemplateRegistry(Options);
    private TemplateMemoryAccessService Access => new(Store, Registry,
        new MemoryRetriever(Store, new MemoryAccessPolicy(), new MemoryRelevanceScorer()));

    [Theory]
    [InlineData("ojt.xlsx", "OJT_261207", "D2", "D2", FieldDataType.Percentage, "67,5%", "de-DE", 0.675)]
    [InlineData("daily.xlsx", "本日", "B3", "B3", FieldDataType.Number, "2,5", "de-DE", 2.5)]
    [InlineData("goals.xlsx", "当期", "B4", "C5", FieldDataType.Text, "Reviewed", "en-US", 0)]
    [InlineData("test.xlsx", "今回", "C5", "C5", FieldDataType.Text, "=UNTRUSTED()", "en-US", 0)]
    [InlineData("expense.xlsx", "申請", "B3", "B3", FieldDataType.Number, "120.25", "en-US", 120.25)]
    public async Task FiveSyntheticWorkbooksPublishToConfirmedCellsWithoutChangingSource(string file, string sheet,
        string from, string to, FieldDataType type, string input, string culture, double expected)
    {
        var source = Fixture(file);
        var before = Hash(source);
        var range = AddressRange(from, to);
        var registration = await ApproveTemplateAsync(source, sheet, [Field("slot", type, range)]);
        var fieldId = Assert.Single(registration.Version.Definition.GetAllFields()).Id;
        var provider = new Provider();
        var workflow = Workflow(provider);
        var draft = await workflow.GenerateAsync(Selection(source, sheet, registration), Input(culture, Fact(fieldId, "fact", input)));
        Assert.Null(draft.TemplateContext!.Period);
        var value = Assert.Single(draft.Generation.Fields).Value;
        var approved = await workflow.ApproveAsync(Scope, draft.Id, 1, [new(fieldId, "fact", value)]);
        var output = Path.Combine(_root, "published.xlsx");
        var completed = await workflow.PublishAsync(Scope, draft.Id, approved.Revision, output);
        Assert.True(completed.IsCompleted);
        Assert.Equal(Hash(output), completed.PublishedOutputHash);
        Assert.Equal(before, Hash(source));

        using var original = new XLWorkbook(source);
        using var written = new XLWorkbook(output);
        var originalSheet = original.Worksheet(sheet);
        var writtenSheet = written.Worksheet(sheet);
        var cell = writtenSheet.Cell(from);
        if (type == FieldDataType.Text)
        {
            Assert.Equal(input, cell.GetString());
            Assert.False(cell.HasFormula);
        }
        else
        {
            Assert.Equal(XLDataType.Number, cell.DataType);
            Assert.Equal(expected, cell.GetDouble(), 12);
        }
        Assert.Equal(originalSheet.Cell(from).Style.NumberFormat.Format, cell.Style.NumberFormat.Format);
        Assert.Equal(originalSheet.Cell(from).Style.NumberFormat.NumberFormatId, cell.Style.NumberFormat.NumberFormatId);
        Assert.Equal(originalSheet.MergedRanges.Select(item => item.RangeAddress.ToString()),
            writtenSheet.MergedRanges.Select(item => item.RangeAddress.ToString()));
        var formulas = originalSheet.CellsUsed().Where(item => item.HasFormula).ToArray();
        Assert.All(formulas, item => Assert.Equal(item.FormulaA1,
            writtenSheet.Cell(item.Address.RowNumber, item.Address.ColumnNumber).FormulaA1));
        Assert.Equal(originalSheet.Cell("A1").GetString(), writtenSheet.Cell("A1").GetString());
        Assert.Equal(1, provider.Calls);
    }

    [Fact]
    public async Task WholeMemoGeneratesWithoutAFieldAssignmentAndLearnsTheEditedValueOnce()
    {
        var source = Fixture("expense.xlsx");
        const string sheet = "申請";
        var registration = await ApproveTemplateAsync(source, sheet, [Field("memo", FieldDataType.Text, AddressRange("B2"))]);
        var id = Assert.Single(registration.Version.Definition.GetAllFields()).Id;
        var provider = new Provider { Reply = payload =>
        {
            var fact = Assert.Single(payload.GetProperty("CurrentFacts").EnumerateArray());
            Assert.Equal(JsonValueKind.Null, fact.GetProperty("FieldId").ValueKind);
            Assert.Equal("First line\nSecond line", fact.GetProperty("Content").GetString());
            return JsonSerializer.Serialize(new { fields = new[] { new { fieldId = id, value = "Suggested", evidenceIds = Array.Empty<string>() } } });
        }};
        var workflow = Workflow(provider);
        var draft = await workflow.GenerateAsync(Selection(source, sheet, registration), Input("en-US",
            new TemplateCurrentFact(null, new GenerationFact { Id = "memo", Content = "First line\nSecond line" })));
        Assert.Equal("Suggested", Assert.Single(draft.Generation.Fields).Value);
        var approved = await workflow.ApproveAsync(Scope, draft.Id, 1, [new(id, "Edited")]);
        await workflow.PublishAsync(Scope, draft.Id, approved.Revision, Path.Combine(_root, "memo.xlsx"));
        var learner = new TemplateExportMemoryLearner(Store, Checkpoints, () => new AiMemoryExtractor(provider,
            new MemoryCandidateValidator(), MemoryProcessingMode.Local));
        var failed = new TemplateExportMemoryLearner(Store, Checkpoints, () => throw new IOException("Unavailable"));
        var publishedHash = Hash(Path.Combine(_root, "memo.xlsx"));
        await Assert.ThrowsAsync<IOException>(() => failed.LearnAsync(Scope, draft.Id));
        var learned = await learner.LearnAsync(Scope, draft.Id);
        Assert.Contains(learned.Entries, entry => entry.Evidence == "Edited");
        Assert.Equal(learned.Version, (await learner.LearnAsync(Scope, draft.Id)).Version);
        Assert.Equal(publishedHash, Hash(Path.Combine(_root, "memo.xlsx")));
    }

    [Theory]
    [InlineData("ojt.xlsx", "OJT_261207", "D2", "D2")]
    [InlineData("daily.xlsx", "本日", "B3", "B3")]
    [InlineData("goals.xlsx", "当期", "B4", "C5")]
    [InlineData("test.xlsx", "今回", "C5", "C5")]
    [InlineData("expense.xlsx", "申請", "B3", "B3")]
    public async Task CreationWorkflowPublishesOnlyEditedCellAndLearnsOnce(string file, string sheet, string from, string to)
    {
        var source = Fixture(file);
        var sourceHash = Hash(source);
        var registration = await ApproveTemplateAsync(source, sheet, [Field("entry", FieldDataType.Text, AddressRange(from, to))]);
        var field = Assert.Single(registration.Version.Definition.GetAllFields());
        var provider = new Provider { Reply = _ => """{"fields":[]}""" };
        var selection = Selection(source, sheet, registration);
        var learner = new TemplateExportMemoryLearner(Store, Checkpoints,
            () => new AiMemoryExtractor(provider, new MemoryCandidateValidator()));
        var workflow = new TemplateCreationWorkflow(selection, registration.Version, Workflow(provider), learner);
        var draft = await workflow.GenerateAsync(Scope, source, sheet, default, ["今回の内容"], "",
            MemoryProcessingMode.Local, () => { }, () => { }, default);
        Assert.NotNull(draft);
        Assert.Empty(draft.Generation.Fields);
        var output = Path.Combine(_root, "final.xlsx");
        var checkpoint = await workflow.ExportAsync(draft, [new ApprovedFieldValue
            { FieldId = field.Id, Position = field.Range.Start, Value = "Final edit" }], output, path => Assert.True(File.Exists(path)));
        await workflow.LearnExportAsync(checkpoint, []);
        await workflow.LearnExportAsync(checkpoint, []);
        Assert.Equal(2, provider.Calls);
        Assert.Equal(sourceHash, Hash(source));
        using var original = new XLWorkbook(source);
        using var written = new XLWorkbook(output);
        Assert.Equal("Final edit", written.Worksheet(sheet).Cell(from).GetString());
        foreach (var originalSheet in original.Worksheets)
        {
            var resultSheet = written.Worksheet(originalSheet.Name);
            var addresses = originalSheet.CellsUsed().Concat(resultSheet.CellsUsed()).Select(cell => cell.Address.ToString())
                .Distinct().ToArray();
            foreach (var address in addresses)
            {
                var cell = originalSheet.Cell(address!);
                if (originalSheet.Name == sheet && cell.Address.RowNumber == field.Range.Start.Row &&
                    cell.Address.ColumnNumber == field.Range.Start.Column) continue;
                var result = resultSheet.Cell(address!);
                Assert.Equal(cell.FormulaA1, result.FormulaA1);
                if (!cell.HasFormula) Assert.Equal(cell.Value, result.Value);
            }
        }
    }

    [Fact]
    public async Task NativeDateBooleanAndPrecisionRespectCultureAndFormat()
    {
        var source = NewTypedFixture();
        var sourceHash = Hash(source);
        var registered = await ApproveTemplateAsync(source, "Target",
            [Field("date", FieldDataType.Date, AddressRange("B2")), Field("bool", FieldDataType.Boolean, AddressRange("B3")),
                Field("number", FieldDataType.Number, AddressRange("B4"))]);
        var ids = registered.Version.Definition.GetAllFields().ToDictionary(field => field.Name, field => field.Id);
        var provider = new Provider();
        var workflow = Workflow(provider);
        var target = Selection(source, "Target", registered);
        var overflow = await workflow.GenerateAsync(target, Input("de-DE",
            Fact(ids["number"], "overflow", "123456789012345,6")));
        Assert.Empty(overflow.Generation.Fields);
        await Assert.ThrowsAsync<InvalidDataException>(() => workflow.ApproveAsync(Scope, overflow.Id, 1,
            [new(ids["number"], "123456789012345,6")]));

        var draft = await workflow.GenerateAsync(target, Input("de-DE",
            Fact(ids["date"], "date", "31.12.2026"), Fact(ids["bool"], "bool", "false"),
            Fact(ids["number"], "number", "1234567890123,45")));
        var approved = await workflow.ApproveAsync(Scope, draft.Id, 1,
            draft.Generation.Fields.Select(field => new TemplateReviewChoice(field.FieldId,
                Assert.Single(field.EvidenceIds), field.Value)).ToArray());
        var output = Path.Combine(_root, "typed-output.xlsx");
        await workflow.PublishAsync(Scope, draft.Id, approved.Revision, output);
        using var result = new XLWorkbook(output);
        var sheet = result.Worksheet("Target");
        Assert.Equal(new DateTime(2026, 12, 31), sheet.Cell("B2").GetDateTime());
        Assert.Equal("yyyy-mm-dd", sheet.Cell("B2").Style.NumberFormat.Format);
        Assert.Equal(XLDataType.Boolean, sheet.Cell("B3").DataType);
        Assert.False(sheet.Cell("B3").GetBoolean());
        Assert.Equal(1234567890123.45, sheet.Cell("B4").GetDouble());
        Assert.Equal("0.00", sheet.Cell("B4").Style.NumberFormat.Format);
        Assert.Equal(sourceHash, Hash(source));
    }

    [Theory]
    [InlineData("1,234", "en-US")]
    [InlineData("1.234", "de-DE")]
    [InlineData("0.00000000000000000000000000021", "en-US")]
    [InlineData("1234567890123456", "en-US")]
    public void AmbiguousGroupingAndSilentRoundingAreRejected(string value, string culture)
    {
        var field = Field("number", FieldDataType.Number, AddressRange("B4"));
        Assert.Throws<InvalidDataException>(() => TemplateCellValue.Normalize(value, field, CultureInfo.GetCultureInfo(culture)));
    }

    [Fact]
    public async Task MultiFactSummaryAndOptionalEvidenceRemainEditableUntilUserConfirms()
    {
        var source = Fixture("expense.xlsx");
        const string sheet = "申請";
        var registration = await ApproveTemplateAsync(source, sheet,
            [Field("statement", FieldDataType.Text, AddressRange("B2")), Field("qty", FieldDataType.Number, AddressRange("B3")),
                Field("price", FieldDataType.Number, AddressRange("B4"))]);
        var ids = registration.Version.Definition.GetAllFields().ToDictionary(field => field.Name, field => field.Id);
        var provider = new Provider { Reply = _ => JsonSerializer.Serialize(new
        {
            fields = new object[]
            {
                new { fieldId = ids["statement"], value = "Installation is pending; 17 items are ready.",
                    evidenceIds = new[] { "negation", "quantity", "unknown", "quantity" } },
                new { fieldId = ids["qty"], value = 17 },
                new { fieldId = ids["price"], value = "" }
            }
        }) };
        var workflow = Workflow(provider);
        var draft = await workflow.GenerateAsync(Selection(source, sheet, registration), Input("en-US",
            Fact(ids["price"], "negation", "The installation is not completed."),
            Fact(ids["qty"], "quantity", "17"), Fact(ids["price"], "price", "19")));
        var summary = Assert.Single(draft.Generation.Fields, field => field.FieldId == ids["statement"]);
        Assert.Equal("Installation is pending; 17 items are ready.", summary.Value);
        Assert.Equal(new[] { "negation", "quantity" }, summary.EvidenceIds);
        Assert.Empty(Assert.Single(draft.Generation.Fields, field => field.FieldId == ids["qty"]).EvidenceIds);
        Assert.Equal(ids["price"], Assert.Single(draft.Generation.SkippedFieldIds));
        Assert.Empty((await Checkpoints.LoadAsync(Scope, draft.Id))!.ApprovedFields);
        Assert.Equal(1, provider.Calls);
        var manual = await workflow.ApproveAsync(Scope, draft.Id, 1,
            [new(ids["statement"], "Installation is pending. I will call the supplier on Friday."),
                new(ids["price"], "23.5"), new(ids["qty"], "")]);
        Assert.Equal(2, manual.ApprovedFields.Count);
        Assert.All(manual.ApprovedFields, field => Assert.Null(field.EvidenceId));
        var output = Path.Combine(_root, "reviewed.xlsx");
        await workflow.PublishAsync(Scope, draft.Id, manual.Revision, output);
        using var workbook = new XLWorkbook(output);
        Assert.Equal("Installation is pending. I will call the supplier on Friday.", workbook.Worksheet(sheet).Cell("B2").GetString());
        Assert.True(workbook.Worksheet(sheet).Cell("B3").IsEmpty());
        Assert.Equal(23.5, workbook.Worksheet(sheet).Cell("B4").GetDouble());
    }

    [Fact]
    public async Task NoFactsSkipAiAndOptionalBlankRemainsUnwrittenButMissingRequiredBlocksPublish()
    {
        var source = Fixture("expense.xlsx");
        const string sheet = "申請";
        var registration = await ApproveTemplateAsync(source, sheet,
            [Field("required", FieldDataType.Text, AddressRange("B2"), required: true),
                Field("optional", FieldDataType.Number, AddressRange("B3"))]);
        var ids = registration.Version.Definition.GetAllFields().ToDictionary(field => field.Name, field => field.Id);
        var provider = new Provider();
        var workflow = Workflow(provider);
        var selection = Selection(source, sheet, registration);
        var empty = await workflow.GenerateAsync(selection, Input("en-US"));
        Assert.Empty(empty.Generation.Fields);
        Assert.Equal(0, provider.Calls);
        var manuallyEntered = await workflow.ApproveAsync(Scope, empty.Id, 1, [new(ids["required"], "Entered manually")]);
        await workflow.PublishAsync(Scope, empty.Id, manuallyEntered.Revision, Path.Combine(_root, "manual.xlsx"));
        Assert.Equal(0, provider.Calls);
        var missing = await workflow.GenerateAsync(selection, Input("en-US", Fact(ids["optional"], "optional", "4")));
        var reviewed = await workflow.ApproveAsync(Scope, missing.Id, 1, [new(ids["optional"], "optional", "4")]);
        var blocked = Path.Combine(_root, "blocked.xlsx");
        await Assert.ThrowsAsync<InvalidDataException>(() => workflow.PublishAsync(Scope, missing.Id, reviewed.Revision, blocked));
        Assert.False(File.Exists(blocked));

        var ready = await workflow.GenerateAsync(selection, Input("en-US", Fact(ids["required"], "required", "Confirmed")));
        var approved = await workflow.ApproveAsync(Scope, ready.Id, 1, [new(ids["required"], "required", "Confirmed")]);
        var output = Path.Combine(_root, "blank.xlsx");
        await workflow.PublishAsync(Scope, ready.Id, approved.Revision, output);
        using var result = new XLWorkbook(output);
        Assert.True(result.Worksheet(sheet).Cell("B3").IsEmpty());
    }

    [Fact]
    public async Task ChangedApprovalValueEvidenceAndTemplateVersionAreRejected()
    {
        var source = Fixture("expense.xlsx");
        const string sheet = "申請";
        var registration = await ApproveTemplateAsync(source, sheet,
            [Field("quantity", FieldDataType.Number, AddressRange("B3"))]);
        var field = Assert.Single(registration.Version.Definition.GetAllFields());
        var workflow = Workflow(new Provider());
        var draft = await workflow.GenerateAsync(Selection(source, sheet, registration),
            Input("en-US", Fact(field.Id, "first", "1"), Fact(field.Id, "second", "2")));
        var approved = await workflow.ApproveAsync(Scope, draft.Id, 1, [new(field.Id, "first", "1")]);
        var old = Assert.Single(approved.ApprovedFields);
        await Assert.ThrowsAsync<InvalidDataException>(() => Recovery.SaveReviewAsync(Scope, draft.Id, approved.Revision,
            [old with { Value = "2", EvidenceId = "second" }]));
        await Assert.ThrowsAsync<InvalidDataException>(() => Recovery.SaveReviewAsync(Scope, draft.Id, approved.Revision,
            [old with { EvidenceId = "second" }]));
        await ApproveTemplateAsync(source, sheet, [field], current: registration.Version);
        var output = Path.Combine(_root, "stale.xlsx");
        await Assert.ThrowsAsync<InvalidDataException>(() => workflow.PublishAsync(Scope, draft.Id, approved.Revision, output));
        Assert.False(File.Exists(output));
    }

    [Fact]
    public async Task ConditionsBlockUnconfirmedFieldsAndAllowOmissionWhenExplicitlyFalse()
    {
        var source = Fixture("expense.xlsx");
        const string sheet = "申請";
        var registration = await ApproveTemplateAsync(source, sheet,
            [Field("plain", FieldDataType.Text, AddressRange("B2")),
                Field("conditional", FieldDataType.Number, AddressRange("B3"), required: true)],
            conditions: new Dictionary<string, FieldCondition> { ["conditional"] = new("enabled", false, "yes") });
        var ids = registration.Version.Definition.GetAllFields().ToDictionary(field => field.Name, field => field.Id);
        var workflow = Workflow(new Provider());
        var selection = Selection(source, sheet, registration);
        var input = Input("en-US", Fact(ids["plain"], "plain", "Supplies"));
        var unknown = await workflow.GenerateAsync(selection, input);
        var unknownReview = await workflow.ApproveAsync(Scope, unknown.Id, 1, [new(ids["plain"], "plain", "Supplies")]);
        await Assert.ThrowsAsync<InvalidDataException>(() => workflow.PublishAsync(Scope, unknown.Id,
            unknownReview.Revision, Path.Combine(_root, "unknown.xlsx")));

        var inactive = await workflow.GenerateAsync(selection, input with
        {
            ConfirmedInputs = new Dictionary<string, string?> { ["enabled"] = "no" }
        });
        var approved = await workflow.ApproveAsync(Scope, inactive.Id, 1, [new(ids["plain"], "plain", "Supplies")]);
        var output = Path.Combine(_root, "inactive.xlsx");
        await workflow.PublishAsync(Scope, inactive.Id, approved.Revision, output);
        using var workbook = new XLWorkbook(output);
        Assert.True(workbook.Worksheet(sheet).Cell("B3").IsEmpty());
    }

    [Fact]
    public async Task SourceChangeAfterApprovalBlocksPublishEvenWhenTemplateLayoutStillMatches()
    {
        var source = Fixture("expense.xlsx");
        const string sheet = "申請";
        var registration = await ApproveTemplateAsync(source, sheet,
            [Field("quantity", FieldDataType.Number, AddressRange("B3"))]);
        var field = Assert.Single(registration.Version.Definition.GetAllFields());
        var workflow = Workflow(new Provider());
        var draft = await workflow.GenerateAsync(Selection(source, sheet, registration), Input("en-US", Fact(field.Id, "fact", "7")));
        var approved = await workflow.ApproveAsync(Scope, draft.Id, 1, [new(field.Id, "fact", "7")]);
        using (var workbook = new XLWorkbook(source))
        {
            workbook.Worksheet("前回申請").Cell("B3").SetValue(19);
            workbook.Save();
        }
        var output = Path.Combine(_root, "changed-source.xlsx");
        await Assert.ThrowsAsync<InvalidDataException>(() => workflow.PublishAsync(Scope, draft.Id, approved.Revision, output));
        Assert.False(File.Exists(output));
    }

    [Fact]
    public async Task HistoryStyleCanGuideSummaryWithoutReusingTheHistoricalEvent()
    {
        var source = Fixture("expense.xlsx");
        const string sheet = "申請";
        var registration = await ApproveTemplateAsync(source, sheet,
            [Field("summary", FieldDataType.Text, AddressRange("B2")), Field("quantity", FieldDataType.Number, AddressRange("B3"))]);
        var fields = registration.Version.Definition.GetAllFields().ToDictionary(field => field.Name, field => field.Id);
        var grant = await GrantStyleAsync(registration, fields["summary"]);
        var provider = new Provider { Reply = _ => JsonSerializer.Serialize(new
        {
            fields = new[] { new { fieldId = fields["summary"], value = "・Prepared five items", evidenceIds = new[] { "fact" } } }
        }) };
        var workflow = Workflow(provider);
        var selection = Selection(source, sheet, registration);
        var input = Input("en-US", Fact(fields["quantity"], "fact", "Five items were prepared."));
        var draft = await workflow.GenerateAsync(selection, input);
        Assert.Single(draft.TemplateContext!.Memory);
        using var prompt = JsonDocument.Parse(provider.Payload!);
        Assert.Contains("Use concise bullets.", prompt.RootElement.GetProperty("WritingStyle").GetRawText());
        Assert.Equal(0, prompt.RootElement.GetProperty("StableBackground").GetArrayLength());
        Assert.DoesNotContain("HISTORICAL_EVENT_CANARY", provider.Payload!);
        Assert.Equal("・Prepared five items", Assert.Single(draft.Generation.Fields).Value);
        await Access.ReviewAsync(Scope, registration.Version.TemplateId, grant.Id, grant.Revision, approved: true);
        var next = await workflow.GenerateAsync(selection, input);
        Assert.Empty(next.TemplateContext!.Memory);
        var approved = await workflow.ApproveAsync(Scope, draft.Id, 1, [new(fields["summary"], "Prepared five items.")]);
        var output = Path.Combine(_root, "style-review.xlsx");
        await workflow.PublishAsync(Scope, draft.Id, approved.Revision, output);
        using var workbook = new XLWorkbook(output);
        Assert.Equal("Prepared five items.", workbook.Worksheet(sheet).Cell("B2").GetString());
    }

    [Fact]
    public async Task StagedPublicationRecoversWithFreshServicesAndLearningCommitsOnlyOnce()
    {
        var source = Fixture("expense.xlsx");
        const string sheet = "申請";
        var registration = await ApproveTemplateAsync(source, sheet, [Field("quantity", FieldDataType.Number, AddressRange("B3"))]);
        var field = Assert.Single(registration.Version.Definition.GetAllFields());
        var provider = new Provider();
        var workflow = Workflow(provider);
        var draft = await workflow.GenerateAsync(Selection(source, sheet, registration), Input("en-US", Fact(field.Id, "fact", "7")));
        var approved = await workflow.ApproveAsync(Scope, draft.Id, 1, [new(field.Id, "8")]);
        var staged = await Documents(provider).ExportAsync(new WorkflowExportRequest
        {
            Scope = Scope, Draft = draft, ApprovedFields = approved.ApprovedFields, OutputFilePath = Path.Combine(_root, "simulate-stage.xlsx")
        });
        var destination = Path.Combine(_root, "recovered.xlsx");
        await Recovery.PrepareExportAsync(approved, destination, staged);
        File.Move(staged.OutputFilePath, destination);
        var digest = Hash(destination);
        var completed = await Workflow(provider).ResumeAsync(Scope, draft.Id);
        Assert.Equal(digest, completed.PublishedOutputHash);
        Assert.Equal(completed.Revision, (await Workflow(provider).ResumeAsync(Scope, draft.Id)).Revision);
        Assert.Equal(digest, Hash(destination));

        var learner = new TemplateExportMemoryLearner(Store, Checkpoints,
            () => new AiMemoryExtractor(provider, new MemoryCandidateValidator()));
        var first = await learner.LearnAsync(Scope, draft.Id);
        var second = await learner.LearnAsync(Scope, draft.Id);
        Assert.Equal(first.Version, second.Version);
        Assert.Single(second.Analyses);
        Assert.Equal(MemoryStatus.PendingReview, Assert.Single(second.Entries).Status);
        Assert.Equal("8", Assert.Single(second.Entries).Evidence);
        Assert.Equal(2, provider.Calls);
    }

    private async Task<MemoryEntry> GrantStyleAsync(TemplateRegistration registration, string fieldId)
    {
        const string source = "report:book:OJT_261130";
        var old = new MemoryEntry { Scope = Scope, DocumentId = "book", Title = "Style",
            Content = "Use concise bullets.", Evidence = "HISTORICAL_EVENT_CANARY", Status = MemoryStatus.Confirmed };
        var record = new MemoryAnalysisRecord { DocumentId = "book", SourceId = source, ContentHash = new string('A', 64),
            AnalyzerVersion = "legacy", EntryIds = [old.Id] };
        await Store.SaveAsync(MemorySnapshot.CreateEmpty(Scope) with { Entries = [old], Analyses = [record] }, 0, "seed");
        var id = registration.Version.TemplateId;
        var migration = new TemplateMemoryMigrationService(Store, Registry);
        var copied = await migration.ApplyAsync(new TemplateMemoryMigrationPlan(Scope, Guid.NewGuid(), id,
            registration.Version.Number, "book",
            [new LegacyMemorySelection(source, record.ContentHash, 1, old.Id, 1, fieldId, TemplateMemoryKind.WritingStyle)]));
        var entry = copied.Entries.Single(item => item.TemplateRegistrationId == id);
        var reviewed = await Access.ReviewAsync(Scope, id, entry.Id, entry.Revision, true, TemplateMemoryUse.WritingStyle);
        return reviewed.Entries.Single(item => item.Id == entry.Id);
    }

    private TemplateDocumentWorkflow Workflow(Provider provider) =>
        new(Documents(provider), new ClosedXmlSpreadsheetReader(), Learning(), Access, Recovery, Checkpoints, Store);

    private DocumentWorkflowService Documents(Provider provider) => new(
        new AiContentGenerator(provider, new GenerationPromptBuilder(), new GenerationResponseParser(), MemoryProcessingMode.Local),
        new SpreadsheetWritePlanner(), new ClosedXmlSpreadsheetWriter(), Recovery);

    private TemplateLearningService Learning() => new(
        new CachedTemplateAnalysisService(new JsonTemplateAnalysisCache(Options),
            () => throw new InvalidOperationException("Template analysis is not expected.")), Registry);

    private async Task<TemplateRegistration> ApproveTemplateAsync(string file, string target, TemplateField[] fields,
        TemplateVersion? current = null, IReadOnlyDictionary<string, FieldCondition>? conditions = null)
    {
        var document = new ClosedXmlSpreadsheetReader().Read(file);
        var sheet = document.Sheets.Single(item => item.Name == target);
        var request = new TemplateLearningRequest(Scope, "book", Hash(file), new TemplateAnalysisRequest
        {
            Document = document, TargetSheetName = target
        });
        var definition = new TemplateDefinition
        {
            Name = "Template", TargetSheetName = target, Sections =
                [new TemplateSection { Id = "values", Name = "Values", Fields = fields }]
        };
        var mapping = new TemplateSheetMapping(sheet.UsedRange!, [Label],
            fields.ToDictionary(field => field.Id, field => new FieldBinding(FieldBindingState.Bound, field.Range)));
        return await Learning().ApproveAsync(request, definition, conditions ?? new Dictionary<string, FieldCondition>(),
            new TemplateBindingReview(mapping, new Dictionary<string, TemplateSheetMapping>(), "tester", DateTimeOffset.UtcNow),
            current?.TemplateId, current?.Number ?? 0);
    }

    private static TemplateField Field(string id, FieldDataType type, CellRange range, bool required = false) =>
        new() { Id = id, Name = id, Range = range, DataType = type, IsRequired = required };

    private static TemplateDocumentSelection Selection(string path, string sheet, TemplateRegistration registration) =>
        new(Scope, registration.Version.TemplateId, "book", path, sheet, [], null);

    private static TemplateDocumentInput Input(string culture, params TemplateCurrentFact[] facts) =>
        new(facts, new Dictionary<string, string?>(), culture, MemoryProcessingMode.Local, MemorySensitivity.Internal);

    private static TemplateCurrentFact Fact(string field, string id, string value) =>
        new(field, new GenerationFact { Id = id, Content = value });

    private string Fixture(string file)
    {
        Directory.CreateDirectory(_root);
        var destination = Path.Combine(_root, file);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "TestData", "TemplateLearning", file), destination);
        return destination;
    }

    private string NewTypedFixture()
    {
        Directory.CreateDirectory(_root);
        string path = Path.Combine(_root, "types.xlsx");
        using var book = new XLWorkbook();
        var sheet = book.AddWorksheet("Target");
        sheet.Cell("A1").SetValue("Fixed");
        sheet.Cell("A2").SetValue("Date");
        sheet.Cell("A3").SetValue("Flag");
        sheet.Cell("A4").SetValue("Number");
        sheet.Cell("B2").Style.NumberFormat.SetFormat("yyyy-mm-dd");
        sheet.Cell("B3").Style.Border.SetBottomBorder(XLBorderStyleValues.Thin);
        sheet.Cell("B4").Style.NumberFormat.SetFormat("0.00");
        book.SaveAs(path);
        return path;
    }

    private static string Hash(string file) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));

    private static CellRange AddressRange(string start, string? end = null)
    {
        static CellPosition Cell(string address) =>
            new(int.Parse(address[1..], CultureInfo.InvariantCulture), address[0] - 'A' + 1);
        return new CellRange(Cell(start), Cell(end ?? start));
    }

    private sealed class Provider : IAiProvider
    {
        public int Calls { get; private set; }
        public string? Payload { get; private set; }
        public Func<JsonElement, string>? Reply { get; init; }

        public Task<AiResponse> GenerateAsync(AiRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;
            Payload = request.Messages.Last().Content;
            using var parsed = JsonDocument.Parse(Payload);
            var payload = parsed.RootElement;
            string content;
            if (payload.ValueKind == JsonValueKind.Array)
                content = JsonSerializer.Serialize(new { candidates = payload.EnumerateArray().Select(field => new
                {
                    fieldId = field.GetProperty("fieldId").GetString(),
                    kind = "HistoricalEvent", title = "Export", content = "A historical value"
                }) });
            else
                content = Reply?.Invoke(payload) ?? JsonSerializer.Serialize(new
                {
                    fields = payload.GetProperty("CurrentFacts").EnumerateArray().GroupBy(field => field.GetProperty("FieldId").GetString())
                        .Select(group => group.First()).Select(fact => new
                        {
                            fieldId = fact.GetProperty("FieldId").GetString(),
                            value = fact.GetProperty("Content").GetString(),
                            evidenceIds = new[] { fact.GetProperty("Id").GetString() }
                        })
                });
            return Task.FromResult(new AiResponse { Content = content });
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }
}
