using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using OjtAssistant.Application.Services.Generation;
using OjtAssistant.Application.Services.Memory;
using OjtAssistant.Application.Services.Templates;
using OjtAssistant.Application.Services.Workflow;
using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.AI;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Templates;
using OjtAssistant.Infrastructure.Excel;
using OjtAssistant.Infrastructure.Storage;
using OjtAssistant.Infrastructure.Storage.Memory;
using OjtAssistant.Infrastructure.Storage.Templates;

internal static class RealWorkflowCheck
{
    // Run only against the frozen synthetic fixture. Never use the application memory directory.
    internal static async Task<int> RunAsync(IAiProvider connection)
    {
        var file = Path.GetFullPath("docs/experiments/phase0/samples/expense.xlsx");
        const string hash = "F732F13753038F9FDDE583FF6E4704EE4BB12E6E2DB224F2D682DD854D1696BC";
        var scope = new MemoryScope("acceptance", "synthetic");
        var reader = new ClosedXmlSpreadsheetReader();
        const MemoryProcessingMode mode = MemoryProcessingMode.ExternalAi;
        var failures = 0;
        for (int round = 1; round <= 3; round++)
        {
            if (Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))) != hash) return 1;
            var root = Directory.CreateTempSubdirectory("Pony-synthetic-performance-").FullName;
            try
            {
                var options = new MemoryStorageOptions { RootDirectory = root };
                var workbook = reader.Read(file);
                var request = new TemplateLearningRequest(scope, "expense", hash,
                    new() { Document = workbook, TargetSheetName = "申請", ReferenceSheetNames = ["前回申請"], AllowAiProcessing = true });
                Guid template = default, draftId = default;
                foreach (bool warm in new[] { false, true })
                {
                    var provider = new Meter(connection);
                    var store = new JsonMemoryStore(options);
                    var checkpoints = new JsonWorkflowCheckpointStore(Path.Combine(root, "checkpoints"));
                    var recovery = new WorkflowRecoveryService(checkpoints);
                    var registry = new JsonTemplateRegistry(options);
                    var templates = new TemplateLearningService(new(new JsonTemplateAnalysisCache(options),
                        () => new AiTemplateAnalyzer(provider)), registry);
                    var cache = new JsonTemplateLearningBatchStore(options);
                    AiMemoryExtractor Extractor() => new(provider, new MemoryCandidateValidator(), mode, true);
                    var history = new TemplateHistoryMemoryService(store, templates, Extractor, cache);
                    var access = new TemplateMemoryAccessService(store, registry,
                        new MemoryRetriever(store, new MemoryAccessPolicy(), new MemoryRelevanceScorer()));
                    var documents = new TemplateDocumentWorkflow(new DocumentWorkflowService(new AiContentGenerator(
                        provider, new(), new(), mode), new(), new ClosedXmlSpreadsheetWriter(), recovery),
                        reader, templates, access, recovery, checkpoints, store, history,
                        new TemplateBatchMemoryReviewService(store, registry, new(cache, store, () => provider)));
                    var timer = Stopwatch.StartNew();
                    void Measure(string stage)
                    {
                        Console.WriteLine($"round={round} warm={warm} stage={stage} ms={timer.ElapsedMilliseconds} calls={provider.Calls} input={provider.Input} output={provider.Output}");
                        if (warm && stage != "generate" && provider.Calls != 0)
                            throw new InvalidDataException("Unexpected replay");
                        provider.Reset();
                        timer.Restart();
                    }

                    if (!warm)
                    {
                        var proposal = await templates.AnalyzeAsync(request);
                        var fields = proposal.Definition.GetAllFields().ToArray();
                        if (fields.Length != 3 || !fields.Select(f => f.Range.Start.Row).Order().SequenceEqual([2, 3, 4]) ||
                            fields.Any(f => f.Range.Start.Column != 2 || f.Range.Start != f.Range.End))
                            throw new InvalidDataException("Layout mismatch");
                        TemplateSheetMapping Map(string name) => new(workbook.Sheets.Single(s => s.Name == name).UsedRange!,
                            [new(1, 1)], fields.ToDictionary(f => f.Id, f => new FieldBinding(FieldBindingState.Bound, f.Range)));
                        var registration = await templates.ApproveAsync(request, proposal.Definition,
                            new Dictionary<string, FieldCondition>(), new(Map("申請"),
                                new Dictionary<string, TemplateSheetMapping> { ["前回申請"] = Map("前回申請") },
                                "synthetic", DateTimeOffset.UtcNow));
                        template = registration.Version.TemplateId;
                    }
                    var saved = await templates.TryReuseAsync(request, template) ?? throw new InvalidDataException();
                    Measure("template");
                    var bound = saved.Version.Definition.GetAllFields().OrderBy(f => f.Range.Start.Row).ToArray();
                    var selection = new TemplateDocumentSelection(scope, template, "expense", file, "申請", ["前回申請"], null);
                    var learner = new TemplateExportMemoryLearner(store, checkpoints, Extractor);
                    var adapter = new TemplateCreationWorkflow(selection, saved.Version, documents, learner)
                    {
                        ReviewHistoryAsync = (_, _) => Task.FromResult<IReadOnlyList<TemplateMemoryReviewChoice>>([])
                    };
                    var draft = await adapter.GenerateAsync(scope, file, "申請", default, ["検査用紙を12枚、単価150円で購入した。"],
                        "", mode, () => { }, () => Measure("history"), default) ?? throw new InvalidDataException();
                    Measure("generate");
                    if (!warm)
                    {
                        draftId = draft.Id;
                        string[] values = ["検査用紙", "13", "150"];
                        var approved = await documents.ApproveAsync(scope, draftId, 1,
                            bound.Select((field, i) => new TemplateReviewChoice(field.Id, values[i])).ToArray());
                        var output = Path.Combine(root, "output.xlsx");
                        await documents.PublishAsync(scope, draftId, approved.Revision, output);
                        using var book = new ClosedXML.Excel.XLWorkbook(output);
                        if (book.Worksheet("申請").Cell("B3").GetDouble() != 13) throw new InvalidDataException();
                        Measure("publish");
                    }
                    var learned = await learner.LearnAsync(scope, draftId);
                    Measure("learn");
                    if (learned.Analyses.Count(a => a.SourceId == $"template-export:v1:{draftId:N}") != 1)
                        throw new InvalidDataException("Missing export analysis");
                    Console.WriteLine($"round={round} peakBytes={Process.GetCurrentProcess().PeakWorkingSet64} diskBytes={Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length)}");
                }
            }
            catch (Exception error)
            {
                failures++;
                Console.WriteLine($"round={round} failed={error.GetType().Name} method={error.TargetSite?.DeclaringType?.Name}");
            }
            finally { Directory.Delete(root, true); }
        }
        return failures == 0 && Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))) == hash ? 0 : 1;
    }

    private sealed class Meter(IAiProvider connection) : IAiProvider
    {
        public int Calls { get; private set; }
        public int? Input { get; private set; } = 0;
        public int? Output { get; private set; } = 0;
        public void Reset() { Calls = 0; Input = 0; Output = 0; }
        public async Task<AiResponse> GenerateAsync(AiRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;
            var response = await connection.GenerateAsync(request, cancellationToken);
            Input += response.InputTokens;
            Output += response.OutputTokens;
            Console.WriteLine($"model={response.ModelName} input={response.InputTokens} output={response.OutputTokens}");
            return response;
        }
    }
}
