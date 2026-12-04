using OjtAssistant.Core.Models.Documents;
using OjtAssistant.Core.Models.Templates;

namespace OjtAssistant.Application.Services.Templates;

/// <summary>
/// テンプレート定義の妥当性を検証する
/// </summary>
internal sealed class TemplateDefinitionValidator
{
    private readonly TemplateAnalysisOptions _options;

    public TemplateDefinitionValidator(
        TemplateAnalysisOptions options)
    {
        _options = options;
    }

    public void Validate(
        TemplateDefinition definition,
        TemplateAnalysisRequest request)
    {
        ValidateDefinition(definition, request);

        var targetSheet = request.Document.Sheets.Single(
            sheet => sheet.Name == request.TargetSheetName);

        var sectionIds = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase);

        var fieldIds = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase);

        var ranges = new List<CellRange>();

        foreach (var section in definition.Sections)
        {
            if (section is null ||
                string.IsNullOrWhiteSpace(section.Id) ||
                string.IsNullOrWhiteSpace(section.Name))
            {
                throw new TemplateAnalysisException(
                    "セクション定義が正しくありません。");
            }

            if (!sectionIds.Add(section.Id))
            {
                throw new TemplateAnalysisException(
                    "セクションIDが重複しています。");
            }

            if (section.Fields is null)
            {
                throw new TemplateAnalysisException(
                    "入力項目の定義がありません。");
            }

            foreach (var field in section.Fields)
            {
                ValidateField(
                    field,
                    targetSheet,
                    fieldIds,
                    ranges);

                if (fieldIds.Count > _options.MaxFields)
                {
                    throw new TemplateAnalysisException(
                        "入力項目数が上限を超えています。");
                }
            }
        }
    }

    /// <summary>
    /// テンプレート全体を検証する
    /// </summary>
    private static void ValidateDefinition(
        TemplateDefinition definition,
        TemplateAnalysisRequest request)
    {
        if (string.IsNullOrWhiteSpace(definition.Name))
        {
            throw new TemplateAnalysisException(
                "テンプレート名が指定されていません。");
        }

        if (definition.TargetSheetName !=
            request.TargetSheetName)
        {
            throw new TemplateAnalysisException(
                "対象シートが一致しません。");
        }

        if (definition.ReferenceSheetNames is null ||
            definition.Sections is null)
        {
            throw new TemplateAnalysisException(
                "テンプレート定義が正しくありません。");
        }

        var expectedReferences = new HashSet<string>(
            request.ReferenceSheetNames,
            StringComparer.Ordinal);

        if (!expectedReferences.SetEquals(
                definition.ReferenceSheetNames) ||
            definition.ReferenceSheetNames.Count !=
                expectedReferences.Count)
        {
            throw new TemplateAnalysisException(
                "参照シートが一致しません。");
        }
    }

    /// <summary>
    /// 入力項目を検証する
    /// </summary>
    private static void ValidateField(
        TemplateField field,
        DocumentSheet sheet,
        HashSet<string> fieldIds,
        List<CellRange> ranges)
    {
        if (field is null ||
            string.IsNullOrWhiteSpace(field.Id) ||
            string.IsNullOrWhiteSpace(field.Name) ||
            field.Range is null)
        {
            throw new TemplateAnalysisException(
                "入力項目の定義が正しくありません。");
        }

        if (!fieldIds.Add(field.Id))
        {
            throw new TemplateAnalysisException(
                "入力項目IDが重複しています。");
        }

        if (!Enum.IsDefined(field.DataType))
        {
            throw new TemplateAnalysisException(
                "入力項目のデータ型が正しくありません。");
        }

        ValidateRange(field.Range, sheet);

        ValidateConstraints(field);

        if (ranges.Any(
                range => Overlaps(range, field.Range)))
        {
            throw new TemplateAnalysisException(
                "入力範囲が重複しています。");
        }

        ranges.Add(field.Range);
    }

    /// <summary>
    /// 入力範囲を検証する
    /// </summary>
    private static void ValidateRange(
        CellRange range,
        DocumentSheet sheet)
    {
        if (sheet.UsedRange is null ||
            !sheet.UsedRange.Contains(range.Start) ||
            !sheet.UsedRange.Contains(range.End))
        {
            throw new TemplateAnalysisException(
                "入力範囲がシートの使用範囲外です。");
        }

        var overlappingMerges = sheet.MergedRanges
            .Where(merged => Overlaps(merged, range))
            .ToArray();

        if (overlappingMerges.Length > 0)
        {
            if (overlappingMerges.Length != 1 ||
                overlappingMerges[0] != range)
            {
                throw new TemplateAnalysisException(
                    "結合セルの入力範囲が正しくありません。");
            }
        }
        else if (range.Start != range.End)
        {
            throw new TemplateAnalysisException(
                "通常の入力項目は単一セルで指定してください。");
        }

        var existingCells = sheet.Cells
            .Where(cell => range.Contains(cell.Position));

        foreach (var cell in existingCells)
        {
            if (cell.HasFormula)
            {
                throw new TemplateAnalysisException(
                    "数式セルを入力対象にできません。");
            }

            if (!cell.IsEmpty)
            {
                throw new TemplateAnalysisException(
                    "既存データのあるセルは入力対象にできません。");
            }
        }
    }

    /// <summary>
    /// 入力条件を検証する
    /// </summary>
    private static void ValidateConstraints(
        TemplateField field)
    {
        if (field.MinValue is double min &&
            !double.IsFinite(min))
        {
            throw new TemplateAnalysisException(
                "最小値が正しくありません。");
        }

        if (field.MaxValue is double max &&
            !double.IsFinite(max))
        {
            throw new TemplateAnalysisException(
                "最大値が正しくありません。");
        }

        if (field.MinValue.HasValue &&
            field.MaxValue.HasValue &&
            field.MinValue.Value > field.MaxValue.Value)
        {
            throw new TemplateAnalysisException(
                "最小値と最大値の指定が正しくありません。");
        }

        bool isNumeric =
            field.DataType is
                FieldDataType.Number or
                FieldDataType.Percentage;

        if (!isNumeric &&
            (field.MinValue.HasValue ||
             field.MaxValue.HasValue))
        {
            throw new TemplateAnalysisException(
                "数値型以外に数値制限が設定されています。");
        }

        if (field.MaxLength.HasValue &&
            (field.MaxLength.Value <= 0 ||
             field.DataType != FieldDataType.Text))
        {
            throw new TemplateAnalysisException(
                "文字数制限の指定が正しくありません。");
        }
    }

    /// <summary>
    /// セル範囲の重複を判定する
    /// </summary>
    private static bool Overlaps(
        CellRange first,
        CellRange second)
    {
        return first.Start.Row <= second.End.Row &&
               first.End.Row >= second.Start.Row &&
               first.Start.Column <= second.End.Column &&
               first.End.Column >= second.Start.Column;
    }
}
