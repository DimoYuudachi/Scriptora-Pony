using System.Text.Json;
using OjtAssistant.Application.Services.Templates;
using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.AI;
using OjtAssistant.Core.Models.Documents;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Templates;
using OjtAssistant.Infrastructure.Storage.Memory;
using OjtAssistant.Infrastructure.Storage.Templates;
using Xunit;

namespace OjtAssistant.Tests.Templates;

public sealed class TemplateHistoryBatchLearningTests : IDisposable
{
    private readonly MemoryStorageOptions _storage = new()
    {
        RootDirectory = Path.Combine(Path.GetTempPath(), "template-batch-tests", Guid.NewGuid().ToString("N"))
    };
    private static readonly MemoryScope Scope = new("tester", "workspace");
    private static readonly string LongText = new string('a', 1999) + "📘" + new string('b', 8000) + "末尾";

    [Theory]
    [InlineData(1999)]
    [InlineData(2000)]
    [InlineData(2001)]
    [InlineData(3999)]
    [InlineData(4000)]
    [InlineData(4001)]
    public async Task SourceIntervalsCoverEveryCharacterAtBoundaries(int size)
    {
        string text = new string('a', size - 1) + "末";
        var result = await Service(new Provider()).LearnAsync(Rows(Cell(1, text)), Guid.NewGuid());
        var sources = result.SelectMany(batch => batch.Sources).ToArray();
        Assert.Equal(text, string.Concat(sources.Select(source => source.Text)));
        Assert.All(sources, (source, index) => Assert.Equal(index * 2000, source.Offset));
    }

    [Theory]
    [InlineData(2999, 499)]
    [InlineData(3000, 500)]
    [InlineData(3001, 501)]
    public void StructureBudgetDoesNotCapTheConfirmedDefinition(int count, int fieldCount)
    {
        var request = Rows().Analysis;
        var rows = Enumerable.Range(1, count).ToArray();
        var sheet = new DocumentSheet
        {
            Name = "Target", UsedRange = new(new(1, 1), new(count, 3)),
            Cells = rows.Select(row => new DocumentCell { Position = new(row, 1) }).ToArray(),
            MergedRanges = rows.Select(row => new CellRange(new(row, 2), new(row, 3))).ToArray()
        };
        request = request with { Document = new() { FileName = "big.xlsx", Sheets = [sheet] }, ReferenceSheetNames = [] };
        var builder = new SpreadsheetContextBuilder(new() { MaxContextCharacters = int.MaxValue });
        if (count <= 3000)
            Assert.True(builder.Build(request).Length > 180000);
        else
            Assert.True(Assert.Throws<TemplateAnalysisException>(() => builder.Build(request)).CapacityExceeded);
        var definition = new TemplateDefinition
        {
            Name = "Large", TargetSheetName = "Target",
            Sections = [new() { Id = "s", Name = "Values", Fields = rows.Take(fieldCount)
                .Select(row => new TemplateField { Id = $"f{row}", Name = $"Field {row}", Range = new(new(row, 1), new(row, 1)) })
                .ToArray() }]
        };
        new TemplateDefinitionValidator().Validate(definition, request);
        Assert.Equal(fieldCount, definition.GetAllFields().Count());
    }

    [Theory]
    [InlineData("name")]
    [InlineData("draft")]
    [InlineData("bullets")]
    [InlineData("period")]
    public void SameCoordinateCannotSilentlyDiscardRules(string difference)
    {
        TemplateDefinition Definition(string change) => new()
        {
            Name = "Book", TargetSheetName = "Target",
            Sections = [new() { Id = "section", Name = "Section", Fields = [new()
            {
                Id = "field", Name = change == "name" ? "Budget" : "Cost", Range = new(new(3, 1), new(3, 1)),
                AllowHistoricalDraft = change == "draft", UseMiddleDotBullets = change == "bullets",
                OmitFinalPeriod = change == "period"
            }] }]
        };
        Assert.Throws<TemplateAnalysisException>(() => TemplateStructureBatches.Merge(
            Request("").Analysis, Definition(""), Definition(difference)));
    }

    [Fact]
    public void MatchingRangesPreserveComplementaryRulesAndAllEvidenceAcrossThreeBatches()
    {
        var range = new CellRange(new(3, 1), new(3, 1));
        TemplateDefinition Part(string sheet, string instruction) => new()
        {
            Name = "Report", TargetSheetName = "Target", GeneralInstructions = instruction,
            Sections = [new() { Id = "s", Name = "section", Description = sheet, Fields = [new()
            {
                Id = "value", Name = "Cost", Range = range, Instructions = instruction,
                Evidence = [new(TemplateEvidenceKind.HistoricalLayout, sheet, range)]
            }] }]
        };
        var request = Request("").Analysis;
        var combined = TemplateStructureBatches.Merge(request, Part("History", "Include units"), Part("Other", "Round up"));
        var result = TemplateStructureBatches.Merge(request, combined, Part("History", "Include units"));
        var field = Assert.Single(result.GetAllFields());
        Assert.Equal("Include units\nRound up", field.Instructions);
        Assert.Equal(field.Instructions, result.GeneralInstructions);
        Assert.Equal("History\nOther", Assert.Single(result.Sections).Description);
        Assert.Equal(new[] { "History", "Other" }, field.Evidence!.Select(item => item.SheetName));
    }

