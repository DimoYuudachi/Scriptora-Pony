using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.Documents;
using OjtAssistant.Core.Models.History;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Templates;

namespace OjtAssistant.Application.Services.History;

/// <summary>
/// スプレッドシートから過去の記載事例を抽出する
/// </summary>
public sealed class HistoricalExampleExtractor
    : IHistoricalExampleExtractor
{
    public IReadOnlyList<HistoricalExample> Extract(
        HistoricalExtractionRequest request,
        CancellationToken cancellationToken = default)
    {
        ValidateRequest(request);

        cancellationToken.ThrowIfCancellationRequested();

        var fields = GetTargetFields(request);

        var results = new List<HistoricalExample>();

        foreach (var source in request.Sources)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!CanUseSource(source, request))
            {
                continue;
            }

            var sheet = FindSheet(
                request.Document,
                source.SheetName);

            if (sheet.IsHidden &&
                !request.IncludeHiddenSheets)
            {
                continue;
            }

            var values = ExtractFields(
                sheet,
                fields,
                request,
                cancellationToken);

            // 記載内容がない事例は使用しない
            if (values.All(field =>
                string.IsNullOrWhiteSpace(field.Value)))
            {
                continue;
            }

            results.Add(new HistoricalExample
            {
                Id = CreateStableId(request, source),

                Scope = request.Scope,

                TemplateId = request.TemplateId,

                DocumentId = source.DocumentId,

                RecordDate = source.RecordDate,

                Sensitivity = source.Sensitivity,

                Fields = values
            });
        }

        return results
            .OrderByDescending(example =>
                example.RecordDate)
            .ThenBy(example => example.Id)
            .ToList()
            .AsReadOnly();
    }

    /// <summary>
    /// 抽出要求を検証する
    /// </summary>
    private static void ValidateRequest(
        HistoricalExtractionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        ArgumentNullException.ThrowIfNull(request.Scope);

        ArgumentNullException.ThrowIfNull(request.Document);

        ArgumentNullException.ThrowIfNull(request.Template);

        ArgumentNullException.ThrowIfNull(request.Sources);

        ArgumentNullException.ThrowIfNull(
            request.TargetFieldIds);

        ArgumentException.ThrowIfNullOrWhiteSpace(
            request.TemplateId);

        if (request.TargetDate == default)
        {
            throw new ArgumentException(
                "対象日が指定されていません。");
        }

        if (request.MaximumSources <= 0 ||
            request.MaximumSources > 1000)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request.MaximumSources));
        }

        if (request.Sources.Count >
            request.MaximumSources)
        {
            throw new InvalidDataException(
                "抽出対象のシート数が上限を超えています。");
        }

        if (request.MaximumFieldCharacters <= 0 ||
            request.MaximumFieldCharacters > 100000)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request.MaximumFieldCharacters));
        }

        var sourceKeys = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase);

        foreach (var source in request.Sources)
        {
            ArgumentNullException.ThrowIfNull(source);

            ArgumentException.ThrowIfNullOrWhiteSpace(
                source.DocumentId);

            ArgumentException.ThrowIfNullOrWhiteSpace(
                source.SheetName);

            if (source.RecordDate == default)
            {
                throw new InvalidDataException(
                    "記録日が指定されていません。");
            }

            if (!Enum.IsDefined(source.Sensitivity))
            {
                throw new InvalidDataException(
                    "機密区分が正しくありません。");
            }

            if (!sourceKeys.Add(source.SheetName))
            {
                throw new InvalidDataException(
                    "抽出対象のシートが重複しています。");
            }
        }
    }

    /// <summary>
    /// 抽出対象の項目を取得する
    /// </summary>
    private static IReadOnlyList<TemplateField>
        GetTargetFields(
            HistoricalExtractionRequest request)
    {
        var fields = request.Template
            .GetAllFields()
            .ToArray();

        var availableIds = new HashSet<string>(
            StringComparer.Ordinal);

        foreach (var field in fields)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(
                field.Id);

            if (!availableIds.Add(field.Id))
            {
                throw new InvalidDataException(
                    "テンプレートの項目IDが重複しています。");
            }
        }

        if (request.TargetFieldIds.Count == 0)
        {
            return Array.AsReadOnly(fields);
        }

        var targetIds = request.TargetFieldIds
            .ToHashSet(StringComparer.Ordinal);

        if (!targetIds.IsSubsetOf(availableIds))
        {
            throw new InvalidDataException(
                "存在しない項目IDが指定されています。");
        }

        return fields
            .Where(field => targetIds.Contains(field.Id))
            .ToList()
            .AsReadOnly();
    }

    /// <summary>
    /// 過去事例として利用可能か判定する
    /// </summary>
    private static bool CanUseSource(
        HistoricalSheetSource source,
        HistoricalExtractionRequest request)
    {
        if (source.RecordDate >= request.TargetDate)
        {
            return false;
        }

        if (source.Sensitivity ==
            MemorySensitivity.Restricted)
        {
            return false;
        }

        // 現在の入力対象シートは抽出しない
        if (string.Equals(
            source.SheetName,
            request.Template.TargetSheetName,
            StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// 指定されたシートを取得する
    /// </summary>
    private static DocumentSheet FindSheet(
        SpreadsheetDocument document,
        string sheetName)
    {
        return document.Sheets.SingleOrDefault(sheet =>
            string.Equals(
                sheet.Name,
                sheetName,
                StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException(
                "指定された過去事例のシートが存在しません。");
    }

    /// <summary>
    /// テンプレートに従って項目を抽出する
    /// </summary>
    private static IReadOnlyList<HistoricalFieldValue>
        ExtractFields(
            DocumentSheet sheet,
            IReadOnlyList<TemplateField> fields,
            HistoricalExtractionRequest request,
            CancellationToken cancellationToken)
    {
        var results = new List<HistoricalFieldValue>();

        foreach (var field in fields)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var value = ExtractFieldValue(
                sheet,
                field,
                request.IncludeFormulaValues,
                request.MaximumFieldCharacters);

            results.Add(new HistoricalFieldValue
            {
                FieldId = field.Id,

                FieldName = field.Name,

                Value = value
            });
        }

        return results.AsReadOnly();
    }

    /// <summary>
    /// 指定された範囲の表示値を取得する
    /// </summary>
    private static string ExtractFieldValue(
        DocumentSheet sheet,
        TemplateField field,
        bool includeFormulaValues,
        int maximumCharacters)
    {
        var builder = new StringBuilder();

        var cells = sheet.Cells
            .Where(cell =>
                field.Range.Contains(cell.Position))
            .OrderBy(cell => cell.Position.Row)
            .ThenBy(cell => cell.Position.Column);

        foreach (var cell in cells)
        {
            if (cell.HasFormula &&
                !includeFormulaValues)
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(
                cell.DisplayText))
            {
                continue;
            }

            var text = cell.DisplayText.Trim();

            var separatorLength =
                builder.Length == 0 ? 0 : 1;

            if ((long)builder.Length +
                separatorLength +
                text.Length > maximumCharacters)
            {
                throw new InvalidDataException(
                    "項目の文字数が上限を超えています。");
            }

            if (builder.Length > 0)
            {
                builder.Append('\n');
            }

            builder.Append(text);
        }

        return builder.ToString();
    }

    /// <summary>
    /// 同じ事例に対して同じIDを生成する
    /// </summary>
    private static Guid CreateStableId(
        HistoricalExtractionRequest request,
        HistoricalSheetSource source)
    {
        var identity = JsonSerializer.Serialize(new
        {
            request.Scope.UserId,

            request.Scope.WorkspaceId,

            request.TemplateId,

            source.DocumentId,

            SheetName = source.SheetName.ToUpperInvariant(),

            source.RecordDate
        });

        var hash = SHA256.HashData(
            Encoding.UTF8.GetBytes(identity));

        return new Guid(hash.AsSpan(0, 16));
    }
}
