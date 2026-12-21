using System.Text.Json;
using System.Text.Json.Serialization;
using OjtAssistant.Application.Services.Templates;
using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.AI;
using OjtAssistant.Core.Models.Documents;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Infrastructure.Storage.Memory;
using OjtAssistant.Infrastructure.Storage.Templates;
using OjtAssistant.Core.Models.Templates;
using Xunit;

namespace OjtAssistant.Tests.Templates;

public sealed class AiTemplateAnalyzerTests
{
    /// <summary>
    /// テスト用スプレッドシートを生成する
    /// </summary>
    private static SpreadsheetDocument CreateDocument()
    {
        return new SpreadsheetDocument
        {
            FileName = "private-file.xlsx",

            Sheets = new[]
            {
                new DocumentSheet
                {
                    Name = "Target",

                    UsedRange = CreateRange(1, 1, 6, 4),

                    Cells = new[]
                    {
                        CreateTextCell(1, 1, "業務報告書"),

                        CreateTextCell(2, 1, "作業内容"),

                        CreateEmptyCell(2, 2),

                        CreateEmptyCell(2, 3),

                        CreateTextCell(3, 1, "計算結果"),

                        new DocumentCell
                        {
                            Position = new CellPosition(3, 2),

                            DataType = CellDataType.Number,

                            RawValue = "10",

                            Formula = "SUM(B5:B6)"
                        },

                        CreateTextCell(4, 1, "備考"),

                        CreateEmptyCell(4, 2)
                    },

                    MergedRanges = new[]
                    {
                        CreateRange(4, 2, 4, 4)
                    }
                },

                new DocumentSheet
                {
                    Name = "History",

                    Cells = new[]
                    {
                        CreateTextCell(
                            1, 1, "REFERENCE_CONTENT")
                    }
                },

                new DocumentSheet
                {
                    Name = "Private",

                    Cells = new[]
                    {
                        CreateTextCell(
                            1, 1, "PRIVATE_CONTENT")
                    }
                },

                new DocumentSheet
                {
                    Name = "Hidden",

                    IsHidden = true,

                    Cells = new[]
                    {
                        CreateTextCell(
                            1, 1, "HIDDEN_CONTENT")
                    }
                }
            }
        };
    }

    private static TemplateAnalysisRequest CreateRequest(
        bool allowAiProcessing = true,
        string targetSheet = "Target",
        string[]? referenceSheets = null)
    {
        return new TemplateAnalysisRequest
        {
            Document = CreateDocument(),

            TargetSheetName = targetSheet,

            ReferenceSheetNames =
                referenceSheets ?? new[] { "History" },

            AllowAiProcessing = allowAiProcessing
        };
    }

    private static CellRange CreateRange(
        int startRow,
        int startColumn,
        int endRow,
        int endColumn)
    {
        return new CellRange(
            new CellPosition(startRow, startColumn),

            new CellPosition(endRow, endColumn));
    }

    private static DocumentCell CreateTextCell(
        int row,
        int column,
        string text)
    {
        return new DocumentCell
        {
            Position = new CellPosition(row, column),

            DataType = CellDataType.Text,

            RawValue = text,

            DisplayText = text
        };
    }

    private static DocumentCell CreateEmptyCell(
        int row,
        int column)
    {
        return new DocumentCell
        {
            Position = new CellPosition(row, column),

            DataType = CellDataType.Empty,

            Style = new CellStyle
            {
                HasBorder = true
            }
        };
    }

    private static TemplateField CreateField(
        string id,
        int startRow,
        int startColumn,
        int endRow,
        int endColumn)
    {
        return new TemplateField
        {
            Id = id,

            Name = "入力項目",

            Range = CreateRange(
                startRow,
                startColumn,
                endRow,
                endColumn),

            DataType = FieldDataType.Text
        };
    }

