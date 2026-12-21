using OjtAssistant.Core.Validation;
using OjtAssistant.Core.Models.Documents;
using OjtAssistant.Core.Models.Templates;

namespace OjtAssistant.Application.Services.Templates;

/// <summary>
/// テンプレート定義の妥当性を検証する
/// </summary>
internal sealed class TemplateDefinitionValidator
{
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
        Dictionary<string, DocumentSheet>? evidenceSheets = null;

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

                if (field.Evidence is { Count: > 0 } evidence)
                {
                    evidenceSheets ??= request.Document.Sheets
                        .Where(sheet => !sheet.IsHidden && (sheet.Name == request.TargetSheetName ||
                            request.ReferenceSheetNames.Contains(sheet.Name, StringComparer.Ordinal)))
                        .ToDictionary(sheet => sheet.Name, StringComparer.Ordinal);
                    foreach (var reference in evidence)
                        ValidateEvidence(reference, request, evidenceSheets);
                }

            }
        }
    }

    private static void ValidateEvidence(TemplateEvidenceReference reference, TemplateAnalysisRequest request,
        IReadOnlyDictionary<string, DocumentSheet> sheets)
    {
        if (reference is null || string.IsNullOrWhiteSpace(reference.SheetName) ||
            !sheets.TryGetValue(reference.SheetName, out var sheet) ||
            reference.Kind != (sheet.Name == request.TargetSheetName
                ? TemplateEvidenceKind.TargetLayout : TemplateEvidenceKind.HistoricalLayout))
            throw new TemplateAnalysisException("フィールドの構造根拠が正しくありません。") { EvidenceInvalid = true };
        if (reference.ShapeId is { } shapeId)
        {
            if (reference.Range is not null || !sheet.DrawingTexts.Any(item => item.ShapeId == shapeId))
                throw new TemplateAnalysisException("図形の参照先が正しくありません。") { EvidenceInvalid = true };
            return;
        }
        if (reference.Range is not { } range || sheet.UsedRange is not { } used ||
            !used.Contains(range.Start) || !used.Contains(range.End) ||
            (!sheet.MergedRanges.Contains(range) && (range.Start != range.End ||
                !sheet.Cells.Any(cell => cell.Position == range.Start))))
            throw new TemplateAnalysisException("フィールドの構造根拠が正しくありません。") { EvidenceInvalid = true };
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
                field.Range.Overlaps))
        {
            throw new TemplateAnalysisException(
                "入力範囲が重複しています。");
        }

        ranges.Add(field.Range);
    }

    /// <summary>
    /// 入力範囲を検証する
    /// </summary>
    internal static void ValidateRange(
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
            .Where(range.Overlaps)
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
    private static void ValidateConstraints(TemplateField field)
    {
        if (TemplateFieldConstraints.GetError(field) is { } error)
            throw new TemplateAnalysisException(error);
    }

}
