using System.Text.Json;
using OjtAssistant.Application.Services.Generation;
using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.AI;
using OjtAssistant.Core.Models.Documents;
using OjtAssistant.Core.Models.Generation;
using OjtAssistant.Core.Models.History;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Templates;
using Xunit;

namespace OjtAssistant.Tests.Generation;

public sealed class ContentGenerationTests
{
    private readonly GenerationPromptBuilder
        _builder = new();

    private readonly GenerationResponseParser
        _parser = new();

    private readonly MemoryScope _scope =
        new("user001", "workspace");

    private static TemplateDefinition CreateTemplate()
    {
        return new TemplateDefinition
        {
            Name = "テストテンプレート",

            DocumentType = "report",

            TargetSheetName = "Current",

            Sections = new[]
            {
                new TemplateSection
                {
                    Id = "section001",

                    Name = "業務報告",

                    Fields = new[]
                    {
                        new TemplateField
                        {
                            Id = "achievement",

                            Name = "成果",

                            Range = new CellRange(
                                new CellPosition(2, 3),
                                new CellPosition(2, 3))
                        },

                        new TemplateField
                        {
                            Id = "issue",

                            Name = "課題",

                            Range = new CellRange(
                                new CellPosition(2, 4),
                                new CellPosition(2, 4))
                        }
                    }
                }
            }
        };
    }

    private ContentGenerationRequest CreateRequest()
    {
        return new ContentGenerationRequest
        {
            Scope = _scope,

            TemplateId = "template001",

            Template = CreateTemplate(),

            TargetDate = new DateOnly(2026, 12, 1),

            MaximumSensitivity =
                MemorySensitivity.Internal,

            TargetFieldIds = new[]
            {
                "achievement",
                "issue"
            },

            Facts = new[]
            {
                new GenerationFact
                {
                    Id = "fact001",

                    Content = "SQLを学習した。"
                }
            }
        };
    }

    private static HashSet<string> AllowedFields()
    {
        return new HashSet<string>
        {
            "achievement",
            "issue"
        };
    }

    private static HashSet<string> AllowedEvidence()
    {
        return new HashSet<string>
        {
            "fact001"
        };
    }

    private const string ValidResponse = """
        {
          "fields": [
            {
              "fieldId": "achievement",
              "value": "SQLに関する学習を実施した。",
              "evidenceIds": ["fact001"],
              "reason": "今回の作業事実に基づく。"
            }
          ]
        }
        """;

    [Fact]
    public void BuildUserPrompt_ReturnsValidJson()
    {
        var prompt = _builder.BuildUserPrompt(
            CreateRequest());

        using var document =
            JsonDocument.Parse(prompt);

        Assert.Equal(
            "generate_document_content",
            document.RootElement
                .GetProperty("task")
                .GetString());
    }

    [Fact]
    public void BuildUserPrompt_IncludesCurrentFacts()
    {
        var prompt = _builder.BuildUserPrompt(
            CreateRequest());

        Assert.Contains("fact001", prompt);

        Assert.Contains("SQLを学習した。", prompt);
    }

    [Fact]
    public void BuildUserPrompt_ExcludesUserIdentifier()
    {
        var prompt = _builder.BuildUserPrompt(
            CreateRequest());

        Assert.DoesNotContain("user001", prompt);
    }

    [Fact]
    public void BuildUserPrompt_RejectsUnknownField()
    {
        var request = CreateRequest() with
        {
            TargetFieldIds = new[] { "unknown" }
        };

        Assert.Throws<InvalidDataException>(
            () => _builder.BuildUserPrompt(request));
    }

    [Fact]
    public void BuildUserPrompt_RejectsEmptyTargetFields()
    {
        var request = CreateRequest() with
        {
            TargetFieldIds = Array.Empty<string>()
        };

        Assert.Throws<InvalidDataException>(
            () => _builder.BuildUserPrompt(request));
    }

    [Fact]
    public void BuildUserPrompt_RejectsDuplicateFactIds()
    {
        var request = CreateRequest();

        request = request with
        {
            Facts = new[]
            {
                request.Facts[0],
                request.Facts[0]
            }
        };

        Assert.Throws<InvalidDataException>(
            () => _builder.BuildUserPrompt(request));
    }

    [Fact]
    public void BuildUserPrompt_RejectsUnauthorizedExternalAi()
    {
        var request = CreateRequest() with
        {
            ProcessingMode =
                MemoryProcessingMode.ExternalAi
        };

        Assert.Throws<UnauthorizedAccessException>(
            () => _builder.BuildUserPrompt(request));
    }

