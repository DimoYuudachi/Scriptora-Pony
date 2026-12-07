using System.Text.Json;
using OjtAssistant.Application.Services.Memory;
using OjtAssistant.Application.Services.Templates;
using OjtAssistant.Core.Models.Documents;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Templates;

namespace OjtAssistant.Tests.Templates;

public sealed class GeneralizationDomainTests
{
    private static readonly MemoryScope Scope = new("user", "workspace");
    private static readonly DateTimeOffset Approval = DateTimeOffset.UnixEpoch;
    private static readonly CellRange Layout = Range(1, 1, 3, 2);
    private static readonly CellRange Entry = Range(2, 2, 2, 2);
    private static readonly CellPosition Label = new(1, 1);

    [Fact]
    public void VersionsKeepIdentityAndSnapshotApprovedLists()
    {
        var mutableFields = new List<TemplateField> { Field() };
        var definition = Definition(mutableFields);
        var first = Register(definition);
        mutableFields.Clear();
        var next = first.PublishNext(Definition([Field(range: Range(3, 2, 3, 2))]), first.StructureFingerprint,
            new Dictionary<string, FieldCondition>(), "reviewer", Approval.AddDays(1));

        Assert.Equal(first.TemplateId, next.TemplateId);
        Assert.Equal(2, next.Number);
        Assert.Equal(Entry, Assert.Single(first.Definition.GetAllFields()).Range);
        Assert.Equal("quantity", Assert.Single(next.Definition.GetAllFields()).Id);
        Assert.NotEqual(first.TemplateId, Register(first.Definition).TemplateId);
        Assert.Throws<ArgumentException>(() => first.PublishNext(Definition([Field(type: FieldDataType.Text)]),
            first.StructureFingerprint, new Dictionary<string, FieldCondition>(), "reviewer", Approval));
    }

    [Fact]
    public void RegistrationAndPublicationRejectOverlappingSlotsAndMalformedSections()
    {
        var version = Register(Definition([Field()]));
        var overlap = Definition([Field(), Field("second")]);
        var section = new TemplateSection { Id = "expense", Name = "Expense", Fields = [Field()] };
        var duplicateSection = new TemplateDefinition
        {
            Name = "Expense", TargetSheetName = "Target", Sections = [section, section]
        };
        foreach (var invalid in new[] { overlap, duplicateSection, Definition([null!]) })
        {
            Assert.Throws<ArgumentException>(() => TemplateVersion.Register(Scope, invalid,
                version.StructureFingerprint, version.Conditions, "reviewer", Approval));
            Assert.Throws<ArgumentException>(() => version.PublishNext(invalid,
                version.StructureFingerprint, version.Conditions, "reviewer", Approval));
        }
    }

    [Theory]
    [InlineData(FieldDataType.Number, double.NaN, 10d, null)]
    [InlineData(FieldDataType.Number, 0d, double.PositiveInfinity, null)]
    [InlineData(FieldDataType.Percentage, 10d, 0d, null)]
    [InlineData(FieldDataType.Text, 0d, 10d, null)]
    [InlineData(FieldDataType.Text, null, null, 0)]
    [InlineData(FieldDataType.Number, null, null, 5)]
    public void RegistrationAndPublicationRejectInvalidFieldConstraints(
        FieldDataType type, double? min, double? max, int? length)
    {
        var current = Register(Definition([Field(type: type)]));
        var invalid = Definition([new TemplateField { Id = "quantity", Name = "Quantity",
            Range = Entry, DataType = type, MinValue = min, MaxValue = max, MaxLength = length }]);
        Assert.Throws<ArgumentException>(() => TemplateVersion.Register(Scope, invalid,
            current.StructureFingerprint, current.Conditions, "reviewer", Approval));
        Assert.Throws<ArgumentException>(() => current.PublishNext(invalid,
            current.StructureFingerprint, current.Conditions, "reviewer", Approval));
    }

