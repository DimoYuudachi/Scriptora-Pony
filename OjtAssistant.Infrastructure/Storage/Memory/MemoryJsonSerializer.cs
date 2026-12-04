using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Encodings.Web;
using System.Text.Unicode;

namespace OjtAssistant.Infrastructure.Storage.Memory;

/// <summary>
/// メモリデータのJSON変換
/// </summary>
internal static class MemoryJsonSerializer
{
    private static readonly JsonSerializerOptions Options =
        new()
        {
            PropertyNamingPolicy =
                JsonNamingPolicy.CamelCase,

            WriteIndented = true,

            Encoder = JavaScriptEncoder.Create(
                UnicodeRanges.All),

            MaxDepth = 64,

            Converters =
            {
                new JsonStringEnumConverter(
                    namingPolicy: null,
                    allowIntegerValues: false)
            }
        };

    public static string Serialize<T>(T value)
    {
        return JsonSerializer.Serialize(
            value, Options);
    }

    public static T Deserialize<T>(string json)
    {
        return JsonSerializer.Deserialize<T>(
            json, Options)
            ?? throw new InvalidDataException(
                "JSONデータを読み込めませんでした。");
    }
}
