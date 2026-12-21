using System.Text.Json;
using System.Text.Json.Serialization;
using OjtAssistant.Core.Models.Templates;

namespace OjtAssistant.Application.Services.Templates;

/// <summary>
/// AIの分析結果をテンプレート定義に変換する
/// </summary>
internal sealed class TemplateDefinitionParser
{
    private readonly TemplateAnalysisOptions _options;

    private static readonly JsonSerializerOptions
        SerializerOptions = CreateSerializerOptions();

    public TemplateDefinitionParser(
        TemplateAnalysisOptions options)
    {
        _options = options;
    }

    public TemplateDefinition Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new TemplateAnalysisException(
                "テンプレート分析結果が空です。");
        }

        if (json.Length > _options.MaxResponseCharacters)
        {
            throw new TemplateAnalysisException(
                "テンプレート分析結果が上限を超えています。") { CapacityExceeded = true };
        }

        try
        {
            return JsonSerializer.Deserialize<
                TemplateDefinition>(
                    json,
                    SerializerOptions)

                ?? throw new TemplateAnalysisException(
                    "テンプレート定義を取得できませんでした。");
        }
        catch (Exception ex) when (
            ex is JsonException or
            ArgumentException or
            InvalidOperationException)
        {
            throw new TemplateAnalysisException(
                "テンプレート定義の解析に失敗しました。",
                ex);
        }
    }

    /// <summary>
    /// JSON解析設定を生成する
    /// </summary>
    private static JsonSerializerOptions
        CreateSerializerOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,

            UnmappedMemberHandling =
                JsonUnmappedMemberHandling.Disallow,

            RespectNullableAnnotations = true,

            RespectRequiredConstructorParameters = true,

            MaxDepth = 32
        };

        options.Converters.Add(
            new JsonStringEnumConverter(
                namingPolicy: null,
                allowIntegerValues: false));

        return options;
    }
}