    [Theory]
    [InlineData(MemorySensitivity.Public, true)]
    [InlineData(MemorySensitivity.Internal, true)]
    [InlineData(MemorySensitivity.Confidential, false)]
    [InlineData(MemorySensitivity.Restricted, false)]
    public void BuildUserPrompt_FiltersExternalFacts(
        MemorySensitivity sensitivity,
        bool expected)
    {
        var request = CreateRequest() with
        {
            ProcessingMode =
                MemoryProcessingMode.ExternalAi,

            AllowExternalProcessing = true,

            MaximumSensitivity =
                MemorySensitivity.Restricted,

            Facts = new[]
            {
                new GenerationFact
                {
                    Id = "secretFact",

                    Content = "SENSITIVE_TEST_DATA",

                    Sensitivity = sensitivity
                }
            }
        };

        var prompt = _builder.BuildUserPrompt(request);

        Assert.Equal(
            expected,
            prompt.Contains("SENSITIVE_TEST_DATA"));
    }

    [Fact]
    public void BuildUserPrompt_RejectsOtherUserHistory()
    {
        var request = CreateRequest() with
        {
            History = new HistoricalAnalysisResult
            {
                Scope = new MemoryScope(
                    "user002", "workspace"),

                TemplateId = "template001"
            }
        };

        Assert.Throws<UnauthorizedAccessException>(
            () => _builder.BuildUserPrompt(request));
    }

    [Fact]
    public void BuildUserPrompt_RejectsOtherUserMemory()
    {
        var request = CreateRequest() with
        {
            Memory = new MemoryContext
            {
                Scope = new MemoryScope(
                    "user002", "workspace"),

                TaskDescription = "テスト",

                Content = "{}"
            }
        };

        Assert.Throws<UnauthorizedAccessException>(
            () => _builder.BuildUserPrompt(request));
    }

    [Fact]
    public void BuildUserPrompt_RejectsExcessiveLength()
    {
        var request = CreateRequest() with
        {
            MaximumPromptCharacters = 1024,

            AdditionalInstructions =
                new string('A', 5000)
        };

        Assert.Throws<InvalidDataException>(
            () => _builder.BuildUserPrompt(request));
    }

    [Fact]
    public void Parse_ReturnsGeneratedFields()
    {
        var fields = _parser.Parse(
            ValidResponse,
            AllowedFields(),
            AllowedEvidence());

        var field = Assert.Single(fields);

        Assert.Equal(
            "achievement",
            field.FieldId);

        Assert.Equal(
            "fact001",
            Assert.Single(field.EvidenceIds));
    }

    [Fact]
    public void Parse_RejectsUnknownField()
    {
        var response = ValidResponse.Replace(
            "achievement", "unknown");

        Assert.Throws<InvalidDataException>(
            () => _parser.Parse(
                response,
                AllowedFields(),
                AllowedEvidence()));
    }

    [Fact]
    public void Parse_RejectsUnknownEvidence()
    {
        var response = ValidResponse.Replace(
            "fact001", "fakeFact");

        Assert.Throws<InvalidDataException>(
            () => _parser.Parse(
                response,
                AllowedFields(),
                AllowedEvidence()));
    }

    [Fact]
    public void Parse_RejectsEmptyEvidence()
    {
        var response = ValidResponse.Replace(
            "[\"fact001\"]", "[]");

        Assert.Throws<InvalidDataException>(
            () => _parser.Parse(
                response,
                AllowedFields(),
                AllowedEvidence()));
    }

    [Fact]
    public void Parse_RejectsInvalidJson()
    {
        Assert.ThrowsAny<JsonException>(
            () => _parser.Parse(
                "invalid json",
                AllowedFields(),
                AllowedEvidence()));
    }

    [Fact]
    public void Parse_AcceptsEmptyResult()
    {
        var result = _parser.Parse(
            """{"fields":[]}""",
            AllowedFields(),
            AllowedEvidence());

        Assert.Empty(result);
    }

    [Fact]
    public void Parse_RejectsDuplicateFieldIds()
    {
        const string response = """
            {
              "fields": [
                {
                  "fieldId": "achievement",
                  "value": "内容1",
                  "evidenceIds": ["fact001"]
                },
                {
                  "fieldId": "achievement",
                  "value": "内容2",
                  "evidenceIds": ["fact001"]
                }
              ]
            }
            """;

        Assert.Throws<InvalidDataException>(
            () => _parser.Parse(
                response,
                AllowedFields(),
                AllowedEvidence()));
    }

    [Fact]
    public void Parse_RejectsUnexpectedProperties()
    {
        const string response = """
            {
              "fields": [
                {
                  "fieldId": "achievement",
                  "value": "内容",
                  "evidenceIds": ["fact001"],
                  "cellAddress": "A1"
                }
              ]
            }
            """;

        Assert.Throws<InvalidDataException>(
            () => _parser.Parse(
                response,
                AllowedFields(),
                AllowedEvidence()));
    }