    [Fact]
    public void RestorationRejectsForeignAndNonEarlierVersions()
    {
        var definition = Definition([Field()]);
        var first = Register(definition);
        var next = first.PublishNext(definition, first.StructureFingerprint, first.Conditions, "reviewer", Approval);
        Assert.Throws<ArgumentException>(() => next.Restore(Register(definition), "reviewer", Approval));
        Assert.Throws<ArgumentException>(() => next.Restore(next, "reviewer", Approval));
        Assert.Throws<ArgumentException>(() => first.Restore(next, "reviewer", Approval));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void BlankFixedLabelCannotBeBoundEvenInsideACompleteMerge(bool historical, bool merged)
    {
        var version = Register(Definition([Field()]));
        var slot = merged ? Range(2, 1, 2, 2) : Entry;
        var sheet = Sheet("Target", [], merges: merged ? [slot] : []);
        var fields = new Dictionary<string, FieldBinding> { ["quantity"] = new(FieldBindingState.Bound, slot) };
        var error = Assert.Throws<TemplateAnalysisException>(() => new ConfirmedTemplateBinding(
            version, "book", sheet, Layout, [Entry.Start], fields, "reviewer", Approval, historical: historical));
        Assert.Contains("fixed labels", error.Message);
    }

    [Fact]
    public void RemovedFieldIdCanOnlyReturnByRestoringItsApprovedVersion()
    {
        var first = Register(Definition([Field()]));
        var next = first.PublishNext(Definition([Field("replacement")]), first.StructureFingerprint,
            first.Conditions, "reviewer", Approval.AddDays(1));
        Assert.Throws<ArgumentException>(() => next.PublishNext(first.Definition, first.StructureFingerprint,
            first.Conditions, "reviewer", Approval.AddDays(2)));
        var restored = next.Restore(first, "reviewer", Approval.AddDays(2));
        Assert.Equal(3, restored.Number);
        Assert.Equal("quantity", Assert.Single(restored.Definition.GetAllFields()).Id);
    }

    [Fact]
    public void LayoutEvidenceCarriesFieldAndSourceCoordinates()
    {
        var evidence = new TemplateFieldEvidence("quantity", TemplateEvidenceKind.HistoricalLayout,
            "book", "Past", Entry, "content-hash");
        Assert.Equal("quantity", evidence.FieldId);
        Assert.Equal("Past", evidence.SheetName);
        Assert.Equal(Entry, evidence.Range);
        Assert.Throws<ArgumentException>(() => new TemplateFieldEvidence("", TemplateEvidenceKind.TargetLayout,
            "book", "Target", Entry, "content-hash"));
    }

    [Fact]
    public void ConditionsRejectUnknownFieldsAndCycles()
    {
        var definition = Definition([Field(), Field("other", Range(3, 2, 3, 2))]);
        Assert.Throws<ArgumentException>(() => Register(definition, new Dictionary<string, FieldCondition>
        {
            ["quantity"] = new("other", true), ["other"] = new("quantity", true)
        }));
        Assert.Throws<ArgumentException>(() => Register(definition, new Dictionary<string, FieldCondition>
        {
            ["quantity"] = new("unknown", true)
        }));
    }

    [Fact]
    public void FingerprintUsesRelativeStructureAndIgnoresHistoryValues()
    {
        var first = Sheet("Target", [Cell(1, 1, "Cafe\u0301\r\nName"), Cell(2, 2, format: "0"), Cell(3, 2, formula: "=1")]);
        var moved = Sheet("Renamed", [Cell(5, 4, formula: "=2"), Cell(4, 4, "8", format: "0"), Cell(3, 3, "Café\nName")],
            Range(3, 3, 5, 4));
        var hash = TemplateStructureFingerprint.Compute(first, Layout, [Label], [Entry]);
        Assert.Equal(hash, TemplateStructureFingerprint.Compute(moved, Range(3, 3, 5, 4), [new(3, 3)], [Range(4, 4, 4, 4)]));
        Assert.NotEqual(hash, TemplateStructureFingerprint.Compute(
            Sheet("Target", [Cell(1, 1, "Other"), Cell(2, 2, format: "0"), Cell(3, 2, formula: "=1")]), Layout, [Label], [Entry]));
        Assert.NotEqual(hash, TemplateStructureFingerprint.Compute(
            Sheet("Target", [Cell(1, 1, "Café\nName"), Cell(2, 2, format: "0%"), Cell(3, 2, formula: "=1")]), Layout, [Label], [Entry]));
    }

    [Fact]
    public void BindingReuseRequiresSameScopeIdentityVersionAndUnchangedSafeLayout()
    {
        var version = Register(Definition([Field()]));
        var sheet = Sheet("Target", [Cell(1, 1, "Quantity")]);
        var fields = new Dictionary<string, FieldBinding> { ["quantity"] = new(FieldBindingState.Bound, Entry) };
        var binding = Bind(version, sheet, fields);
        fields.Clear();

        Assert.Null(binding.Period);
        Assert.Equal(Entry, binding.Fields["quantity"].Range);
        Assert.True(binding.CanReuse(Scope, version.TemplateId, 1, "book", sheet));
        Assert.False(binding.CanReuse(Scope, version.TemplateId, 2, "book", sheet));
        Assert.False(binding.CanReuse(Scope, Guid.NewGuid(), 1, "book", sheet));
        Assert.False(binding.CanReuse(new MemoryScope("other", "workspace"), version.TemplateId, 1, "book", sheet));
        Assert.False(binding.CanReuse(Scope, version.TemplateId, 1, "copy", sheet));
        Assert.False(binding.CanReuse(Scope, version.TemplateId, 1, "book", Sheet("Target", [Cell(1, 1, "Price")])));
        Assert.False(binding.CanReuse(Scope, version.TemplateId, 1, "book",
            Sheet("Target", [Cell(1, 1, "Quantity"), Cell(2, 2, "5")])));
    }

    [Fact]
    public void FieldMappingsRejectFormulaOccupiedAndPartialMerge()
    {
        var version = Register(Definition([Field()]));
        var fields = new Dictionary<string, FieldBinding> { ["quantity"] = new(FieldBindingState.Bound, Entry) };
        Assert.Throws<TemplateAnalysisException>(() => Bind(version, Sheet("Target", [Cell(2, 2, formula: "=1")]), fields));
        Assert.Throws<TemplateAnalysisException>(() => Bind(version, Sheet("Target", [Cell(2, 2, "old")]), fields));
        var merge = Range(2, 1, 2, 2);
        var merged = Sheet("Target", [], merges: [merge]);
        Assert.Throws<TemplateAnalysisException>(() => Bind(version, merged, fields));
        fields["quantity"] = new(FieldBindingState.Bound, merge);
        Assert.Equal(merge, Bind(version, merged, fields).Fields["quantity"].Range);
    }

    [Fact]
    public void HistoricalMappingCanUseDifferentCoordinatesAndReuseAfterValueChange()
    {
        var version = Register(Definition([Field()]));
        var historicalRange = Range(3, 2, 3, 2);
        var history = new ConfirmedTemplateBinding(version, "book", Sheet("Past", [Cell(3, 2, "2")]), Layout, [],
            new Dictionary<string, FieldBinding> { ["quantity"] = new(FieldBindingState.Bound, historicalRange) },
            "reviewer", Approval, historical: true);
        Assert.NotEqual(version.Definition.GetAllFields().Single().Range, history.Fields["quantity"].Range);
        Assert.True(history.CanReuse(Scope, version.TemplateId, 1, "book", Sheet("Past", [Cell(3, 2, "3")])));
    }

    [Fact]
    public void RequiredFieldsRespectConfirmedConditionsAndMissingBindings()
    {
        var version = Register(Definition([Field()]), new Dictionary<string, FieldCondition>
        {
            ["quantity"] = new("include", false, "yes")
        });
        var available = new Dictionary<string, string?> { ["quantity"] = "0" };
        var binding = Bind(version, Sheet("Target", []),
            new Dictionary<string, FieldBinding> { ["quantity"] = new(FieldBindingState.Bound, Entry) });
        Assert.Equal(["quantity"], binding.GetPublishBlockers(new Dictionary<string, string?>(), available));
        var applies = new Dictionary<string, string?> { ["include"] = "yes" };
        Assert.Empty(binding.GetPublishBlockers(applies, available));
        Assert.Equal(["quantity"], binding.GetPublishBlockers(applies, new Dictionary<string, string?>()));
        var absent = Bind(version, Sheet("Target", []),
            new Dictionary<string, FieldBinding> { ["quantity"] = new(FieldBindingState.Absent) });
        Assert.Equal(["quantity"], absent.GetPublishBlockers(applies, available));
        Assert.Empty(absent.GetPublishBlockers(new Dictionary<string, string?> { ["include"] = "no" }, available));
    }

    [Fact]
    public void HistoryFrequencyDoesNotTreatUnobservedAsBlankOrZeroAsMissing()
    {
        var counts = FieldFillFrequency.FromObservations([(true, "0"), (true, "false"), (true, ""), (null, "x"), (false, "x")]);
        Assert.Equal(2, counts.Filled);
        Assert.Equal(3, counts.Observed);
        Assert.Equal(2, counts.Excluded);
        Assert.Equal(2d / 3, counts.Rate);
        Assert.Null(FieldFillFrequency.FromObservations([(null, null)]).Rate);
    }

    [Fact]
    public void MemoryIsolationPreservesLegacyAndDeniesOtherTemplatesAndWorkspaces()
    {
        var id = Guid.NewGuid();
        var request = new MemoryContextRequest { Scope = Scope, TaskDescription = "test", TemplateRegistrationId = id };
        var entry = new MemoryEntry { Scope = Scope, Title = "test", Content = "test",
            Status = MemoryStatus.Confirmed, Sensitivity = MemorySensitivity.Public };
        var checkpoint = new TaskCheckpoint
        {
            Scope = Scope, TaskId = "task", TaskName = "test", CurrentStage = "draft",
            TemplateId = "OJT週報:OJT_261207"
        };
        var legacy = request with { TemplateRegistrationId = null };
        var access = new MemoryAccessPolicy();

        Assert.DoesNotContain("TemplateRegistrationId", JsonSerializer.Serialize(entry));
        Assert.True(access.CanUse(entry, legacy));
        Assert.True(access.CanUse(checkpoint, legacy with { MaximumSensitivity = MemorySensitivity.Internal }));
        Assert.False(access.CanUse(entry, request));
        Assert.True(access.CanUse(entry with { TemplateRegistrationId = id }, request));
        Assert.False(access.CanUse(entry with { TemplateRegistrationId = Guid.NewGuid() }, request));
        Assert.False(access.CanUse(entry with { TemplateRegistrationId = id }, legacy));
        Assert.False(access.CanUse(entry with { TemplateRegistrationId = id,
            Scope = new MemoryScope("user", MemoryAccessPolicy.SharedWorkspaceId) }, request));
        Assert.False(access.CanUse(checkpoint, request with { MaximumSensitivity = MemorySensitivity.Internal }));
        Assert.True(access.CanUse(checkpoint with { TemplateRegistrationId = id },
            request with { MaximumSensitivity = MemorySensitivity.Internal }));
    }

    private static TemplateVersion Register(TemplateDefinition definition,
        IReadOnlyDictionary<string, FieldCondition>? conditions = null) =>
        TemplateVersion.Register(Scope, definition,
            TemplateStructureFingerprint.Compute(Sheet("Target", [Cell(1, 1, "Quantity")]), Layout, [Label],
                definition.GetAllFields().Select(field => field.Range)),
            conditions ?? new Dictionary<string, FieldCondition>(), "reviewer", Approval);

    private static ConfirmedTemplateBinding Bind(TemplateVersion version, DocumentSheet sheet,
        IReadOnlyDictionary<string, FieldBinding> fields) =>
        new(version, "book", sheet, Layout, [Label], fields, "reviewer", Approval);

    private static TemplateDefinition Definition(IReadOnlyList<TemplateField> fields) => new()
    {
        Name = "Expense", TargetSheetName = "Target",
        Sections = [new TemplateSection { Id = "expense", Name = "Expense", Fields = fields }]
    };

    private static TemplateField Field(string id = "quantity", CellRange? range = null,
        FieldDataType type = FieldDataType.Number) =>
        new() { Id = id, Name = id, Range = range ?? Entry, DataType = type, IsRequired = true };

    private static DocumentSheet Sheet(string name, IReadOnlyList<DocumentCell> cells, CellRange? used = null,
        IReadOnlyList<CellRange>? merges = null) =>
        new() { Name = name, UsedRange = used ?? Layout, Cells = cells, MergedRanges = merges ?? [] };

    private static DocumentCell Cell(int row, int column, string? text = null, string? formula = null, string? format = null) =>
        new() { Position = new(row, column), DisplayText = text ?? "", Formula = formula,
            DataType = text is null ? CellDataType.Empty : CellDataType.Text,
            Style = new CellStyle { NumberFormat = format } };

    private static CellRange Range(int row, int column, int endRow, int endColumn) =>
        new(new(row, column), new(endRow, endColumn));
}
