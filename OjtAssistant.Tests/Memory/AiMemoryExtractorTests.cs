using OjtAssistant.Application.Services.Memory;
using OjtAssistant.Core.Models.AI;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Workflow;
using OjtAssistant.Tests.Templates;
using OjtAssistant.Tests.Workflow;
using Xunit;
using System.Net;
using System.Text;
using System.Text.Json;
using OjtAssistant.Infrastructure.AI;
using OjtAssistant.Tests.AI;

namespace OjtAssistant.Tests.Memory;

public sealed class AiMemoryExtractorTests
{
    private const string ValidResponse = """
    {
      "candidates": [
        {
          "kind": "UserPreference",
          "title": "文章の表現",
          "content": "簡潔な日本語で記載する。",
          "evidence": "簡潔な日本語で記載してください。",
          "confidence": 0.95,
          "isExplicitlyStated": true
        }
      ]
    }
    """;

    private static MemoryExtractionRequest CreateRequest()
    {
        var request = WorkflowTestFactory.CreateRequest();

        var generation =
            WorkflowTestFactory.CreateGeneration(request);

        var draft = new WorkflowDraft
        {
            Scope = request.Scope,
            TemplateId = request.TemplateId,
            Template = request.Template,
            Generation = generation,
            SourceFilePath = "source.xlsx",
            SourceFileHash = new string('A', 64)
        };

        var exportRequest =
            WorkflowTestFactory.CreateExportRequest(
                draft,
                "output.xlsx");

        return new MemoryExtractionRequest
        {
            Scope = request.Scope,

            Checkpoint = new WorkflowCheckpoint
            {
                Draft = draft,
                IsCompleted = true,
                OutputFilePath = "output.xlsx",
                ApprovedFields = exportRequest.ApprovedFields
            },

            ExplicitInstructions = new[]
            {
                "簡潔な日本語で記載してください。"
            }
        };
    }

    [Fact]
    public async Task ExtractAsync_ExternalProcessingWithoutPermissionDoesNotCallProvider()
    {
        var provider = new JsonFailureProvider();
        var extractor = new AiMemoryExtractor(provider, new MemoryCandidateValidator(), MemoryProcessingMode.ExternalAi);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => extractor.ExtractAsync(CreateRequest()));

