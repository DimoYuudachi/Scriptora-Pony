using System.Net;
using System.Text;
using System.Text.Json;
using OjtAssistant.Core.Models.AI;
using OjtAssistant.Infrastructure.AI;
using Xunit;

namespace OjtAssistant.Tests.AI;

public sealed class OpenAiCompatibleProviderTests
{
    private static AiProviderOptions CreateOptions()
    {
        return new AiProviderOptions
        {
            Endpoint = new Uri(
                "https://example.com/v1/chat/completions"),

            ModelName = "test-model",

            ApiKey = "test-key"
        };
    }

    private static AiRequest CreateRequest(
        bool requireJson = false)
    {
        return new AiRequest
        {
            Messages = new[]
            {
                new AiMessage(
                    AiRole.System,
                    "JSON形式で回答してください。"),

                new AiMessage(
                    AiRole.User,
                    "テストメッセージ")
            },

            RequireJson = requireJson
        };
    }

    private static HttpResponseMessage CreateResponse(
        string content,
        string finishReason = "stop")
    {
        string json = JsonSerializer.Serialize(new
        {
            model = "test-model",

            choices = new[]
            {
                new
                {
                    finish_reason = finishReason,

                    message = new
                    {
                        content
                    }
                }
            },

            usage = new
            {
                prompt_tokens = 100,
                completion_tokens = 20
            }
        });

        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                json,
                Encoding.UTF8,
                "application/json")
        };
    }

    [Fact]
    public async Task GenerateAsync_ReturnsContent()
    {
        using var handler = new StubHttpMessageHandler(
            (_, _) => Task.FromResult(
                CreateResponse("テスト結果")));

        using var client = new HttpClient(handler);

        var provider = new OpenAiCompatibleProvider(
            client, CreateOptions());

        var result = await provider.GenerateAsync(
            CreateRequest());

        Assert.Equal("テスト結果", result.Content);
        Assert.Equal("test-model", result.ModelName);
        Assert.Equal(100, result.InputTokens);
        Assert.Equal(20, result.OutputTokens);
    }

    [Fact]
    public async Task GenerateAsync_SendsCorrectRequest()
    {
        using var handler = new StubHttpMessageHandler(
            async (request, token) =>
            {
                Assert.Equal(
                    HttpMethod.Post, request.Method);

                Assert.Equal(
                    "Bearer",
                    request.Headers.Authorization?.Scheme);

                Assert.Equal(
                    "test-key",
                    request.Headers.Authorization?.Parameter);

                string body = await request.Content!
                    .ReadAsStringAsync(token);

                using var document = JsonDocument.Parse(body);

                var root = document.RootElement;

                Assert.Equal(
                    "test-model",
                    root.GetProperty("model").GetString());

                Assert.Equal(
                    "json_object",
                    root.GetProperty("response_format")
                        .GetProperty("type").GetString());

                Assert.Equal(
                    "system",
                    root.GetProperty("messages")[0]
                        .GetProperty("role").GetString());

                return CreateResponse(
                    "{\"result\":\"success\"}");
            });

        using var client = new HttpClient(handler);

        var provider = new OpenAiCompatibleProvider(
            client, CreateOptions());

        var result = await provider.GenerateAsync(
            CreateRequest(requireJson: true));

        Assert.NotEmpty(result.Content);
    }

    [Fact]
    public async Task GenerateAsync_RejectsInvalidJson()
    {
        using var handler = new StubHttpMessageHandler(
            (_, _) => Task.FromResult(
                CreateResponse("Invalid JSON")));

        using var client = new HttpClient(handler);

        var provider = new OpenAiCompatibleProvider(
            client, CreateOptions());

        await Assert.ThrowsAsync<AiProviderException>(
            () => provider.GenerateAsync(
                CreateRequest(requireJson: true)));
    }

    [Fact]
    public async Task GenerateAsync_RejectsEmptyContent()
    {
        using var handler = new StubHttpMessageHandler(
            (_, _) => Task.FromResult(
                CreateResponse("")));

        using var client = new HttpClient(handler);

        var provider = new OpenAiCompatibleProvider(
            client, CreateOptions());

        await Assert.ThrowsAsync<AiProviderException>(
            () => provider.GenerateAsync(
                CreateRequest()));
    }

    [Fact]
    public async Task GenerateAsync_HandlesHttpError()
    {
        using var handler = new StubHttpMessageHandler(
            (_, _) => Task.FromResult(
                new HttpResponseMessage(
                    HttpStatusCode.Unauthorized)));

        using var client = new HttpClient(handler);

        var provider = new OpenAiCompatibleProvider(
            client, CreateOptions());

        var exception =
            await Assert.ThrowsAsync<AiProviderException>(
                () => provider.GenerateAsync(
                    CreateRequest()));

        Assert.Equal(
            HttpStatusCode.Unauthorized,
            exception.StatusCode);
    }

    [Fact]
    public async Task GenerateAsync_RejectsTruncatedResponse()
    {
        using var handler = new StubHttpMessageHandler(
            (_, _) => Task.FromResult(
                CreateResponse("途中の応答", "length")));

        using var client = new HttpClient(handler);

        var provider = new OpenAiCompatibleProvider(
            client, CreateOptions());

        await Assert.ThrowsAsync<AiProviderException>(
            () => provider.GenerateAsync(
                CreateRequest()));
    }

    [Fact]
    public async Task GenerateAsync_MarksMachineReadableContextOverflow()
    {
        using var handler = new StubHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(
            HttpStatusCode.BadRequest) { Content = new StringContent("""{"error":{"code":"context_length_exceeded"}}""") }));
        using var client = new HttpClient(handler);
        var provider = new OpenAiCompatibleProvider(client, CreateOptions());
        var failure = await Assert.ThrowsAsync<AiProviderException>(() => provider.GenerateAsync(CreateRequest()));
        Assert.IsType<AiCapacityException>(failure.InnerException);
    }

    [Fact]
    public async Task GenerateAsync_SupportsCancellation()
    {
        using var handler = new StubHttpMessageHandler(
            async (_, token) =>
            {
                await Task.Delay(
                    Timeout.Infinite, token);

                return CreateResponse("result");
            });

        using var client = new HttpClient(handler);

        using var cts = new CancellationTokenSource();

        var provider = new OpenAiCompatibleProvider(
            client, CreateOptions());

        var task = provider.GenerateAsync(
            CreateRequest(), cts.Token);

        cts.Cancel();

        await Assert.ThrowsAnyAsync<
            OperationCanceledException>(() => task);
    }
}
