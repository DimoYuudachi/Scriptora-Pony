using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using OjtAssistant.Application.Services.Templates;
using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.AI;
using OjtAssistant.Core.Models.Documents;
using OjtAssistant.Core.Models.Generation;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Writing;
using OjtAssistant.Core.Models.Templates;
using OjtAssistant.Desktop.Configuration;
using OjtAssistant.Infrastructure.Excel;
using OjtAssistant.Infrastructure.AI;
using OjtAssistant.Infrastructure.Storage.Memory;
using OjtAssistant.Infrastructure.Storage.Templates;

internal static class RealTemplateCheck
{
    // Opt-in only. Keep workbook contents, AI responses and credentials out of diagnostics.
    internal static async Task<int> RunAsync(string[] args)
    {
        if (args is ["--excel-matrix", var source, var destination, var target])
        {
            var positions = target == "Types" ? new[] { (1, 2, "17", FieldDataType.Number),
                (2, 2, "0.25", FieldDataType.Percentage), (3, 2, "2026-12-14", FieldDataType.Date),
                (4, 2, "true", FieldDataType.Boolean) } :
                new[] { target is "調査結果" or "受入用_調査結果" ? (4, 6, "試験17件", FieldDataType.Text) :
                    (6, 2, "試験17件", FieldDataType.Text) };
            var result = await new ClosedXmlSpreadsheetWriter().WriteAsync(new SpreadsheetWritePlan
            {
                Scope = new("test", "matrix"), TemplateId = "test", GenerationId = Guid.NewGuid(),
                SourceFilePath = source, OutputFilePath = destination, AllowOverwriteExistingCells = target == "調査結果",
                SourceFileHash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(source))),
                Operations = positions.Select(p => new CellWriteOperation { SheetName = target, FieldId = $"field-{p.Item1}",
                    Position = new(p.Item1, p.Item2), Value = p.Item3, DataType = p.Item4 }).ToArray()
            });
            return result.WrittenCellCount == positions.Length ? 0 : 1;
        }
        bool generate = args.Length is 7 or 8 && args[0] == "--real-chatgpt-field";
        bool learn = args.Length is 4 or 5 && args[0] == "--real-chatgpt-history";
        bool layoutCheck = args.Length == 5 && args[0] == "--real-chatgpt-layout";
        bool session = args.Length == 1 && args[0] is "--real-chatgpt-refresh" or "--real-chatgpt-session" or "--real-chatgpt-session-default";
        bool quality = args.Length is 1 or 4 && args[0] is "--real-quality" or "--real-quality-login" or "--real-acceptance";
        var filter = quality && args.Length == 4 ? args[1..] : [];
        bool freshLogin = args.Length == 1 && args[0] == "--real-chatgpt-new-login";
        bool workflow = args is ["--real-chatgpt-workflow"];
        if (!workflow && !quality && !generate && !learn && !session && !freshLogin && !layoutCheck &&
            (args.Length != 4 || args[0] != "--real-chatgpt-template")) return 2;
        try
        {
            var registrations = new ServiceCollection();
            typeof(AiSettings).Assembly.GetType("OjtAssistant.Desktop.Configuration.ServiceRegistration")!
                .GetMethod("AddApplicationServices")!.Invoke(null, [registrations]);
            using var services = registrations.BuildServiceProvider();
            if (freshLogin || args[0] is "--real-quality-login" or "--real-acceptance")
                return await CheckFreshLoginAsync(services, quality, filter, args[0] == "--real-acceptance");
            var settings = services.GetRequiredService<AiSettings>();
            if (!settings.UseChatGpt || !settings.IsChatGptSignedIn)
            {
                Console.WriteLine("UNVERIFIED: the active application connection is not a signed-in ChatGPT profile.");
                return 3;
            }
            if (quality || workflow)
            {
                var current = await services.GetRequiredService<ChatGptSession>().TryResumeAsync();
                if (current is null) return 3;
                var original = new ChatGptProvider(current, "gpt-6.2-sol");
                return workflow ? await RealWorkflowCheck.RunAsync(original) : await QualityAsync(original, filter);
            }
            if (session) return await CheckSessionAsync(services, args[0] == "--real-chatgpt-refresh", args[0] == "--real-chatgpt-session-default");
            var workbook = new ClosedXmlSpreadsheetReader().Read(args[1]);
            if (generate)
                return await CheckFieldAsync(services, workbook, args);
            var request = new TemplateAnalysisRequest
            {
                Document = workbook, TargetSheetName = args[2], ReferenceSheetNames = [args[3]],
                AllowAiProcessing = true, StructureOnlyReferences = true
            };
            if (learn) return await CheckHistoryAsync(services, request, args.Length == 4 ? 3 : int.Parse(args[4]));
            var expected = layoutCheck ? ReadExpectedAreas(workbook, request.TargetSheetName, args[4]) : null;
            var timer = Stopwatch.StartNew();
            var provider = new MeasuredProvider(services.GetRequiredService<IAiProvider>());
            var result = await new AiTemplateAnalyzer(provider).AnalyzeAsync(request);
            Console.WriteLine($"Completed real template analysis: fields={result.GetAllFields().Count()}, elapsedMs={timer.ElapsedMilliseconds}");
            if (expected is not null)
            {
                var actual = result.GetAllFields().Select(field => field.Range).ToHashSet();
                int truePositives = actual.Count(expected.Contains);
                Console.WriteLine($"expected={expected.Count} proposed={actual.Count} matched={truePositives} " +
                    $"outside={actual.Count - truePositives} missed={expected.Count - truePositives}");
                if (args[4] == "masked-report")
                {
                    var correct = result.GetAllFields().Where(field => expected.Contains(field.Range)).ToArray();
                    int semantics = correct.Count(field => (field.Name + field.Description)
                        .Contains(field.Range.Start.Column == 6 ? "影響" : "備考", StringComparison.Ordinal));
                    int mappings = correct.Count(field => field.Evidence?.Any(evidence => evidence.SheetName == args[3] &&
                        evidence.Range == field.Range && evidence.Kind == TemplateEvidenceKind.HistoricalLayout) == true);
                    Console.WriteLine($"headerSemanticMatches={semantics} historicalCoordinateMatches={mappings}");
                }
                if (!actual.SetEquals(expected)) return 1;
            }
            return 0;
        }
        catch (TemplateAnalysisException error)
        {
            Console.WriteLine($"UNVERIFIED: {nameof(TemplateAnalysisException)} ({error.Message})");
            return 1;
        }
        catch (Exception error)
        {
            if (error is AiProviderException { UsageLimitCode: { } reason }) Console.WriteLine($"streamFailure={reason}");
            if (error is System.ClientModel.ClientResultException http) Console.WriteLine($"httpStatus={http.Status}");
            if (error is System.Net.Http.HttpRequestException transport) Console.WriteLine($"transport={transport.HttpRequestError} status={transport.StatusCode}");
            Console.WriteLine($"UNVERIFIED: {error.GetType().Name} method={error.TargetSite?.DeclaringType?.Name} inner={error.InnerException?.GetType().Name}");
            return 1;
        }
    }

    private static HashSet<CellRange> ReadExpectedAreas(SpreadsheetDocument workbook, string target, string scenario)
    {
        var sheet = workbook.Sheets.Single(item => item.Name == target);
        if (scenario == "filled-report" && target == "調査結果")
            return [];
        if (scenario == "masked-report" && target == "受入用_調査結果")
            return Enumerable.Range(4, 3).SelectMany(row => new[] { 6, 7 }.Select(column =>
                new CellPosition(row, column))).Select(position => new CellRange(position, position)).ToHashSet();
        if (scenario != "goals" || target != "XX年XX月X回")
            throw new ArgumentException("Unknown acceptance layout.", nameof(scenario));

        int[] careerRows = [6, 9, 12];
        int[] workRows = [16, 19, 22, 26, 29, 32, 35];
        int[] careerColumns = [2, 5, 6, 7, 8];
        int[] workColumns = [2, 4, 5, 6, 7, 8];
        var anchors = careerRows.SelectMany(row => careerColumns.Select(column => new CellPosition(row, column)))
            .Concat(workRows.SelectMany(row => workColumns.Select(column => new CellPosition(row, column))));
        return anchors.Select(anchor => sheet.MergedRanges.Single(range => range.Start == anchor)).ToHashSet();
    }

    private static async Task<int> CheckFreshLoginAsync(IServiceProvider services, bool quality, string[] filter, bool performance)
    {
        string root = Directory.CreateTempSubdirectory("Pony-oauth-check-").FullName;
        try
        {
            string path = Path.Combine(root, "profile.bin");
            AiSettings OpenProfile() => (AiSettings)Activator.CreateInstance(typeof(AiSettings),
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic, null, [path], null)!;
            var clients = services.GetRequiredService<System.Net.Http.IHttpClientFactory>();
            var settings = OpenProfile();
            using var client = clients.CreateClient(string.Empty);
            var signIn = new ChatGptSignInService(new ChatGptHostIdentity(), new ChatGptTokenClient(client));
            var timer = Stopwatch.StartNew();
            Console.WriteLine("Waiting for browser authorization");
            var fresh = await signIn.SignInAsync();
            settings.ApplyChatGpt(fresh, "gpt-6.2-sol");
            var resumed = await new ChatGptSession(OpenProfile(), clients).TryResumeAsync();
            bool restored = resumed is not null && fresh.Subject == resumed.Subject;
            Console.WriteLine($"freshLogin=True restored={restored} loginAndRestoreMs={timer.ElapsedMilliseconds}");
            if (!restored) return 3;
            if (quality)
            {
                var renewed = await new ChatGptSession(OpenProfile(), clients).TryResumeAsync(forceRefresh: true);
                var reopened = await new ChatGptSession(OpenProfile(), clients).TryResumeAsync();
                bool restoredRefresh = renewed is not null && reopened is not null && renewed.Subject == fresh.Subject &&
                    renewed.AccessToken == reopened.AccessToken && renewed.AccessToken != fresh.AccessToken;
                Console.WriteLine($"freshRefreshReopened={restoredRefresh}");
                if (!restoredRefresh) return 3;
                var connection = new ChatGptProvider(reopened!, "gpt-6.2-sol");
                var score = await QualityAsync(connection, filter);
                if (performance && await RealWorkflowCheck.RunAsync(connection) != 0) return 1;
                return score;
            }
            var provider = new MeasuredProvider(new ChatGptProvider(resumed!, "gpt-6.2-sol"));
            var answer = await provider.GenerateAsync(new AiRequest
            {
                RequireJson = true, Messages = [new(AiRole.User, "JSONのみで {\"value\":17} を返してください。")]
            });
            using var json = System.Text.Json.JsonDocument.Parse(answer.Content);
            bool matched = json.RootElement.GetProperty("value").GetInt32() == 17;
            Console.WriteLine($"generated={matched} totalElapsedMs={timer.ElapsedMilliseconds}");
            return matched ? 0 : 1;
        }
        finally { Directory.Delete(root, true); }
    }

    private static async Task<int> CheckSessionAsync(IServiceProvider services, bool forceRefresh, bool defaultBudget)
    {
        var session = services.GetRequiredService<ChatGptSession>();
        var settings = services.GetRequiredService<AiSettings>();
        var stored = settings.GetChatGptTokens();
        var model = settings.GetChatGptModel();
        if (System.Text.RegularExpressions.Regex.IsMatch(model, "^gpt-[a-z0-9.-]{1,32}$")) Console.WriteLine($"requestModel={model}");
        Console.WriteLine($"originalProfile=true expired={stored.IsExpired} nearExpiry={stored.ExpiresAt <= DateTimeOffset.UtcNow.AddMinutes(1)}");
        var before = await session.TryResumeAsync(preserveInvalidSession: true);
        if (before is null) return 3;
        var timer = Stopwatch.StartNew();
        var current = forceRefresh ? await session.TryResumeAsync(forceRefresh: true, preserveInvalidSession: true) : before;
        bool sameAccount = current is not null && current.Subject == before.Subject;
        bool renewed = current is not null && (current.AccessToken != before.AccessToken ||
            current.ExpiresAt != before.ExpiresAt);
        Console.WriteLine($"forceRefresh={forceRefresh} sameAccount={sameAccount} observedRenewal={renewed} elapsedMs={timer.ElapsedMilliseconds}");
        if (!sameAccount || (forceRefresh && !renewed)) return 3;
        var provider = new MeasuredProvider(services.GetRequiredService<IAiProvider>());
        var result = await provider.GenerateAsync(new AiRequest
        {
            RequireJson = true, MaxOutputTokens = defaultBudget ? null : 128, Messages = [new(AiRole.User, "JSONのみで {\"value\":17} を返してください。")]
        });
        using var json = System.Text.Json.JsonDocument.Parse(result.Content);
        bool matched = json.RootElement.GetProperty("value").GetInt32() == 17;
        Console.WriteLine($"generated={matched} elapsedMs={timer.ElapsedMilliseconds}");
        return matched ? 0 : 1;
    }

    private static async Task<int> CheckHistoryAsync(IServiceProvider services, TemplateAnalysisRequest request, int runs)
    {
        // Retain only aggregate measurements. The temporary snapshots contain authorized workbook text.
        string root = Directory.CreateTempSubdirectory("Pony-history-check-").FullName;
        try
        {
            var storage = new MemoryStorageOptions { RootDirectory = root };
            var scope = new MemoryScope("acceptance", "isolated");
            var learning = new TemplateLearningRequest(scope, "history-probe", "accepted-source", request);
            using var process = Process.GetCurrentProcess();
            for (int run = 1; run <= runs; run++)
            {
                var template = Guid.NewGuid();
                foreach (bool warm in new[] { false, true })
                {
                    var provider = new MeasuredProvider(services.GetRequiredService<IAiProvider>());
                    var service = new TemplateHistoryBatchLearning(new JsonTemplateLearningBatchStore(storage),
                        new JsonMemoryStore(storage), () => provider);
                    var timer = Stopwatch.StartNew();
                    var completed = await service.LearnAsync(learning, template);
                    process.Refresh();
                    long diskBytes = Directory.EnumerateFiles(root, "*.json", SearchOption.AllDirectories)
                        .Sum(path => new FileInfo(path).Length);
                    Console.WriteLine($"history run={run} warm={warm} elapsedMs={timer.ElapsedMilliseconds} " +
                        $"requests={provider.Calls} batches={completed.Count} sources={completed.Sum(batch => batch.Sources.Count)} " +
                        $"suggestions={completed.Sum(batch => batch.Suggestions.Count)} peakWorkingSet={process.PeakWorkingSet64} cumulativeDiskBytes={diskBytes}");
                    if (warm && provider.Calls != 0) return 1;
                }
            }
            return 0;
        }
        finally { Directory.Delete(root, true); }
    }

    private static async Task<int> CheckFieldAsync(IServiceProvider services, SpreadsheetDocument workbook, string[] args)
    {
        var sheet = workbook.Sheets.Single(s => s.Name == args[2] && !s.IsHidden);
        var start = new CellPosition(int.Parse(args[3]), int.Parse(args[4]));
        var range = sheet.MergedRanges.SingleOrDefault(r => r.Contains(start)) ?? new CellRange(start, start);
        if (start != range.Start || sheet.UsedRange?.Contains(start) != true ||
            sheet.Cells.Any(c => range.Contains(c.Position) && !c.IsEmpty))
            throw new InvalidDataException("Expected a blank field.");
        var header = sheet.Cells.Single(c => c.Position == new CellPosition(int.Parse(args[5]), start.Column));
        if (header.DisplayText != args[6]) throw new InvalidDataException("The field label changed.");

        var field = new TemplateField { Id = "observed", Name = header.DisplayText, Range = range };
        var template = new TemplateDefinition { Name = sheet.Name, TargetSheetName = sheet.Name,
            Sections = [new TemplateSection { Id = "section", Name = sheet.Name, Fields = [field] }] };
        var id = Guid.NewGuid();
        var generator = services.GetRequiredService<IContentGenerator>();
        bool report = header.DisplayText == "影響";
        string fact = report ? "受入試験で17件を確認した。既存機能への影響はなかった。" :
            "受入試験用の手順書を17件確認した。公開は行っていない。";
        var context = new TemplateGenerationContext(id, 1, "acceptance", "isolated", null, "ja-JP",
            [], [], new Dictionary<string, FieldCondition>(), new Dictionary<string, string?>(),
            [new(field.Id, new GenerationFact { Id = "acceptance", Content = fact })], [],
            MemoryProcessingMode.ExternalAi, MemorySensitivity.Internal, true);
        var request = new ContentGenerationRequest { Scope = new("acceptance", "isolated"), TemplateId = id.ToString("N"),
            Template = template, TemplateContext = context, TargetDate = default, AllowExternalProcessing = true,
            ProcessingMode = context.ProcessingMode };
        var passed = true;
        string? accepted = null;
        for (int run = 1; run <= 3; run++)
        {
            var timer = Stopwatch.StartNew();
            var result = await generator.GenerateAsync(request);
            var value = result.Fields.SingleOrDefault()?.Value ?? "";
            // Only this synthetic fact and its label were sent. Print the draft for independent scoring.
            Console.WriteLine($"run={run} elapsedMs={timer.ElapsedMilliseconds} model={result.ModelName} input={result.InputTokens} output={result.OutputTokens} draft={value}");
            passed &= value.Contains("17") && (report
                ? System.Text.RegularExpressions.Regex.IsMatch(value, @"影響(?:は|が)?(?:なし|ない|なかった|ありません(?:でした)?|認められなかった)")
                : value.Contains("公開"));
            accepted = value;
        }
        var empty = await generator.GenerateAsync(request with { TemplateContext = context with { Facts = [] } });
        Console.WriteLine($"noFactsFields={empty.Fields.Count}");
        if (passed && args.Length == 8)
        {
            var sourceHash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(args[1])));
            var saved = await new ClosedXmlSpreadsheetWriter().WriteAsync(new SpreadsheetWritePlan
            {
                Scope = request.Scope, TemplateId = request.TemplateId, GenerationId = id, SourceFilePath = args[1],
                SourceFileHash = sourceHash, OutputFilePath = args[7],
                Operations = [new CellWriteOperation { FieldId = field.Id, SheetName = sheet.Name,
                    Position = start, Value = accepted!, DataType = FieldDataType.Text }]
            });
            Console.WriteLine($"writtenCells={saved.WrittenCellCount}");
        }
        return passed && empty.Fields.Count == 0 ? 0 : 1;
    }

    private static async Task<int> QualityAsync(IAiProvider connection, string[] filter)
    {
        var manifest = File.ReadAllBytes("docs/experiments/phase6/frozen.json");
        if (Convert.ToHexStringLower(SHA256.HashData(manifest)) != "62303e126aa5364c3ba30ef7f4a8600a3a84a5af6f51677a288126a9a913d81b")
            throw new InvalidDataException();
        var provider = new MeasuredProvider(connection);
        var generator = new OjtAssistant.Application.Services.Generation.AiContentGenerator(provider, new(), new(),
            MemoryProcessingMode.ExternalAi);
        int failures = 0;
        using var doc = System.Text.Json.JsonDocument.Parse(manifest);
        foreach (var sample in doc.RootElement.EnumerateArray().Reverse())
        {
            string Get(string name) => sample.GetProperty(name).GetString()!;
            if (filter.Length > 0 && filter[0] != Get("file")) continue;
            string file = Get("path").Replace("artifacts/phase6-review-quality/", "docs/experiments/phase6/");
            if (Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file))) != Get("sha"))
                throw new InvalidDataException();
            var workbook = new ClosedXmlSpreadsheetReader().Read(file);
            foreach (bool history in new[] { false, true })
            for (int round = 1; round <= 3; round++)
            {
                var timer = Stopwatch.StartNew();
                if (filter.Length > 0 && (history != bool.Parse(filter[1]) || round != int.Parse(filter[2]))) continue;
                Console.WriteLine($"case={Get("file")} history={history} round={round}");
                try
                {
                    var analysis = new TemplateAnalysisRequest
                    {
                        Document = workbook, TargetSheetName = Get("target"), AllowAiProcessing = true,
                        ReferenceSheetNames = history ? [Get("history")] : [], StructureOnlyReferences = true
                    };
                    var definition = await new AiTemplateAnalyzer(provider).AnalyzeAsync(analysis);
                    string Address(CellPosition cell) => $"{(char)(64 + cell.Column)}{cell.Row}";
                    string Area(CellRange r) => r.Start == r.End ? Address(r.Start) : Address(r.Start) + ":" + Address(r.End);
                    var fields = definition.GetAllFields().ToArray();
                    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { analysisMs = timer.ElapsedMilliseconds,
                        fields = fields.Select(f => new { range = Area(f.Range), f.Name, f.Description,
                            evidence = f.Evidence?.Where(e => e.SheetName == Get("history") && e.Range is not null)
                                .Select(e => Area(e.Range!)) }) }));
                    var field = fields.Single(f => Address(f.Range.Start) == Get("anchor"));
                    var id = Guid.NewGuid();
                    var context = new TemplateGenerationContext(id, 1, "quality", "isolated", null, "ja-JP",
                        analysis.ReferenceSheetNames, [], new Dictionary<string, FieldCondition>(), new Dictionary<string, string?>(),
                        [new(field.Id, new GenerationFact { Id = "fact", Content = Get("fact") })], [],
                        MemoryProcessingMode.ExternalAi, MemorySensitivity.Internal, true);
                    var request = new ContentGenerationRequest { Scope = new("quality", "test"), TemplateId = id.ToString("N"),
                        Template = definition, TemplateContext = context, TargetDate = default, AllowExternalProcessing = true,
                        ProcessingMode = context.ProcessingMode };
                    timer.Restart();
                    var result = await generator.GenerateAsync(request);
                    var empty = await generator.GenerateAsync(request with { TemplateContext = context with { Facts = [] } });
                    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { generationMs = timer.ElapsedMilliseconds,
                        empty = empty.Fields.Count, results = result.Fields.Select(r =>
                            new { range = Area(fields.Single(f => f.Id == r.FieldId).Range), r.Value }) }));
                }
                catch (Exception error)
                {
                    Console.WriteLine($"failed={error.GetType().Name} elapsedMs={timer.ElapsedMilliseconds}");
                    if (++failures == 1 && provider.Calls == 1) throw;
                }
            }
        }
        return failures == 0 && provider.Calls > 0 ? 0 : 1;
    }

    private sealed class MeasuredProvider(IAiProvider inner) : IAiProvider
    {
        public int Calls { get; private set; }

        public async Task<AiResponse> GenerateAsync(AiRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;
            var response = await inner.GenerateAsync(request, cancellationToken);
            Console.WriteLine($"model={response.ModelName} input={response.InputTokens} output={response.OutputTokens}");
            return response;
        }
    }
}