    /// <summary>
    /// AIの応答JSONを生成する
    /// </summary>
    private static string CreateResponse(
        TemplateField[]? fields = null,
        string targetSheet = "Target",
        string[]? referenceSheets = null)
    {
        var definition = new TemplateDefinition
        {
            Name = "業務報告書",

            TargetSheetName = targetSheet,

            ReferenceSheetNames =
                referenceSheets ?? new[] { "History" },

            Sections = new[]
            {
                new TemplateSection
                {
                    Id = "section1",

                    Name = "作業報告",

                    Fields = fields ?? new[]
                    {
                        CreateField("field1", 2, 2, 2, 2)
                    }
                }
            }
        };

        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy =
                JsonNamingPolicy.CamelCase
        };

        options.Converters.Add(
            new JsonStringEnumConverter());

        return JsonSerializer.Serialize(
            definition,
            options);
    }

    [Fact]
    public async Task StructureBatchesPreserveLongCellIntervalsWithoutBreakingSurrogatePairs()
    {
        string root = NewCacheDirectory();
        const int prefixLength = 2000;
        string text = new string('a', prefixLength) + "📘" + new string('b', 2002) + "末尾";
        var provider = new StructureBatchProvider(longText: true);
        var request = CreateRequest(referenceSheets: []) with
        {
            Document = new SpreadsheetDocument
            {
                FileName = "text.xlsx",
                Sheets = [new() { Name = "Target", UsedRange = CreateRange(1, 1, 1, 1), Cells = [CreateTextCell(1, 1, text)] }]
            }
        };
        var cache = new JsonTemplateAnalysisCache(new MemoryStorageOptions { RootDirectory = root });
        var service = new CachedTemplateAnalysisService(cache, () => new AiTemplateAnalyzer(provider));
        try
        {
            var scope = new MemoryScope("user", "workspace");
            await service.AnalyzeAsync(scope, request);
            Assert.True(provider.Fragments.Count > 2);
            int offset = 0;
            foreach (var fragment in provider.Fragments)
            {
                Assert.Equal(offset, fragment.Offset);
                Assert.Equal(text.Substring(offset, fragment.Text.Length), fragment.Text);
                offset += fragment.Text.Length;
            }
            Assert.Equal(text.Length, offset);
            Assert.True((await service.AnalyzeAsync(scope, request)).IsRestored);
            Assert.Equal(provider.Fragments.Count, provider.Calls);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public async Task AnalyzeAsync_ReturnsValidTemplate()
    {
        var provider = new StubAiProvider(
            CreateResponse());

        var analyzer = new AiTemplateAnalyzer(provider);

        var result = await analyzer.AnalyzeAsync(
            CreateRequest());

        Assert.Equal("Target", result.TargetSheetName);

        var field = Assert.Single(
            result.GetAllFields());

        Assert.Equal("field1", field.Id);

        Assert.Equal(
            new CellPosition(2, 2),
            field.Range.Start);

        Assert.Equal(1, provider.CallCount);
    }

    [Fact]
    public async Task InvalidStructuralEvidenceGetsOneCorrectionAndValidCoordinatesAreRetained()
    {
        string Response(CellRange evidence) => CreateResponse(fields:
        [
            new()
            {
                Id = "field", Name = "Field", Range = CreateRange(2, 2, 2, 2),
                Evidence = [new(TemplateEvidenceKind.TargetLayout, "Target", evidence)]
            }
        ]);
        var bad = Response(CreateRange(1, 1, 2, 1));
        var good = Response(CreateRange(1, 1, 1, 1));
        var provider = new SequenceProvider(bad, good);
        var request = CreateRequest() with { StructureOnlyReferences = true };
        var result = await new AiTemplateAnalyzer(provider).AnalyzeAsync(request);
        Assert.Equal(CreateRange(1, 1, 1, 1), Assert.Single(Assert.Single(result.GetAllFields()).Evidence!).Range);
        Assert.Equal(2, provider.Calls);

        var invalid = new SequenceProvider(bad, bad);
        await Assert.ThrowsAsync<TemplateAnalysisException>(() => new AiTemplateAnalyzer(invalid).AnalyzeAsync(request));
        Assert.Equal(2, invalid.Calls);
    }

    private sealed class SequenceProvider(params string[] replies) : IAiProvider
    {
        public int Calls { get; private set; }
        public Task<AiResponse> GenerateAsync(AiRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AiResponse { Content = replies[Calls++] });
    }

    [Fact]
    public async Task AnalyzeAsync_RequiresPermission()
    {
        var provider = new StubAiProvider(
            CreateResponse());

        var analyzer = new AiTemplateAnalyzer(provider);

        await Assert.ThrowsAsync<
            TemplateAnalysisException>(
                () => analyzer.AnalyzeAsync(
                    CreateRequest(
                        allowAiProcessing: false)));

        Assert.Equal(0, provider.CallCount);
    }

    [Fact]
    public async Task StructureOnlyUsesTargetHeadersWithoutDisclosingHistoricalAnswers()
    {
        var provider = new StubAiProvider(CreateResponse());
        await new AiTemplateAnalyzer(provider).AnalyzeAsync(CreateRequest() with { StructureOnlyReferences = true });
        var messages = provider.LastRequest!.Messages;
        Assert.Contains("行見出しと列見出し", messages.First().Content);
        Assert.Contains("用途を断定しない", messages.First().Content);
        Assert.Contains("作業内容", messages.Last().Content);
        Assert.DoesNotContain("REFERENCE_CONTENT", messages.Last().Content);
        Assert.DoesNotContain("PRIVATE_CONTENT", messages.Last().Content);
    }

    [Fact]
    public async Task AnalyzeAsync_ExcludesUnselectedData()
    {
        var provider = new StubAiProvider(
            CreateResponse());

        var analyzer = new AiTemplateAnalyzer(provider);

        await analyzer.AnalyzeAsync(CreateRequest());

        Assert.NotNull(provider.LastRequest);

        string prompt = string.Join(
            "\n",
            provider.LastRequest!.Messages
                .Select(message => message.Content));

        Assert.Contains("REFERENCE_CONTENT", prompt);

        Assert.DoesNotContain("PRIVATE_CONTENT", prompt);

        Assert.DoesNotContain("HIDDEN_CONTENT", prompt);

        Assert.DoesNotContain("private-file.xlsx", prompt);

        Assert.DoesNotContain("SUM(B5:B6)", prompt);
    }

    [Fact]
    public async Task AnalyzeAsync_RejectsHiddenSheet()
    {
        var provider = new StubAiProvider(
            CreateResponse());

        var analyzer = new AiTemplateAnalyzer(provider);

        await Assert.ThrowsAsync<
            TemplateAnalysisException>(
                () => analyzer.AnalyzeAsync(
                    CreateRequest(
                        targetSheet: "Hidden")));

        Assert.Equal(0, provider.CallCount);
    }

    [Fact]
    public async Task AnalyzeAsync_RejectsMissingSheet()
    {
        var provider = new StubAiProvider(
            CreateResponse());

        var analyzer = new AiTemplateAnalyzer(provider);

        await Assert.ThrowsAsync<
            TemplateAnalysisException>(
                () => analyzer.AnalyzeAsync(
                    CreateRequest(
                        targetSheet: "Unknown")));

        Assert.Equal(0, provider.CallCount);
    }

    [Fact]
    public async Task AnalyzeAsync_RejectsInvalidJson()
    {
        var provider = new StubAiProvider(
            "Invalid JSON");

        var analyzer = new AiTemplateAnalyzer(provider);

        await Assert.ThrowsAsync<
            TemplateAnalysisException>(
                () => analyzer.AnalyzeAsync(
                    CreateRequest()));
    }

    [Fact]
    public async Task AnalyzeAsync_RejectsChangedTarget()
    {
        var provider = new StubAiProvider(
            CreateResponse(
                targetSheet: "Private"));

        var analyzer = new AiTemplateAnalyzer(provider);

        await Assert.ThrowsAsync<
            TemplateAnalysisException>(
                () => analyzer.AnalyzeAsync(
                    CreateRequest()));
    }

    [Fact]
    public async Task AnalyzeAsync_RejectsChangedReferences()
    {
        var provider = new StubAiProvider(
            CreateResponse(
                referenceSheets: new[]
                {
                    "History",
                    "Private"
                }));

        var analyzer = new AiTemplateAnalyzer(provider);

        await Assert.ThrowsAsync<
            TemplateAnalysisException>(
                () => analyzer.AnalyzeAsync(
                    CreateRequest()));
    }

    [Fact]
    public async Task AnalyzeAsync_RejectsFormulaCell()
    {
        var provider = new StubAiProvider(
            CreateResponse(
                fields: new[]
                {
                    CreateField("field1", 3, 2, 3, 2)
                }));

        var analyzer = new AiTemplateAnalyzer(provider);

        await Assert.ThrowsAsync<
            TemplateAnalysisException>(
                () => analyzer.AnalyzeAsync(
                    CreateRequest()));
    }

    [Fact]
    public async Task AnalyzeAsync_RejectsExistingValue()
    {
        var provider = new StubAiProvider(
            CreateResponse(
                fields: new[]
                {
                    CreateField("field1", 1, 1, 1, 1)
                }));

        var analyzer = new AiTemplateAnalyzer(provider);

        await Assert.ThrowsAsync<
            TemplateAnalysisException>(
                () => analyzer.AnalyzeAsync(
                    CreateRequest()));
    }

    [Fact]
    public async Task AnalyzeAsync_RejectsOutsideRange()
    {
        var provider = new StubAiProvider(
            CreateResponse(
                fields: new[]
                {
                    CreateField("field1", 100, 100, 100, 100)
                }));

        var analyzer = new AiTemplateAnalyzer(provider);

        await Assert.ThrowsAsync<
            TemplateAnalysisException>(
                () => analyzer.AnalyzeAsync(
                    CreateRequest()));
    }

    [Fact]
    public async Task AnalyzeAsync_RejectsOverlappingFields()
    {
        var provider = new StubAiProvider(
            CreateResponse(
                fields: new[]
                {
                    CreateField("field1", 2, 2, 2, 2),

                    CreateField("field2", 2, 2, 2, 2)
                }));

        var analyzer = new AiTemplateAnalyzer(provider);

        await Assert.ThrowsAsync<
            TemplateAnalysisException>(
                () => analyzer.AnalyzeAsync(
                    CreateRequest()));
    }

    [Fact]
    public async Task AnalyzeAsync_RejectsDuplicateFieldId()
    {
        var provider = new StubAiProvider(
            CreateResponse(
                fields: new[]
                {
                    CreateField("field1", 2, 2, 2, 2),

                    CreateField("field1", 2, 3, 2, 3)
                }));

        var analyzer = new AiTemplateAnalyzer(provider);

        await Assert.ThrowsAsync<
            TemplateAnalysisException>(
                () => analyzer.AnalyzeAsync(
                    CreateRequest()));
    }

    [Fact]
    public async Task AnalyzeAsync_AcceptsMergedRange()
    {
        var provider = new StubAiProvider(
            CreateResponse(
                fields: new[]
                {
                    CreateField("field1", 4, 2, 4, 4)
                }));

        var analyzer = new AiTemplateAnalyzer(provider);

        var result = await analyzer.AnalyzeAsync(
            CreateRequest());

        var field = Assert.Single(
            result.GetAllFields());

        Assert.Equal(
            new CellPosition(4, 4),
            field.Range.End);
    }

    [Fact]
    public async Task AnalyzeAsync_RejectsPartialMergedRange()
    {
        var provider = new StubAiProvider(
            CreateResponse(
                fields: new[]
                {
                    CreateField("field1", 4, 2, 4, 3)
                }));

        var analyzer = new AiTemplateAnalyzer(provider);

        await Assert.ThrowsAsync<
            TemplateAnalysisException>(
                () => analyzer.AnalyzeAsync(
                    CreateRequest()));
    }

    [Fact]
    public async Task AnalyzeAsync_RejectsInvalidConstraints()
    {
        var field = new TemplateField
        {
            Id = "field1",

            Name = "数値入力",

            Range = CreateRange(2, 2, 2, 2),

            DataType = FieldDataType.Number,

            MinValue = 100,

            MaxValue = 10
        };

        var provider = new StubAiProvider(
            CreateResponse(
                fields: new[] { field }));

        var analyzer = new AiTemplateAnalyzer(provider);

        await Assert.ThrowsAsync<
            TemplateAnalysisException>(
                () => analyzer.AnalyzeAsync(
                    CreateRequest()));
    }

    [Fact]
    public async Task AnalyzeAsync_RejectsOversizedContext()
    {
        var provider = new StubAiProvider(
            CreateResponse());

        var analyzer = new AiTemplateAnalyzer(
            provider,
            new TemplateAnalysisOptions
            {
                MaxContextCharacters = 10
            });

        await Assert.ThrowsAsync<
            TemplateAnalysisException>(
                () => analyzer.AnalyzeAsync(
                    CreateRequest()));

        Assert.Equal(0, provider.CallCount);
    }

    [Fact]
    public async Task AnalyzeAsync_SupportsCancellation()
    {
        var provider = new StubAiProvider(
            CreateResponse());

        var analyzer = new AiTemplateAnalyzer(provider);

        using var cts = new CancellationTokenSource();

        cts.Cancel();

        await Assert.ThrowsAnyAsync<
            OperationCanceledException>(
                () => analyzer.AnalyzeAsync(
                    CreateRequest(),
                    cts.Token));

        Assert.Equal(0, provider.CallCount);
    }
    private static CachedTemplateAnalysisService CreateCachedService(
        string root, StubAiProvider provider)
    {
        return new CachedTemplateAnalysisService(
            new JsonTemplateAnalysisCache(new MemoryStorageOptions
            {
                RootDirectory = root
            }),
            () => new AiTemplateAnalyzer(provider));
    }

    private static string NewCacheDirectory() => Path.Combine(
        Path.GetTempPath(), "OjtAssistantTests", Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task StructureBatchesCoverAllRowsAndRestoreEmptyAndNonemptyResults()
    {
        string root = NewCacheDirectory();
        var scope = new MemoryScope("user", "workspace");
        var provider = new StructureBatchProvider();
        var rows = Enumerable.Range(1, 3100).ToArray();
        var target = new DocumentSheet
        {
            Name = "Target", UsedRange = CreateRange(1, 1, rows.Length, 4),
            Cells = rows.Select(row => CreateEmptyCell(row, 2)).ToArray(),
            MergedRanges = [CreateRange(1549, 1, 1552, 1), .. rows.Select(row => CreateRange(row, 3, row, 4))]
        };
        var request = CreateRequest(referenceSheets: []) with
        {
            Document = new SpreadsheetDocument { FileName = "large.xlsx", Sheets = [target] }
        };
        CachedTemplateAnalysisService Create() => new(new JsonTemplateAnalysisCache(new MemoryStorageOptions
            { RootDirectory = root }), () => new AiTemplateAnalyzer(provider));
        try
        {
            var first = await Create().AnalyzeAsync(scope, request);
            Assert.False(first.IsRestored);
            Assert.Equal(rows, provider.Rows.Order().ToArray());
            Assert.True(provider.Calls > 1);
            Assert.Equal(rows.Where(row => row % 4 == 0 && row <= 2300), first.Definition.GetAllFields()
                .Select(field => field.Range.Start.Row).Order());
            Assert.Equal(3101, provider.Merges);
            int calls = provider.Calls;
            var warm = await Create().AnalyzeAsync(scope, request);
            Assert.True(warm.IsRestored);
            Assert.Equal(calls, provider.Calls);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    private sealed class StructureBatchProvider(bool longText = false) : IAiProvider
    {
        public List<int> Rows { get; } = [];
        public List<(int Offset, string Text)> Fragments { get; } = [];
        public int Calls { get; private set; }
        public int Merges { get; private set; }

        public Task<AiResponse> GenerateAsync(AiRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;
            using var json = JsonDocument.Parse(request.Messages[^1].Content);
            var target = json.RootElement.GetProperty("spreadsheet").GetProperty("targetSheet");
            Merges += target.GetProperty("mergedRanges").GetArrayLength();
            if (longText)
            {
                var cell = target.GetProperty("cells").EnumerateArray().Single();
                Fragments.Add((cell.GetProperty("textOffset").GetInt32(), cell.GetProperty("text").GetString()!));
                return Task.FromResult(new AiResponse { Content = CreateResponse(fields: [], referenceSheets: []) });
            }
            var rows = target.GetProperty("cells").EnumerateArray().Select(cell => cell.GetProperty("r").GetInt32()).ToArray();
            Rows.AddRange(rows);
            var fields = rows.Where(row => row % 4 == 0 && row <= 2300)
                .Select(row => CreateField($"row-{row}", row, 2, row, 2)).ToArray();
            return Task.FromResult(new AiResponse { Content = CreateResponse(fields: fields, referenceSheets: []) });
        }
    }

    [Fact]
    public async Task CachedAnalysis_RestoresFromDiskWithoutCreatingProvider()
    {
        var root = NewCacheDirectory();
        var scope = new MemoryScope("user1", "workspace1");
        var request = CreateRequest();
        try
        {
            var provider = new StubAiProvider(CreateResponse());
            var first = await CreateCachedService(root, provider).AnalyzeAsync(scope, request);
            Assert.False(first.IsRestored);
            Assert.Equal(1, provider.CallCount);
            Assert.Single(Directory.GetFiles(root, "*.json", SearchOption.AllDirectories));

            // 新しいサービスとストレージを生成し、AIを生成せず復元できることを確認する。
            var reopened = new CachedTemplateAnalysisService(
                new JsonTemplateAnalysisCache(new MemoryStorageOptions { RootDirectory = root }),
                () => throw new InvalidOperationException("AIを呼び出してはいけません。"));
            var second = await reopened.AnalyzeAsync(scope, request);
            Assert.True(second.IsRestored);
            Assert.Equal(first.Definition.Name, second.Definition.Name);
            Assert.Equal(first.Definition.TargetSheetName, second.Definition.TargetSheetName);
            var field = Assert.Single(second.Definition.GetAllFields());
            Assert.Equal("field1", field.Id);
            Assert.Equal(new CellPosition(2, 2), field.Range.Start);
            Assert.Equal(new CellPosition(2, 2), field.Range.End);
            Assert.Equal(FieldDataType.Text, field.DataType);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public async Task CachedAnalysis_ForceReplacesSavedDefinition()
    {
        var root = NewCacheDirectory();
        var scope = new MemoryScope("user1", "workspace1");
        var request = CreateRequest();
        try
        {
            var original = new StubAiProvider(CreateResponse());
            await CreateCachedService(root, original).AnalyzeAsync(scope, request);
            var changed = new StubAiProvider(CreateResponse(
                fields: new[] { CreateField("updated", 2, 3, 2, 3) }));
            var refreshed = await CreateCachedService(root, changed).AnalyzeAsync(scope, request, force: true);
            Assert.False(refreshed.IsRestored);
            Assert.Equal(1, changed.CallCount);
            var restored = await CreateCachedService(root, original).AnalyzeAsync(scope, request);
            Assert.True(restored.IsRestored);
            Assert.Equal("updated", Assert.Single(restored.Definition.GetAllFields()).Id);
            Assert.Equal(new CellPosition(2, 3), Assert.Single(restored.Definition.GetAllFields()).Range.Start);
            Assert.Equal(1, original.CallCount);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("target")]
    [InlineData("reference")]
    [InlineData("instructions")]
    public async Task CachedAnalysis_AnalyzesAgainWhenRelevantInputChanges(string change)
    {
        var root = NewCacheDirectory();
        var scope = new MemoryScope("user1", "workspace1");
        var original = CreateRequest();
        try
        {
            var provider = new StubAiProvider(CreateResponse());
            var service = CreateCachedService(root, provider);
            await service.AnalyzeAsync(scope, original);
            var changed = new TemplateAnalysisRequest
            {
                Document = new SpreadsheetDocument
                {
                    FileName = original.Document.FileName,
                    Sheets = original.Document.Sheets.Select(sheet =>
                        (change == "target" && sheet.Name == "Target") ||
                        (change == "reference" && sheet.Name == "History")
                        ? new DocumentSheet
                        {
                            Name = sheet.Name,
                            UsedRange = sheet.UsedRange,
                            MergedRanges = sheet.MergedRanges,
                            Cells = sheet.Cells.Select(cell => cell.Position == new CellPosition(1, 1)
                                ? CreateTextCell(1, 1, "変更された内容") : cell).ToArray()
                        } : sheet).ToArray()
                },
                TargetSheetName = original.TargetSheetName,
                ReferenceSheetNames = original.ReferenceSheetNames,
                UserInstructions = change == "instructions" ? "項目を確認してください。" : "",
                AllowAiProcessing = true
            };
            var result = await service.AnalyzeAsync(scope, changed);
            Assert.False(result.IsRestored);
            Assert.Equal(2, provider.CallCount);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public async Task CachedAnalysis_IgnoresFileNameAndUnselectedSheets()
    {
        var root = NewCacheDirectory();
        var scope = new MemoryScope("user1", "workspace1");
        var original = CreateRequest();
        try
        {
            var provider = new StubAiProvider(CreateResponse());
            var service = CreateCachedService(root, provider);
            await service.AnalyzeAsync(scope, original);
            var changed = new TemplateAnalysisRequest
            {
                Document = new SpreadsheetDocument
                {
                    FileName = "another.xlsx",
                    Sheets = original.Document.Sheets.Where(sheet => sheet.Name != "Private").ToArray()
                },
                TargetSheetName = original.TargetSheetName,
                ReferenceSheetNames = original.ReferenceSheetNames,
                AllowAiProcessing = true
            };
            Assert.True((await service.AnalyzeAsync(scope, changed)).IsRestored);
            Assert.Equal(1, provider.CallCount);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("user2", "workspace1")]
    [InlineData("user1", "workspace2")]
    public async Task CachedAnalysis_DoesNotReuseAnotherScope(string user, string workspace)
    {
        var root = NewCacheDirectory();
        try
        {
            var provider = new StubAiProvider(CreateResponse());
            var service = CreateCachedService(root, provider);
            await service.AnalyzeAsync(new MemoryScope("user1", "workspace1"), CreateRequest());
            Assert.False((await service.AnalyzeAsync(new MemoryScope(user, workspace), CreateRequest())).IsRestored);
            Assert.Equal(2, provider.CallCount);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public async Task CachedAnalysis_RepairsCorruptJson()
    {
        var root = NewCacheDirectory();
        var scope = new MemoryScope("user1", "workspace1");
        try
        {
            var provider = new StubAiProvider(CreateResponse());
            var service = CreateCachedService(root, provider);
            await service.AnalyzeAsync(scope, CreateRequest());
            var path = Assert.Single(Directory.GetFiles(root, "*.json", SearchOption.AllDirectories));
            await File.WriteAllTextAsync(path, "invalid json");
            Assert.False((await service.AnalyzeAsync(scope, CreateRequest())).IsRestored);
            Assert.True((await CreateCachedService(root, provider).AnalyzeAsync(scope, CreateRequest())).IsRestored);
            Assert.Equal(2, provider.CallCount);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public async Task CachedAnalysis_InvalidResponseDoesNotReplaceValidCache()
    {
        var root = NewCacheDirectory();
        var scope = new MemoryScope("user1", "workspace1");
        try
        {
            var provider = new StubAiProvider(CreateResponse());
            await CreateCachedService(root, provider).AnalyzeAsync(scope, CreateRequest());
            var invalid = new StubAiProvider(CreateResponse(
                fields: new[] { CreateField("occupied", 1, 1, 1, 1) }));
            await Assert.ThrowsAsync<TemplateAnalysisException>(() =>
                CreateCachedService(root, invalid).AnalyzeAsync(scope, CreateRequest(), force: true));
            var restored = await CreateCachedService(root, provider).AnalyzeAsync(scope, CreateRequest());
            Assert.True(restored.IsRestored);
            Assert.Equal("field1", Assert.Single(restored.Definition.GetAllFields()).Id);
            Assert.Equal(1, provider.CallCount);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public async Task CachedAnalysis_CanceledRequestDoesNotCreateCache()
    {
        var root = NewCacheDirectory();
        var scope = new MemoryScope("user1", "workspace1");
        var provider = new StubAiProvider(CreateResponse());
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        try
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                CreateCachedService(root, provider).AnalyzeAsync(scope, CreateRequest(),
                    cancellationToken: cancellation.Token));
            Assert.Equal(0, provider.CallCount);
            Assert.False(Directory.Exists(root));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