    [Fact]
    public void Parse_RejectsDuplicateJsonProperties()
    {
        const string response = """
            {
              "fields": [],
              "fields": []
            }
            """;

        Assert.Throws<InvalidDataException>(
            () => _parser.Parse(
                response,
                AllowedFields(),
                AllowedEvidence()));
    }

    [Fact]
    public void Parse_RejectsEmptyValue()
    {
        const string response = """
            {
              "fields": [
                {
                  "fieldId": "achievement",
                  "value": "",
                  "evidenceIds": ["fact001"]
                }
              ]
            }
            """;

        Assert.Throws<InvalidDataException>(
            () => _parser.Parse(
                response,
                AllowedFields(),
                AllowedEvidence()));
    }

    [Fact]
    public async Task GenerateAsync_ReturnsDraft()
    {
        var provider = new TestAiProvider(
            ValidResponse);

        var generator = new AiContentGenerator(
            provider,
            _builder,
            _parser,
            MemoryProcessingMode.Local);

        var result = await generator.GenerateAsync(
            CreateRequest());

        Assert.Single(result.Fields);

        Assert.True(result.RequiresReview);

        Assert.Equal(
            "issue",
            Assert.Single(result.SkippedFieldIds));

        Assert.Equal(1, provider.CallCount);
    }

    [Fact]
    public async Task GenerateAsync_SkipsAiWithoutFacts()
    {
        var provider = new TestAiProvider(
            ValidResponse);

        var generator = new AiContentGenerator(
            provider,
            _builder,
            _parser,
            MemoryProcessingMode.Local);

        var request = CreateRequest() with
        {
            Facts = Array.Empty<GenerationFact>()
        };

        var result = await generator.GenerateAsync(
            request);

        Assert.Empty(result.Fields);

        Assert.Equal(2, result.SkippedFieldIds.Count);

        Assert.Equal(0, provider.CallCount);
    }

    [Fact]
    public async Task GenerateAsync_RejectsProcessingMismatch()
    {
        var provider = new TestAiProvider(
            ValidResponse);

        var generator = new AiContentGenerator(
            provider,
            _builder,
            _parser,
            MemoryProcessingMode.ExternalAi);

        await Assert.ThrowsAsync<
            UnauthorizedAccessException>(
                () => generator.GenerateAsync(
                    CreateRequest()));

        Assert.Equal(0, provider.CallCount);
    }

    [Fact]
    public async Task GenerateAsync_SupportsCancellation()
    {
        var provider = new TestAiProvider(
            ValidResponse);

        var generator = new AiContentGenerator(
            provider,
            _builder,
            _parser,
            MemoryProcessingMode.Local);

        using var cts =
            new CancellationTokenSource();

        cts.Cancel();

        await Assert.ThrowsAnyAsync<
            OperationCanceledException>(
                () => generator.GenerateAsync(
                    CreateRequest(),
                    cts.Token));

        Assert.Equal(0, provider.CallCount);
    }

    /// <summary>
    /// テスト用AIプロバイダー
    /// </summary>
    [Fact]
    public async Task WeeklyDraftRecoversThreeFactsInOneField()
    {
        var original = CreateRequest();
        var template = new TemplateDefinition { Name = "週報", TargetSheetName = "Current",
            DocumentType = "OJT週報", Sections = original.Template.Sections };
        var facts = new[] { "YCLのソースを調査", "LineUpの処理を整理", "上司に中間報告を提出" }
            .Select((content, index) => new GenerationFact { Id = $"f{index}", Content = content }).ToArray();
        string Reply(string value, params string[] evidence) => JsonSerializer.Serialize(new
        {
            fields = new[] { new { fieldId = "achievement", value, evidenceIds = evidence, reason = "週の作業" } }
        });
        var provider = new TestAiProvider(Reply(facts[2].Content, "f2"),
            Reply(string.Join("。", facts.Select(f => f.Content)), "f0", "f1", "f2"));
        var generator = new AiContentGenerator(provider, _builder, _parser, MemoryProcessingMode.Local);
        var result = await generator.GenerateAsync(original with { Template = template, Facts = facts });
        Assert.Equal(2, provider.CallCount);
        Assert.Equal(3, Assert.Single(result.Fields).EvidenceIds.Count);
    }

