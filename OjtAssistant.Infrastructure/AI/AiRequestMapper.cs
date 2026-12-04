using OjtAssistant.Core.Models.AI;

namespace OjtAssistant.Infrastructure.AI;

/// <summary>
/// AIリクエストをAPI形式に変換する
/// </summary>
internal static class AiRequestMapper
{
    public static Dictionary<string, object> Map(
        AiRequest request,
        AiProviderOptions options)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.Messages.Count == 0)
        {
            throw new ArgumentException(
                "メッセージが指定されていません。");
        }

        var payload = new Dictionary<string, object>
        {
            ["model"] = options.ModelName,

            ["messages"] = request.Messages
                .Select(message => new
                {
                    role = MapRole(message.Role),
                    content = message.Content
                })
                .ToArray(),

            ["stream"] = false
        };

        if (request.RequireJson)
        {
            payload["response_format"] = new
            {
                type = "json_object"
            };
        }

        if (request.Temperature.HasValue)
        {
            payload["temperature"] =
                request.Temperature.Value;
        }

        if (request.MaxOutputTokens.HasValue)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(
                request.MaxOutputTokens.Value, 1);

            payload[options.MaxOutputTokensParameter] =
                request.MaxOutputTokens.Value;
        }

        return payload;
    }

    /// <summary>
    /// メッセージの役割を変換する
    /// </summary>
    private static string MapRole(AiRole role)
    {
        return role switch
        {
            AiRole.System => "system",
            AiRole.User => "user",
            AiRole.Assistant => "assistant",

            _ => throw new ArgumentOutOfRangeException(
                nameof(role))
        };
    }
}
