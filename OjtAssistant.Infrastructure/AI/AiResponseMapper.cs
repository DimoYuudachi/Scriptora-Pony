using System.Text.Json;
using OjtAssistant.Core.Models.AI;

namespace OjtAssistant.Infrastructure.AI;

/// <summary>
/// APIレスポンスをドメインモデルに変換する
/// </summary>
internal static class AiResponseMapper
{
    public static AiResponse Map(
        string json,
        bool requireJson)
    {
        try
        {
            using var document = JsonDocument.Parse(json);

            var root = document.RootElement;

            var choice = root
                .GetProperty("choices")[0];

            var finishReason = ReadString(
                choice, "finish_reason");

            if (finishReason == "length")
                throw new AiProviderException("AIの応答が正常に完了しませんでした。",
                    innerException: new AiCapacityException("AIの応答が出力上限に達しました。"));

            if (finishReason == "content_filter")
            {
                throw new AiProviderException(
                    "AIの応答が正常に完了しませんでした。");
            }

            var message = choice.GetProperty("message");

            var content = ReadString(message, "content");

            if (string.IsNullOrWhiteSpace(content))
            {
                throw new AiProviderException(
                    "AIから有効な応答が返されませんでした。");
            }

            // JSON形式が要求された場合は構文を検証する
            if (requireJson)
            {
                using var contentDocument =
                    JsonDocument.Parse(content);

                if (contentDocument.RootElement.ValueKind
                    != JsonValueKind.Object)
                {
                    throw new AiProviderException(
                        "AIの応答がJSONオブジェクトではありません。");
                }
            }

            int? inputTokens = null;
            int? outputTokens = null;

            if (root.TryGetProperty("usage", out var usage) &&
                usage.ValueKind == JsonValueKind.Object)
            {
                inputTokens = ReadInt(
                    usage, "prompt_tokens");

                outputTokens = ReadInt(
                    usage, "completion_tokens");
            }

            return new AiResponse
            {
                Content = content,

                ModelName =
                    ReadString(root, "model") ?? "",

                InputTokens = inputTokens,

                OutputTokens = outputTokens
            };
        }
        catch (Exception ex) when (
            ex is JsonException or
            KeyNotFoundException or
            InvalidOperationException or
            IndexOutOfRangeException)
        {
            throw new AiProviderException(
                "AIレスポンスの解析に失敗しました。",
                innerException: ex);
        }
    }

    private static string? ReadString(
        JsonElement element,
        string propertyName)
    {
        if (element.TryGetProperty(
                propertyName, out var value) &&
            value.ValueKind == JsonValueKind.String)
        {
            return value.GetString();
        }

        return null;
    }

    private static int? ReadInt(
        JsonElement element,
        string propertyName)
    {
        if (element.TryGetProperty(
                propertyName, out var value) &&
            value.ValueKind == JsonValueKind.Number &&
            value.TryGetInt32(out int result))
        {
            return result;
        }

        return null;
    }
}