    [Fact]
    public async Task WeeklyDraftAddsRoutineTextEvenWhenAllCurrentFactsWereAlreadyUsed()
    {
        var document = new OjtAssistant.Infrastructure.Excel.ClosedXmlSpreadsheetReader().Read(
            Path.Combine(AppContext.BaseDirectory, "TestData", "OjtSample.xlsx"));
        var template = WeeklyReportLearner.Learn(document, "OJT_261130");
        var routine = template.GetAllFields().Single(f => f.Range.Start == new CellPosition(20, 8));
        Assert.True(routine.AllowHistoricalDraft);
        var score = template.GetAllFields().Single(f => f.Range.Start == new CellPosition(18, 6));
        Assert.False(score.AllowHistoricalDraft);
        var achievement = template.GetAllFields().Single(f => f.Range.Start == new CellPosition(18, 7));
        string Reply(string id, string value, string[] evidence) => JsonSerializer.Serialize(new
        {
            fields = new[] { new { fieldId = id, value, evidenceIds = evidence, reason = "記入根拠" } }
        });
        var provider = new TestAiProvider(Reply(achievement.Id, "中間報告を提出した。", ["fact001"]),
            Reply(routine.Id, "【確認用草案】質問時は背景と要点を整理して伝えることを意識する。", []));
        var request = CreateRequest() with { Template = template,
            Facts = [new GenerationFact { Id = "fact001", Content = "中間報告を提出した。" }],
            TargetFieldIds = [achievement.Id, routine.Id, score.Id] };
        var generator = new AiContentGenerator(provider, _builder, _parser, MemoryProcessingMode.Local);
        var result = await generator.GenerateAsync(request);
        Assert.Equal(2, provider.CallCount);
        Assert.Contains(result.Fields, f => f.FieldId == routine.Id && !f.HasEvidence);
        Assert.DoesNotContain(result.Fields, f => f.Value.Contains("【確認用草案】"));
        Assert.Contains(result.Fields, f => f.FieldId == achievement.Id && f.HasEvidence);
        Assert.Contains(score.Id, result.SkippedFieldIds);
        Assert.Throws<InvalidDataException>(() => _parser.Parse(Reply(score.Id, "75%", []),
            request.TargetFieldIds.ToHashSet(), new HashSet<string> { "fact001" }, new HashSet<string> { routine.Id }));
    }

    [Fact]
    public async Task WeeklyGenerationLearnsBulletStyleAndRechecksMissingScore()
    {
        var sample = Path.Combine(AppContext.BaseDirectory, "TestData", "OjtSample.xlsx");
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.xlsx");
        try
        {
            using (var workbook = new ClosedXML.Excel.XLWorkbook(sample))
            {
                foreach (var sheet in workbook.Worksheets.Where(sheet =>
                    WeeklyReportLearner.IsWeeklySheet(sheet.Name) && sheet.Name != "OJT_261130"))
                    sheet.Cell("G18").Value = "・手順を確認した";
                workbook.SaveAs(path);
            }
            var document = new OjtAssistant.Infrastructure.Excel.ClosedXmlSpreadsheetReader().Read(path);
            var template = WeeklyReportLearner.Learn(document, "OJT_261130");
            var achievement = template.GetAllFields().Single(field => field.Range.Start == new CellPosition(18, 7));
            var score = template.GetAllFields().Single(field => field.Range.Start == new CellPosition(18, 6));
            Assert.Contains("70%", score.Instructions);
            Assert.Contains("改善策・次週の予定は書かない", template.GetAllFields().First(field => field.Name.EndsWith("／課題")).Instructions);
            string Reply(string id, string value) => JsonSerializer.Serialize(new
            {
                fields = new[] { new { fieldId = id, value, evidenceIds = new[] { "fact001" }, reason = "今週の確認結果" } }
            });
            var provider = new TestAiProvider(Reply(achievement.Id, "手順を確認した。\n・結果を共有した。"), Reply(score.Id, "75%"));
            var generator = new AiContentGenerator(provider, _builder, _parser, MemoryProcessingMode.Local);
            var result = await generator.GenerateAsync(CreateRequest() with { Template = template,
                TargetFieldIds = [achievement.Id, score.Id], Facts = [new GenerationFact { Id = "fact001", Content = "手順を確認して結果を共有した" }] });
            Assert.Equal("・手順を確認した\n・結果を共有した", result.Fields.Single(field => field.FieldId == achievement.Id).Value);
            Assert.Equal("75%", result.Fields.Single(field => field.FieldId == score.Id).Value);
        }
        finally { File.Delete(path); }
    }

    private sealed class TestAiProvider : IAiProvider
    {
        private readonly string[] _responses;

        public int CallCount { get; private set; }

        public TestAiProvider(params string[] responses)
        {
            _responses = responses;
        }

        public Task<AiResponse> GenerateAsync(
            AiRequest request,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            CallCount++;

            return Task.FromResult(new AiResponse
            {
                Content = _responses[Math.Min(CallCount - 1, _responses.Length - 1)],

                ModelName = "test-model"
            });
        }
    }
}




