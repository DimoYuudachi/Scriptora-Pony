using System.Text.Json;
using OjtAssistant.Core.Models.Generation;

namespace OjtAssistant.Application.Services.Generation;

/// <summary>
/// AI生成結果の解析および検証
/// </summary>
public sealed class GenerationResponseParser
{
    private const int MaximumResponseCharacters =
        1000000;

    private const int MaximumFieldCharacters =
        32767;

    private const int MaximumReasonCharacters =
        2000;

    public IReadOnlyList<GeneratedFieldValue> Parse(
        string content,
        IReadOnlySet<string> allowedFieldIds,
        IReadOnlySet<string> allowedEvidenceIds,
        IReadOnlySet<string>? historicalDraftFields = null) =>
        ParseCore(content, allowedFieldIds, allowedEvidenceIds, historicalDraftFields, advisoryEvidence: false);

    internal IReadOnlyList<GeneratedFieldValue> ParseSuggestions(string content,
        IReadOnlySet<string> allowedFieldIds, IReadOnlySet<string> allowedEvidenceIds) =>
        ParseCore(content, allowedFieldIds, allowedEvidenceIds, null, advisoryEvidence: true);

    private static IReadOnlyList<GeneratedFieldValue> ParseCore(string content, IReadOnlySet<string> allowedFieldIds,
        IReadOnlySet<string> allowedEvidenceIds, IReadOnlySet<string>? historicalDraftFields, bool advisoryEvidence)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(content);

        ArgumentNullException.ThrowIfNull(
            allowedFieldIds);

        ArgumentNullException.ThrowIfNull(
            allowedEvidenceIds);

        if (content.Length > MaximumResponseCharacters)
        {
            throw new InvalidDataException(
                "AI応答の文字数が上限を超えています。");
        }

        using var document = JsonDocument.Parse(
            content,
            new JsonDocumentOptions
            {
                MaxDepth = 16
            });

        var root = document.RootElement;

        ValidateProperties(root, "fields");

        if (!root.TryGetProperty(
                "fields", out var fields) ||
            fields.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException(
                "生成結果の形式が正しくありません。");
        }

        if (!advisoryEvidence && fields.GetArrayLength() >
            allowedFieldIds.Count)
        {
            throw new InvalidDataException(
                "生成項目数が上限を超えています。");
        }

        var results = new List<GeneratedFieldValue>();

        var processedIds = new HashSet<string>(
            StringComparer.Ordinal);

        foreach (var field in fields.EnumerateArray())
        {
            ValidateProperties(
                field,
                "fieldId",
                "value",
                "evidenceIds",
                "reason");

            var fieldId = ReadRequiredString(
                field, "fieldId");

            var value = advisoryEvidence && field.TryGetProperty("value", out var scalar) &&
                scalar.ValueKind is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False
                    ? scalar.GetRawText()
                    : advisoryEvidence ? ReadOptionalString(field, "value") : ReadRequiredString(field, "value");
            if (string.IsNullOrWhiteSpace(value))
                continue;

            if (!allowedFieldIds.Contains(fieldId))
            {
                if (advisoryEvidence)
                    continue;
                throw new InvalidDataException(
                    "許可されていない項目IDです。");
            }

            if (!processedIds.Add(fieldId))
            {
                if (advisoryEvidence)
                    continue;
                throw new InvalidDataException(
                    "生成項目IDが重複しています。");
            }

            if (value.Length > MaximumFieldCharacters)
            {
                throw new InvalidDataException(
                    "生成内容の文字数が上限を超えています。");
            }

            var evidenceIds = ReadEvidenceIds(
                field,
                allowedEvidenceIds,
                historicalDraftFields?.Contains(fieldId) == true, advisoryEvidence);

            var reason = ReadOptionalString(
                field, "reason");

            if (reason?.Length > MaximumReasonCharacters)
            {
                throw new InvalidDataException(
                    "生成理由の文字数が上限を超えています。");
            }

            results.Add(new GeneratedFieldValue
            {
                FieldId = fieldId,

                Value = value,

                EvidenceIds = evidenceIds,

                Reason = reason
            });
        }

        return results.AsReadOnly();
    }

    /// <summary>
    /// 未定義または重複したプロパティを拒否する
    /// </summary>
    private static void ValidateProperties(
        JsonElement element,
        params string[] allowedProperties)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException(
                "JSONオブジェクトが必要です。");
        }

        var seen = new HashSet<string>(
            StringComparer.Ordinal);

        foreach (var property in
                 element.EnumerateObject())
        {
            if (!allowedProperties.Contains(
                    property.Name,
                    StringComparer.Ordinal) ||
                !seen.Add(property.Name))
            {
                throw new InvalidDataException(
                    "未定義または重複したプロパティです。");
            }
        }
    }

    private static string ReadRequiredString(
        JsonElement element,
        string propertyName)
    {
        if (!element.TryGetProperty(
                propertyName, out var property) ||
            property.ValueKind != JsonValueKind.String)
        {
            throw new InvalidDataException(
                "必須項目の形式が正しくありません。");
        }

        var value = property.GetString();

        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidDataException(
                "必須項目が空です。");
        }

        return value;
    }

    private static string? ReadOptionalString(
        JsonElement element,
        string propertyName)
    {
        if (!element.TryGetProperty(
                propertyName, out var property) ||
            property.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (property.ValueKind != JsonValueKind.String)
        {
            throw new InvalidDataException(
                "項目の形式が正しくありません。");
        }

        return property.GetString();
    }

    /// <summary>
    /// 生成内容の根拠IDを検証する
    /// </summary>
    private static IReadOnlyList<string> ReadEvidenceIds(
        JsonElement field,
        IReadOnlySet<string> allowedEvidenceIds,
        bool allowHistoricalDraft, bool advisoryEvidence)
    {
        if (!field.TryGetProperty(
                "evidenceIds", out var evidence) ||
            evidence.ValueKind != JsonValueKind.Array)
        {
            if (advisoryEvidence)
                return [];
            throw new InvalidDataException(
                "根拠IDの形式が正しくありません。");
        }

        var ids = new HashSet<string>(
            StringComparer.Ordinal);

        foreach (var item in evidence.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                if (advisoryEvidence)
                    continue;
                throw new InvalidDataException(
                    "根拠IDの形式が正しくありません。");
            }

            var id = item.GetString();

            if (string.IsNullOrWhiteSpace(id) ||
                !allowedEvidenceIds.Contains(id))
            {
                if (advisoryEvidence)
                    continue;
                throw new InvalidDataException(
                    "存在しない根拠IDが指定されています。");
            }

            if (!ids.Add(id) && !advisoryEvidence)
            {
                throw new InvalidDataException(
                    "根拠IDが重複しています。");
            }
        }

        if (ids.Count == 0 && !allowHistoricalDraft && !advisoryEvidence)
        {
            throw new InvalidDataException(
                "生成内容に根拠がありません。");
        }

        return ids.ToList().AsReadOnly();
    }
}

