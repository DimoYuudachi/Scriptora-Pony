#pragma warning disable OPENAI001
using System.ClientModel;
using System.ClientModel.Primitives;
using System.Net;
using System.Text;
using System.Text.Json;
using OpenAI.Responses;
using OjtAssistant.Core.Models.AI;
using OjtAssistant.Infrastructure.AI;
using Xunit;

namespace OjtAssistant.Tests.AI;

public sealed class ChatGptProviderTests
{
    [Theory]
    [InlineData("server-confirmed-model", "server-confirmed-model")]
    [InlineData(null, "")]
    public async Task ReportsServerModelInsteadOfEchoingRequest(string? serverModel, string expected)
    {
        var handler = new StreamingHandler(serverModel);
        using var http = new HttpClient(handler);
        var client = new ResponsesClient(new ApiKeyCredential("test"), new ResponsesClientOptions
        {
            Endpoint = new Uri("https://example.invalid/v1"),
            Transport = new HttpClientPipelineTransport(http)
        });
        var provider = new ChatGptProvider(new ChatGptTokens
        {
            AccessToken = "test", IdToken = "test", TokenType = "Bearer",
            Scope = "chatgpt.tokens.use.direct", ExpiresAt = DateTimeOffset.UtcNow.AddHours(1)
        }, "requested-alias", client);
        var response = await provider.GenerateAsync(new AiRequest { Messages = [new(AiRole.User, "test")] });
        Assert.Equal("requested-alias", handler.RequestedModel);
        Assert.Equal(expected, response.ModelName);
        Assert.Equal("hello", response.Content);
    }

    [Theory]
    [InlineData("subscription_sharing_usage_limit_exceeded")]
    [InlineData("rate_limit_exceeded")]
    public async Task StreamLimitIsNotAuthenticationFailure(string code)
    {
        using var http = new HttpClient(new StreamingHandler("mock", code));
        var client = new ResponsesClient(new ApiKeyCredential("test"), new ResponsesClientOptions
        {
            Endpoint = new Uri("https://example.invalid/v1"), Transport = new HttpClientPipelineTransport(http)
        });
        var provider = new ChatGptProvider(new ChatGptTokens
        {
            AccessToken = "test", IdToken = "test", TokenType = "Bearer",
            Scope = "chatgpt.tokens.use.direct", ExpiresAt = DateTimeOffset.UtcNow.AddHours(1)
        }, "mock", client);
        var error = await Assert.ThrowsAsync<AiProviderException>(() =>
            provider.GenerateAsync(new AiRequest { Messages = [new(AiRole.User, "test")] }));
        Assert.Equal(code, error.UsageLimitCode);
        Assert.Null(error.StatusCode);
        Assert.DoesNotContain("private detail", error.ToString());
    }

    private sealed class StreamingHandler(string? model, string? failure = null) : HttpMessageHandler
    {
        public string? RequestedModel { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            RequestedModel = body.RootElement.GetProperty("model").GetString();
            if (failure is not null)
            {
                var failed = JsonSerializer.Serialize(new
                {
                    type = "response.failed", sequence_number = 1,
                    response = new { id = "resp_test", @object = "response", created_at = 1_780_000_000,
                        status = "failed", model, output = Array.Empty<object>(), error = new { code = failure, message = "private detail" } }
                });
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($"event: response.failed\ndata: {failed}\n\n", Encoding.UTF8, "text/event-stream")
                };
            }
            var completed = JsonSerializer.Serialize(new
            {
                type = "response.completed", sequence_number = 2,
                response = new { id = "resp_test", @object = "response", created_at = 1_780_000_000,
                    status = "completed", model, output = Array.Empty<object>() }
            });
            var delta = "{\"type\":\"response.output_text.delta\",\"sequence_number\":1,\"delta\":\"hello\",\"item_id\":\"msg_test\",\"output_index\":0,\"content_index\":0}";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($"event: response.output_text.delta\ndata: {delta}\n\nevent: response.completed\ndata: {completed}\n\n", Encoding.UTF8, "text/event-stream")
            };
        }
    }
}
#pragma warning restore OPENAI001
