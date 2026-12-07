using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using OjtAssistant.Application.Services.Generation;
using OjtAssistant.Application.Services.Templates;
using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.AI;
using OjtAssistant.Core.Models.Documents;
using OjtAssistant.Core.Models.Generation;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Templates;
using OjtAssistant.Infrastructure.AI;
using OjtAssistant.Infrastructure.Excel;
using OjtAssistant.Tests.Templates;

internal static class MockExperiment
{
    public static async Task RunAsync(string root)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };
        options.Converters.Add(new JsonStringEnumConverter());
        using var annotations = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "annotations.json")));
        var observations = new List<object>();
        var fixtures = new Dictionary<string, TemplateField[]>
        {
            ["ojt.xlsx"] = [Field("score", 2, 4, FieldDataType.Percentage),
                Field("achievement", 2, 5), Field("issue", 2, 6)],
            ["daily.xlsx"] = [Field("daily-task", 3, 1), Field("daily-hours", 3, 2, FieldDataType.Number)],
            ["goals.xlsx"] = [Field("goal", 2, 2, endColumn: 3)],
            ["test.xlsx"] = [Field("test-result", 3, 2)],
            ["expense.xlsx"] = [Field("expense-quantity", 3, 2, FieldDataType.Number)]
        };

        foreach (var sample in annotations.RootElement.EnumerateArray())
        {
            var file = sample.GetProperty("file").GetString()!;
            var target = sample.GetProperty("target").GetString()!;
            var history = sample.GetProperty("history").GetString()!;
            var path = Path.Combine(root, "samples", file);
            string before = Hash(path);
            try
            {
                var document = new ClosedXmlSpreadsheetReader().Read(path);
                foreach (bool assisted in new[] { false, true })
                {
                    var request = new TemplateAnalysisRequest
                    {
                        Document = document, TargetSheetName = target, AllowAiProcessing = true,
                        ReferenceSheetNames = assisted ? [history] : []
                    };
                    string Reply(params TemplateField[] fields) => JsonSerializer.Serialize(new TemplateDefinition
                    {
                        Name = "Mock fixture",
                        TargetSheetName = target,
                        ReferenceSheetNames = request.ReferenceSheetNames,
                        Sections = [new TemplateSection { Id = "mock", Name = "Mock", Fields = fields }]
                    }, options);

                    var expected = fixtures[file];
                    var provider = new StubAiProvider(Reply(expected));
                    var result = await new AiTemplateAnalyzer(provider).AnalyzeAsync(request);
                    Require(result.GetAllFields().Select(f => (f.Id, f.Name, f.Range, f.DataType))
                        .SequenceEqual(expected.Select(f => (f.Id, f.Name, f.Range, f.DataType))) &&
                        provider.CallCount == 1,
                        "Legal fixture was not returned intact.");
                    observations.Add(new { file, assisted, scenario = "legal", accepted = true,
                        fieldCount = expected.Length });

                    if (assisted || file != "ojt.xlsx")
                    {
                        if (!assisted && file == "expense.xlsx")
                        {
                            var ex = await Throws<TemplateAnalysisException>(() =>
                                Analyze(Reply(Field("formula", 5, 2))));
                            Require(ex.Message.Contains("数式セル", StringComparison.Ordinal), "Expected formula rejection.");
                            observations.Add(new { file, scenario = "formula", accepted = false, error = ex.Message });
                        }
                        continue;
                    }

                    var omitted = await Analyze(Reply(expected[0], expected[1]));
                    var writableCount = sample.GetProperty("regions").EnumerateArray()
                        .Count(region => region.GetProperty("writable").GetBoolean());
                    Require(writableCount == 3 && omitted.GetAllFields().Count() == 2 &&
                        !omitted.GetAllFields().Any(f => f.Id == "issue"), "Unexpected omission handling.");
                    observations.Add(new { file, scenario = "omitted-F2", accepted = true, missing = "F2" });

                    var wrongType = await Analyze(Reply(Field("score", 2, 4)));
                    Require(wrongType.GetAllFields().Single().DataType == FieldDataType.Text,
                        "Unexpected semantic type handling.");
                    observations.Add(new { file, scenario = "wrong-semantic-type-D2", accepted = true });

                    foreach (var (scenario, reply) in new[]
                    {
                        ("out-of-range", Reply(Field("outside", 100, 100))),
                        ("occupied-coordinate", Reply(Field("occupied", 2, 3))),
                        ("unknown-data-type", Reply(expected).Replace("\"Percentage\"", "\"UnsupportedType\"", StringComparison.Ordinal)),
                        ("invalid-json", "{")
                    })
                    {
                        var ex = await Throws<TemplateAnalysisException>(() => Analyze(reply));
                        observations.Add(new { file, scenario, accepted = false, error = ex.Message });
                    }

                    var timeout = new AiProviderException("Mock timeout", innerException: new TimeoutException());
                    var received = await Throws<AiProviderException>(() =>
                        new AiTemplateAnalyzer(new CallbackProvider(_ => Task.FromException<AiResponse>(timeout)))
                            .AnalyzeAsync(request));
                    Require(ReferenceEquals(timeout, received), "Timeout was replaced.");
                    observations.Add(new { file, scenario = "timeout", accepted = false });

                    using var cancellation = new CancellationTokenSource();
                    var cancellationProvider = new CallbackProvider(token =>
                    {
                        Require(token == cancellation.Token, "Cancellation token was not forwarded.");
                        cancellation.Cancel();
                        return Task.FromCanceled<AiResponse>(token);
                    });
                    await Throws<OperationCanceledException>(() =>
                        new AiTemplateAnalyzer(cancellationProvider).AnalyzeAsync(request, cancellation.Token));
                    observations.Add(new { file, scenario = "in-flight-cancellation", accepted = false });

                    Task<TemplateDefinition> Analyze(string reply) =>
                        new AiTemplateAnalyzer(new StubAiProvider(reply)).AnalyzeAsync(request);
                }

                if (file == "ojt.xlsx")
                {
                    var template = WeeklyReportLearner.Learn(document, target);
                    var achievement = template.GetAllFields().Single(f => f.Range.Start == new CellPosition(2, 5));
                    var historicalEvent = WeeklyReportLearner.GetMemoryFields(document.Sheets.Single(s => s.Name == history))
                        .Single(f => f.Position == achievement.Range.Start).Value;
                    var generation = new ContentGenerationRequest
                    {
                        Scope = new MemoryScope("phase0", "synthetic"), TemplateId = "phase0-ojt",
                        Template = template, TargetFieldIds = [achievement.Id],
                        TargetDate = new DateOnly(2026, 12, 7),
                        MaximumSensitivity = MemorySensitivity.Internal,
                        Facts = [new GenerationFact { Id = "fact1", Content = "確認手順を読んだ。" }]
                    };
                    string Reply(string evidence) => JsonSerializer.Serialize(new
                    {
                        fields = new[] { new { fieldId = achievement.Id, value = historicalEvent,
                            evidenceIds = new[] { evidence }, reason = "Mock historical claim" } }
                    });
                    async Task<ContentGenerationResult> Generate(string evidence)
                    {
                        var provider = new StubAiProvider(Reply(evidence));
                        return await new AiContentGenerator(provider, new GenerationPromptBuilder(),
                            new GenerationResponseParser(), MemoryProcessingMode.Local).GenerateAsync(generation);
                    }
                    await Throws<InvalidDataException>(() => Generate("historical-only"));
                    observations.Add(new { file, scenario = "history-unknown-evidence", accepted = false });
                    var misattributed = await Generate("fact1");
                    Require(misattributed.Fields.Any(f => f.Value.Contains(historicalEvent.TrimEnd('。'), StringComparison.Ordinal)),
                        "Historical claim behavior changed; reassess semantic validation.");
                    observations.Add(new { file, scenario = "history-misattributed-current-evidence", accepted = true,
                        risk = "Evidence ID existence does not establish factual support." });
                }
            }
            finally
            {
                string after = Hash(path);
                Require(before == after, $"Source workbook changed: {file}");
                observations.Add(new { file, scenario = "source-integrity", before, after });
            }
        }
        var output = Path.Combine(root, "runs", $"{DateTime.UtcNow:yyyyMMddTHHmmssfffZ}-mock");
        Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output, "results.json"), JsonSerializer.Serialize(observations, options));
        Console.WriteLine($"{observations.Count} verified observations. {output}");
    }

    private static TemplateField Field(string id, int row, int column, FieldDataType type = FieldDataType.Text,
        int? endColumn = null) => new()
    {
        Id = id, Name = id, DataType = type,
        Range = new CellRange(new CellPosition(row, column), new CellPosition(row, endColumn ?? column))
    };

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private static async Task<T> Throws<T>(Func<Task> run) where T : Exception
    {
        try { await run(); }
        catch (T ex) { return ex; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    private sealed class CallbackProvider(Func<CancellationToken, Task<AiResponse>> callback) : IAiProvider
    {
        public Task<AiResponse> GenerateAsync(AiRequest request, CancellationToken cancellationToken = default) =>
            callback(cancellationToken);
    }
}