        Assert.Equal(0, provider.Calls);
    }

    [Fact]
    public async Task ExtractAsync_ExternalPayloadFiltersExistingMemories()
    {
        var provider = new StubAiProvider("""{"candidates":[]}""");
        var extractor = new AiMemoryExtractor(provider, new MemoryCandidateValidator(),
            MemoryProcessingMode.ExternalAi, allowExternalProcessing: true);
        var request = CreateRequest();
        var allowed = new MemoryEntry
        {
            Scope = request.Scope, Title = "approved", Content = "allowed",
            Sensitivity = MemorySensitivity.Internal, Status = MemoryStatus.Confirmed
        };

        await extractor.ExtractAsync(request with
        {
            ExistingMemories = [allowed,
                allowed with { Content = "private", Sensitivity = MemorySensitivity.Confidential },
                allowed with { Content = "inferred", Status = MemoryStatus.PendingReview }]
        });

        using var payload = JsonDocument.Parse(provider.LastRequest!.Messages[1].Content);
        Assert.Equal(new[] { "allowed", "private" }, payload.RootElement.GetProperty("existingMemories").EnumerateArray().Select(item => item.GetString()));
    }

    [Fact]
    public async Task ExtractAsync_RetriesProviderJsonFailure()
    {
        var provider = new JsonFailureProvider();
        var extractor = new AiMemoryExtractor(provider, new MemoryCandidateValidator());
        var result = await extractor.ExtractAsync(CreateRequest());
        Assert.Empty(result.Candidates);
        Assert.Equal(2, provider.Calls);
    }

    private sealed class JsonFailureProvider : OjtAssistant.Core.Interfaces.IAiProvider
    {
        public int Calls { get; private set; }
        public Task<AiResponse> GenerateAsync(AiRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;
            if (Calls == 1) throw new JsonException("Synthetic malformed response");
            return Task.FromResult(new AiResponse { Content = """{"candidates":[]}""", ModelName = "test" });
        }
    }
    [Fact]
    public async Task ExtractAsync_ReturnsValidCandidate()
    {
        var provider = new StubAiProvider(ValidResponse);

        var extractor = new AiMemoryExtractor(
            provider,
            new MemoryCandidateValidator());

        var request = CreateRequest();

        var result = await extractor.ExtractAsync(request);

        var candidate = Assert.Single(result.Candidates);

        Assert.Equal(request.Scope, result.Scope);

        Assert.Equal(
            request.Checkpoint.Draft.Id,
            result.SourceDraftId);

        Assert.Equal(
            MemoryCandidateKind.UserPreference,
            candidate.Kind);

        Assert.Equal("文章の表現", candidate.Title);

        Assert.Equal(
            "簡潔な日本語で記載する。",
            candidate.Content);

        Assert.Equal(
            "簡潔な日本語で記載してください。",
            candidate.Evidence);

        Assert.Equal(0.95, candidate.Confidence);
        Assert.True(candidate.IsExplicitlyStated);

        Assert.Equal(1, provider.CallCount);

        Assert.NotNull(provider.LastRequest);
        Assert.True(provider.LastRequest.RequireJson);

        Assert.Equal(
            AiRole.System,
            provider.LastRequest.Messages[0].Role);

        Assert.Equal(
            AiRole.User,
            provider.LastRequest.Messages[1].Role);
    }

    [Fact]
    public async Task ExtractAsync_ReturnsEmptyCandidates()
    {
        var provider = new StubAiProvider("""{"candidates":[]}""");

        var extractor = new AiMemoryExtractor(
            provider,
            new MemoryCandidateValidator());

        var result = await extractor.ExtractAsync(
            CreateRequest());

        Assert.Empty(result.Candidates);
        Assert.Equal(1, provider.CallCount);
    }

    [Theory]
    [InlineData("instruction:0")]
    [InlineData("approved:0")]
    public async Task ExtractAsync_UsesOriginalSourceInsteadOfAiQuotation(string sourceId)
    {
        var response = ValidResponse.Replace("\"evidence\": \"簡潔な日本語で記載してください。\"",
            $"\"sourceId\": \"{sourceId}\"");
        var provider = new StubAiProvider(response);
        var request = CreateRequest();
        var result = await new AiMemoryExtractor(provider, new MemoryCandidateValidator()).ExtractAsync(request);
        var expected = sourceId == "instruction:0" ? request.ExplicitInstructions[0] : request.Checkpoint.ApprovedFields[0].Value;
        Assert.Equal(expected, Assert.Single(result.Candidates).Evidence);
        using var prompt = JsonDocument.Parse(provider.LastRequest!.Messages[1].Content);
        Assert.Contains(prompt.RootElement.GetProperty("sources").EnumerateArray(),
            source => source.GetProperty("sourceId").GetString() == sourceId && source.GetProperty("text").GetString() == expected);
        Assert.Equal(1, provider.CallCount);
    }

    [Theory]
    [InlineData("instruction:99")]
    [InlineData("existing:0")]
    [InlineData("")]
    public async Task ExtractAsync_RejectsUnknownSourceEvenWithValidLegacyQuote(string sourceId)
    {
        var response = ValidResponse.Replace("\"evidence\":", $"\"sourceId\":\"{sourceId}\",\"evidence\":");
        var extractor = new AiMemoryExtractor(new StubAiProvider(response), new MemoryCandidateValidator());
        await Assert.ThrowsAsync<InvalidDataException>(() => extractor.ExtractAsync(CreateRequest()));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("invalid json")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("[{}]")]
    [InlineData("[]")]
    [InlineData("""{"candidates":null}""")]
    [InlineData("""{"candidates":[null]}""")]
    [InlineData("""{"candidates":[{}]}""")]
    [InlineData("""{"candidates":"invalid"}""")]
    public async Task ExtractAsync_RejectsInvalidResponse(
        string response)
    {
        var provider = new StubAiProvider(response);

        var extractor = new AiMemoryExtractor(
            provider,
            new MemoryCandidateValidator());

        await Assert.ThrowsAsync<InvalidDataException>(
            () => extractor.ExtractAsync(CreateRequest()));
    }

    [Fact]
    public async Task ExtractAsync_RejectsFabricatedEvidence()
    {
        var response = ValidResponse.Replace(
            "簡潔な日本語で記載してください。",
            "AWSの資格を取得した。");

        var provider = new StubAiProvider(response);

        var extractor = new AiMemoryExtractor(
            provider,
            new MemoryCandidateValidator());

        await Assert.ThrowsAsync<InvalidDataException>(
            () => extractor.ExtractAsync(CreateRequest()));
    }

    [Fact]
    public async Task ExtractAsync_RejectsIncompleteTask()
    {
        var provider = new StubAiProvider(ValidResponse);

        var extractor = new AiMemoryExtractor(
            provider,
            new MemoryCandidateValidator());

        var request = CreateRequest();

        request = request with
        {
            Checkpoint = request.Checkpoint with
            {
                IsCompleted = false
            }
        };

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => extractor.ExtractAsync(request));

        Assert.Equal(0, provider.CallCount);
    }

    [Fact]
    public async Task ExtractAsync_RemovesExistingMemory()
    {
        var provider = new StubAiProvider(ValidResponse);

        var extractor = new AiMemoryExtractor(
            provider,
            new MemoryCandidateValidator());

        var request = CreateRequest();

        request = request with
        {
            ExistingMemories = new[]
            {
                new MemoryEntry
                {
                    Scope = request.Scope,
                    Title = "文章の表現",
                    Content = "簡潔な日本語で記載する。",
                    Status = MemoryStatus.Confirmed
                }
            }
        };

        var result = await extractor.ExtractAsync(request);

        Assert.Empty(result.Candidates);
    }

    [Fact]
    public async Task ExtractAsync_RespectsCancellation()
    {
        var provider = new StubAiProvider(ValidResponse);

        var extractor = new AiMemoryExtractor(
            provider,
            new MemoryCandidateValidator());

        using var cancellation = new CancellationTokenSource();

        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => extractor.ExtractAsync(
                CreateRequest(),
                cancellation.Token));

        Assert.Equal(0, provider.CallCount);
    }

    [Fact]
    public async Task ExtractAsync_WorksWithOpenAiCompatibleProvider()
    {
        using var handler = new StubHttpMessageHandler(
            async (request, token) =>
            {
                var body = await request.Content!
                    .ReadAsStringAsync(token);

                using var document = JsonDocument.Parse(body);

                var root = document.RootElement;

                Assert.Equal(
                    "json_object",
                    root.GetProperty("response_format")
                        .GetProperty("type")
                        .GetString());

                Assert.Equal(
                    "test-model",
                    root.GetProperty("model").GetString());

                var responseJson = JsonSerializer.Serialize(new
                {
                    model = "test-model",

                    choices = new[]
                    {
                    new
                    {
                        finish_reason = "stop",

                        message = new
                        {
                            content = ValidResponse
                        }
                    }
                    }
                });

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        responseJson,
                        Encoding.UTF8,
                        "application/json")
                };
            });

        using var client = new HttpClient(handler);

        var provider = new OpenAiCompatibleProvider(
            client,
            new AiProviderOptions
            {
                Endpoint = new Uri(
                    "https://example.com/v1/chat/completions"),

                ModelName = "test-model"
            });

        var extractor = new AiMemoryExtractor(
            provider,
            new MemoryCandidateValidator());

        var request = CreateRequest();

        var result = await extractor.ExtractAsync(request);

        var candidate = Assert.Single(result.Candidates);

        Assert.Equal(request.Scope, result.Scope);

        Assert.Equal(
            request.Checkpoint.Draft.Id,
            result.SourceDraftId);

        Assert.Equal(
            MemoryCandidateKind.UserPreference,
            candidate.Kind);

        Assert.Equal(
            "簡潔な日本語で記載する。",
            candidate.Content);

        Assert.Equal(
            "簡潔な日本語で記載してください。",
            candidate.Evidence);

        Assert.Equal(0.95, candidate.Confidence);
        Assert.True(candidate.IsExplicitlyStated);
    }
}
