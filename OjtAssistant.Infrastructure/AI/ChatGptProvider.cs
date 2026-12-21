#pragma warning disable OPENAI001
using System.ClientModel;
using System.Text;
using OpenAI.Responses;
using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.AI;

namespace OjtAssistant.Infrastructure.AI;

/// <summary>
/// ChatGPTの契約プランを利用するAIプロバイダー
/// </summary>
public sealed class ChatGptProvider : IAiProvider
{
    private readonly ChatGptTokens _tokens;
    private readonly string _modelName;
    private readonly ResponsesClient _client;

    public ChatGptProvider(
        ChatGptTokens tokens,
        string modelName, ResponsesClient? client = null)
    {
        _tokens = tokens
            ?? throw new ArgumentNullException(nameof(tokens));

        ArgumentException.ThrowIfNullOrWhiteSpace(modelName);

        _modelName = modelName;
        _client = client ?? new ResponsesClient(new ApiKeyCredential(tokens.AccessToken));
    }

    public async Task<AiResponse> GenerateAsync(
        AiRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        cancellationToken.ThrowIfCancellationRequested();

        if (_tokens.IsExpired)
        {
            throw new UnauthorizedAccessException(
                "ChatGPTに再ログインしてください。");
        }

        if (!_tokens.CanUseChatGptPlan)
        {
            throw new UnauthorizedAccessException(
                "ChatGPTプランを利用できません。");
        }

        var messages = request.Messages
            .Select(message => message.Role switch
            {
                AiRole.System =>
                    ResponseItem.CreateDeveloperMessageItem(
                        message.Content),

                AiRole.User =>
                    ResponseItem.CreateUserMessageItem(
                        message.Content),

                AiRole.Assistant =>
                    ResponseItem.CreateAssistantMessageItem(
                        message.Content),

                _ => throw new NotSupportedException(
                    $"未対応のロール：{message.Role}")
            })
            .ToList();

        if (request.RequireJson)
        {
            messages.Insert(
                0,
                ResponseItem.CreateDeveloperMessageItem(
                    "JSONオブジェクトのみを返してください。" +
                    "Markdownのコードブロックは使用しないでください。"));
        }

        var options = new CreateResponseOptions(
            _modelName,
            messages)
        {
            StreamingEnabled = true,
            StoredOutputEnabled = false,
            MaxOutputTokenCount = request.MaxOutputTokens
        };

        var content = new StringBuilder();
        var completed = false;
        var responseModel = string.Empty;
        int? inputTokens = null, outputTokens = null;

        var updates = await _client.CreateResponseStreamingAsync(
    options,
    cancellationToken);

        await foreach (var update in updates)
        {
            switch (update)
            {
                case StreamingResponseOutputTextDeltaUpdate delta:
                    content.Append(delta.Delta);
                    break;

                case StreamingResponseCompletedUpdate final:
                    responseModel = final.Response.Model ?? string.Empty;
                    inputTokens = final.Response.Usage?.InputTokenCount;
                    outputTokens = final.Response.Usage?.OutputTokenCount;
                    completed = true;
                    break;

                case StreamingResponseFailedUpdate failed:
                    // A failed stream can carry a usage limit over HTTP 200. Never echo provider text.
                    var code = failed.Response.Error?.Code.ToString();
                    if (code is "subscription_sharing_usage_limit_exceeded" or "usage_limit_reached" or
                        "rate_limit_exceeded" or "insufficient_quota")
                        throw new AiProviderException("AIの応答生成に失敗しました。") { UsageLimitCode = code };
                    throw new InvalidOperationException("AIの応答生成に失敗しました。");

                case StreamingResponseIncompleteUpdate incomplete when
                    incomplete.Response.IncompleteStatusDetails?.Reason == ResponseIncompleteStatusReason.MaxOutputTokens:
                    throw new AiCapacityException("AIの応答が出力上限に達しました。");

                case StreamingResponseIncompleteUpdate:
                    throw new InvalidOperationException(
                        "AIの応答生成が完了しませんでした。");
            }
        }

        if (!completed)
        {
            throw new InvalidDataException(
                "AIの応答が途中で終了しました。");
        }

        var result = content.ToString();

        if (string.IsNullOrWhiteSpace(result))
        {
            throw new InvalidDataException(
                "AIの応答が空です。");
        }

        if (request.RequireJson)
        {
            using var document =
                System.Text.Json.JsonDocument.Parse(result);

            if (document.RootElement.ValueKind !=
                System.Text.Json.JsonValueKind.Object)
            {
                throw new InvalidDataException(
                    "JSONオブジェクトが必要です。");
            }
        }

        return new AiResponse
        {
            Content = result,
            ModelName = responseModel, InputTokens = inputTokens, OutputTokens = outputTokens
        };
    }
}
#pragma warning restore OPENAI001