    [Fact]
    public async Task UnsplittableUnicodeScalarRemainsRetryableWithoutPublishingCompletion()
    {
        var id = Guid.NewGuid();
        var request = Rows(Cell(1, "📘"));
        var provider = new Provider(textLimit: 1);
        await Assert.ThrowsAsync<AiCapacityException>(() => Service(provider).LearnAsync(request, id));
        Assert.Single(provider.Calls);
        var restored = new Provider();
        var batch = Assert.Single(await Service(restored).LearnAsync(request, id));
        Assert.Single(restored.Calls);
        Assert.Equal("📘", Assert.Single(batch.Sources).Text);
    }

    private static TemplateLearningRequest Rows(params DocumentCell[] cells)
    {
        var request = Request("");
        return request with { Analysis = request.Analysis with
        {
            ReferenceSheetNames = ["History"],
            Document = new() { FileName = "test.xlsx", Sheets = [new() { Name = "Target" },
                new() { Name = "History", Cells = cells }] }
        } };
    }

    [Fact]
    public async Task MovingBatchBoundariesOnlySendsChangedSources()
    {
        var id = Guid.NewGuid();
        var rows = Enumerable.Range(2, 35).Select(i => Cell(i * 2, new string('a', 950) + i)).ToArray();
        async Task Check(int expected, params DocumentCell[] cells)
        {
            var provider = new Provider();
            var result = await Service(provider).LearnAsync(Rows(cells), id);
            Assert.Equal(cells.Length, result.Sum(batch => batch.Sources.Count));
            Assert.Equal(expected, provider.Calls.Sum(json => JsonSerializer.Deserialize<JsonElement[]>(json)!.Length));
        }
        await Check(rows.Length, rows);
        rows[1] = Cell(6, "short");
        await Check(1, rows);
        await Check(1, [.. rows, Cell(5, "insert")]);
        await Check(0, rows);
        await Check(0, rows[1..]);
    }

    [Fact]
    public async Task SingleSourceCapacityRestartsAtUnfinishedUnicodeInterval()
    {
        var id = Guid.NewGuid();
        var request = Rows(Cell(1, "ab📘xyz"));
        await Assert.ThrowsAsync<IOException>(() => Service(new Provider(failOn: 3, textLimit: 5)).LearnAsync(request, id));
        var retry = new Provider(textLimit: 5);
        var result = await Service(retry).LearnAsync(request, id);
        Assert.Single(retry.Calls);
        Assert.Equal("ab📘xyz", string.Concat(result.SelectMany(batch => batch.Sources).Select(source => source.Text)));
        Assert.Equal(new[] { 0, 2 }, result.SelectMany(batch => batch.Sources).Select(source => source.Offset));
    }

    [Fact]
    public async Task RestartRestoresSuccessfulBatchesAndReturnsExactIndependentSourceIntervals()
    {
        var template = Guid.NewGuid();
        var request = Request("example");
        var first = new Provider(failOn: 2);
        await Assert.ThrowsAsync<IOException>(() => Service(first).LearnAsync(request, template));
        Assert.Single(Directory.GetFiles(_storage.RootDirectory, "*.json", SearchOption.AllDirectories));

        var resumed = new Provider();
        var complete = await Service(resumed).LearnAsync(request, template);
        Assert.Equal(complete.Count - 1, resumed.Calls.Count);
        var sources = complete.SelectMany(batch => batch.Sources).ToArray();
        Assert.Equal(sources.Length, sources.Select(source => source.Id).Distinct().Count());
        var text = sources.Where(source => source is { SheetName: "History", Kind: TemplateLearningSourceKind.Cell, Range.Start.Row: 1 })
            .OrderBy(source => source.Offset).ToArray();
        Assert.Equal(LongText, string.Concat(text.Select(source => source.Text)));
        Assert.Equal(new[] { 0, 1999, 3999, 5999, 7999, 9999 }, text.Select(source => source.Offset));
        Assert.Contains(sources, source => source is { Kind: TemplateLearningSourceKind.Drawing, ShapeId: 8 });
        Assert.Contains(sources, source => source is { Kind: TemplateLearningSourceKind.Merge, Range.End.Column: 3 });
        Assert.Contains(sources, source => source is { Kind: TemplateLearningSourceKind.Formula, Text: "SUM(A3:A4)" });
        Assert.DoesNotContain(sources, source => source.SheetName is "Unselected" or "Target");

        var warm = new Provider();
        Assert.Equal(complete.Count, (await Service(warm).LearnAsync(request, template)).Count);
        Assert.Empty(warm.Calls);
        var edited = await Service(warm).LearnAsync(Request("edited"), template);
        Assert.Single(warm.Calls);
        Assert.Contains(edited.SelectMany(batch => batch.Sources), source => source.Text == "edited");
        Assert.DoesNotContain(edited.SelectMany(batch => batch.Sources), source => source.Text == "example");
    }

