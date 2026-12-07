using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using OjtAssistant.Application.Services.Generation;
using OjtAssistant.Application.Services.Templates;
using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.AI;
using OjtAssistant.Core.Models.Generation;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Templates;
using OjtAssistant.Infrastructure.AI;
using OjtAssistant.Infrastructure.Excel;

if (args.Length != 2 || args[1] is not ("check" or "mock" or "live"))
    throw new ArgumentException("Usage: Runner <phase0 directory> check|mock|live");

var root = Path.GetFullPath(args[0]);
if (args[1] == "mock")
{
    await MockExperiment.RunAsync(root);
    return;
}

bool live = args[1] == "live";
using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
    { Timeout = TimeSpan.FromMinutes(2) };
string? model = live ? Required("PHASE0_MODEL") : null;
var endpoint = live ? new Uri(Required("PHASE0_ENDPOINT"), UriKind.Absolute) : null;
if (endpoint is not null && endpoint.Scheme != Uri.UriSchemeHttps)
    throw new ArgumentException("PHASE0_ENDPOINT must use HTTPS.");
IAiProvider? remote = live ? new OpenAiCompatibleProvider(http, new AiProviderOptions
{
    Endpoint = endpoint!,
    ModelName = model!,
    ApiKey = Required("OPENAI_API_KEY")
}) : null;
var output = Path.Combine(root, "runs", $"{DateTime.UtcNow:yyyyMMddTHHmmssfffZ}-{args[1]}");
Directory.CreateDirectory(output);
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };
json.Converters.Add(new JsonStringEnumConverter());

using var annotations = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "annotations.json")));
foreach (var sample in annotations.RootElement.EnumerateArray())
{
    string file = sample.GetProperty("file").GetString()!;
    string target = sample.GetProperty("target").GetString()!;
    string history = sample.GetProperty("history").GetString()!;
    var path = Path.Combine(root, "samples", file);
    var document = new ClosedXmlSpreadsheetReader().Read(path);
    string id = Path.GetFileNameWithoutExtension(file);
    if (id == "ojt")
    {
        var learned = WeeklyReportLearner.Learn(document, target);
        var fields = learned.GetAllFields().Select(f => new { f.Name, f.Range, f.DataType }).ToArray();
        var historyFields = WeeklyReportLearner.GetMemoryFields(document.Sheets.Single(s => s.Name == history));
        if (fields.Length != 3 || historyFields.Count != 3)
            throw new InvalidDataException("Unexpected OJT baseline.");
        Save("ojt-baseline", new { fields, historyFields });

        foreach (bool sparse in new[] { false, true })
            await Run($"generation-{(sparse ? "sparse" : "empty")}", provider =>
                new AiContentGenerator(provider, new GenerationPromptBuilder(),
                    new GenerationResponseParser(), MemoryProcessingMode.ExternalAi)
                .GenerateAsync(new ContentGenerationRequest
                {
                    Scope = new MemoryScope("phase0", "synthetic"),
                    TemplateId = "phase0-ojt",
                    Template = learned,
                    TargetFieldIds = learned.GetAllFields().Select(f => f.Id).ToArray(),
                    ProcessingMode = MemoryProcessingMode.ExternalAi,
                    AllowExternalProcessing = true,
                    MaximumSensitivity = MemorySensitivity.Internal,
                    TargetDate = new DateOnly(2026, 12, 7),
                    Facts = sparse ? [new GenerationFact { Id = "fact1", Content = "確認手順を読んだ。" }] : []
                }));
    }

    foreach (bool assisted in new[] { false, true })
    {
        for (int i = 1; i <= (live ? 3 : 1); i++)
            await Run($"{id}-{(assisted ? "history" : "blank")}-{i}", provider =>
                new AiTemplateAnalyzer(provider).AnalyzeAsync(new TemplateAnalysisRequest
                {
                    Document = document,
                    TargetSheetName = target,
                    ReferenceSheetNames = assisted ? [history] : [],
                    AllowAiProcessing = true
                }));
    }
}
Console.WriteLine(output);

void Save(string name, object value) =>
    File.WriteAllText(Path.Combine(output, name + ".json"), JsonSerializer.Serialize(value, json));

async Task Run<T>(string name, Func<IAiProvider, Task<T>> action)
{
    var provider = new RecordingProvider(remote);
    var timer = Stopwatch.StartNew();
    T? result = default;
    string? error = null;
    try { result = await action(provider); }
    catch (OfflineStop) when (!live) { }
    catch (Exception ex) when (live)
    {
        error = ex.GetType().Name + (ex is AiProviderException ai && ai.StatusCode is { } status
            ? $" HTTP {(int)status}" : "");
    }
    if (!live && provider.Calls.Count == 0 && !name.StartsWith("generation-", StringComparison.Ordinal))
        throw new InvalidOperationException("Analyzer did not reach the provider boundary.");
    Save(name, new { mode = args[1], requestedModel = model, elapsedMs = timer.ElapsedMilliseconds,
        error, calls = provider.Calls, result });
}

static string Required(string name) => Environment.GetEnvironmentVariable(name)
    is { Length: > 0 } value ? value : throw new InvalidOperationException($"Set {name}.");

sealed class RecordingProvider(IAiProvider? inner) : IAiProvider
{
    public List<Call> Calls { get; } = [];

    public async Task<AiResponse> GenerateAsync(AiRequest request, CancellationToken cancellationToken = default)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(request);
        var call = new Call(Convert.ToHexString(SHA256.HashData(bytes)), request.Temperature);
        Calls.Add(call);
        if (inner is null)
            throw new OfflineStop();
        call.Response = await inner.GenerateAsync(request, cancellationToken);
        return call.Response;
    }

    public sealed record Call(string RequestSha256, double? Temperature)
    {
        public AiResponse? Response { get; set; }
    }
}

sealed class OfflineStop : Exception;