    [Fact]
    public async Task CapacitySplitSurvivesRestartAndDoesNotReplayOversizedParent()
    {
        var request = Request("example");
        Guid template = Guid.NewGuid();
        var first = new Provider(failOn: 3, batchLimit: 4);
        await Assert.ThrowsAsync<IOException>(() => Service(first).LearnAsync(request, template));
        var resumed = new Provider(batchLimit: 4);
        var result = await Service(resumed).LearnAsync(request, template);
        Assert.All(resumed.Calls, json =>
        {
            using var input = JsonDocument.Parse(json);
            Assert.InRange(input.RootElement.GetArrayLength(), 1, 4);
        });
        Assert.DoesNotContain(first.Calls[1], resumed.Calls);
        Assert.Equal(10, result.Sum(batch => batch.Sources.Count));
    }

    [Fact]
    public async Task InvalidSourceReferenceIsRetriedLocallyWithoutPublishingTheInvalidCandidate()
    {
        var provider = new Provider(invalidFirst: true);
        var complete = await Service(provider).LearnAsync(Request("example"), Guid.NewGuid());
        Assert.Equal(complete.Count + 1, provider.Calls.Count);
        Assert.Equal(2, complete[0].RequestCount);
        Assert.Empty(complete.SelectMany(batch => batch.Suggestions));
        Assert.Equal(10, complete.Sum(batch => batch.Sources.Count));
    }

    [Fact]
    public async Task SuggestionRefersToARealUnmappedSourceAndDoesNotBecomeReusableMemory()
    {
        var memory = new JsonMemoryStore(_storage);
        var provider = new Provider(suggestDrawing: true);
        var batches = await Service(provider).LearnAsync(Request("example"), Guid.NewGuid());
        var proposal = Assert.Single(batches.SelectMany(batch => batch.Suggestions));
        Assert.Null(proposal.SuggestedFieldId);
        Assert.Equal(8u, batches.SelectMany(batch => batch.Sources).Single(source => source.Id == proposal.SourceId).ShapeId);
        Assert.Null(await memory.LoadAsync(Scope));
    }

    private TemplateHistoryBatchLearning Service(Provider provider) =>
        new(new JsonTemplateLearningBatchStore(_storage), new JsonMemoryStore(_storage), () => provider);

    private static TemplateLearningRequest Request(string second) => new(Scope, "book", "file-hash",
        new TemplateAnalysisRequest
        {
            AllowAiProcessing = true, TargetSheetName = "Target", ReferenceSheetNames = ["History", "Other"],
            Document = new SpreadsheetDocument
            {
                FileName = "test.xlsx",
                Sheets =
                [
                    new() { Name = "Target" },
                    new()
                    {
                        Name = "History",
                        Cells = [Cell(1, LongText), new() { Position = new(2, 1), Formula = "SUM(A3:A4)" }],
                        MergedRanges = [new(new(1, 1), new(1, 3))], DrawingTexts = [new(8, "Note", "drawing")]
                    },
                    new() { Name = "Other", Cells = [Cell(1, second)] },
                    new() { Name = "Unselected", Cells = [Cell(1, "not selected")] }
                ]
            }
        });

    private static DocumentCell Cell(int row, string text) =>
        new() { Position = new(row, 1), DataType = CellDataType.Text, DisplayText = text };

    private sealed class Provider(int failOn = 0, bool suggestDrawing = false, int batchLimit = int.MaxValue,
        bool invalidFirst = false, int textLimit = int.MaxValue) : IAiProvider
    {
        public List<string> Calls { get; } = [];
        public Task<AiResponse> GenerateAsync(AiRequest request, CancellationToken cancellationToken = default)
        {
            string json = request.Messages[^1].Content;
            Calls.Add(json);
            if (Calls.Count == failOn) throw new IOException("Interrupted");
            using var input = JsonDocument.Parse(json);
            if (input.RootElement.GetArrayLength() > batchLimit ||
                input.RootElement[0].GetProperty("text").GetString()!.Length > textLimit) throw new AiCapacityException("Capacity");
            if (invalidFirst && Calls.Count == 1)
                return Task.FromResult(new AiResponse
                {
                    Content = """{"suggestions":[{"sourceId":"missing","kind":"FieldRule","title":"Title","content":"Value"}]}"""
                });
            var suggestions = input.RootElement.EnumerateArray()
                .Where(item => suggestDrawing && item.GetProperty("kind").GetString() == "Drawing")
                .Select(item => new { sourceId = item.GetProperty("id").GetString(), kind = "FieldRule",
                    title = "Title", content = "Guidance" });
            return Task.FromResult(new AiResponse { Content = JsonSerializer.Serialize(new { suggestions }), ModelName = "test" });
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(_storage.RootDirectory)) Directory.Delete(_storage.RootDirectory, true);
    }
}
