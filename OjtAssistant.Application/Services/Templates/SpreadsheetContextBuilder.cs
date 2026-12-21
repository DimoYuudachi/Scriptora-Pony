using System.Text.Json;
using OjtAssistant.Core.Models.Documents;
using OjtAssistant.Core.Models.Templates;

namespace OjtAssistant.Application.Services.Templates;

/// <summary>
/// AI分析用のスプレッドシート情報を生成する
/// </summary>
internal sealed class SpreadsheetContextBuilder
{
    private readonly TemplateAnalysisOptions _options;

    public SpreadsheetContextBuilder(
        TemplateAnalysisOptions options)
    {
        _options = options;
    }

    public string Build(
        TemplateAnalysisRequest request)
    {
        var (targetSheet, referenceSheets) = SelectSheets(request);
        var context = new
        {
            targetSheet = BuildSheet(targetSheet),
            referenceSheets = referenceSheets.Select(sheet => BuildSheet(sheet, request.StructureOnlyReferences)).ToArray()
        };

        string json = JsonSerializer.Serialize(context);
        if (json.Length > _options.MaxContextCharacters)
            throw new TemplateAnalysisException("AI分析用データが上限を超えています。") { CapacityExceeded = true };

        return json;
    }

    internal (DocumentSheet Target, DocumentSheet[] History) SelectSheets(TemplateAnalysisRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Document);

        if (request.ReferenceSheetNames
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count() != request.ReferenceSheetNames.Count)
        {
            throw new TemplateAnalysisException(
                "参照シートが重複しています。");
        }

        if (request.ReferenceSheetNames.Contains(
                request.TargetSheetName,
                StringComparer.OrdinalIgnoreCase))
        {
            throw new TemplateAnalysisException(
                "対象シートを参照シートに指定できません。");
        }

        var targetSheet = FindSheet(
            request.Document,
            request.TargetSheetName);

        var referenceSheets = request.ReferenceSheetNames
            .Select(name => FindSheet(
                request.Document, name))
            .ToArray();

        return (targetSheet, referenceSheets);
    }

    /// <summary>
    /// 指定されたワークシートを取得する
    /// </summary>
    private static DocumentSheet FindSheet(
        SpreadsheetDocument document,
        string sheetName)
    {
        if (string.IsNullOrWhiteSpace(sheetName))
        {
            throw new TemplateAnalysisException(
                "シート名が指定されていません。");
        }

        var sheet = document.Sheets.FirstOrDefault(
            sheet => string.Equals(
                sheet.Name,
                sheetName,
                StringComparison.Ordinal));

        if (sheet is null)
        {
            throw new TemplateAnalysisException(
                "指定されたシートが見つかりません。");
        }

        if (sheet.IsHidden)
        {
            throw new TemplateAnalysisException(
                "非表示シートは分析対象にできません。");
        }

        return sheet;
    }

    /// <summary>
    /// ワークシートの分析用データを生成する
    /// </summary>
    private object BuildSheet(DocumentSheet sheet, bool structureOnly = false)
    {
        if (sheet.Cells.Count > _options.MaxCellsPerSheet)
        {
            throw new TemplateAnalysisException(
                "シートのセル数が上限を超えています。") { CapacityExceeded = true };
        }

        if (sheet.MergedRanges.Count >
            _options.MaxCellsPerSheet)
        {
            throw new TemplateAnalysisException(
                "結合セル範囲が上限を超えています。") { CapacityExceeded = true };
        }

        return new
        {
            name = sheet.Name,
            readOnlyDrawingTexts = sheet.DrawingTexts,

            usedRange = sheet.UsedRange is null
                ? null
                : BuildRange(sheet.UsedRange),

            mergedRanges = sheet.MergedRanges
                .Select(BuildRange)
                .ToArray(),

            cells = sheet.Cells
                .Select(cell => BuildCell(cell, structureOnly))
                .ToArray()
        };
    }

    /// <summary>
    /// セルの分析用データを生成する
    /// </summary>
    private object BuildCell(DocumentCell cell, bool structureOnly)
    {
        var model = new
        {
            r = cell.Position.Row,

            c = cell.Position.Column,

            type = cell.DataType.ToString(),

            text = structureOnly || cell.HasFormula
                ? ""
                : LimitText(cell.DisplayText),

            raw = structureOnly || cell.HasFormula
                ? ""
                : LimitText(cell.RawValue),

            formula = cell.HasFormula,

            bold = cell.Style.IsBold,

            border = cell.Style.HasBorder,

            wrap = cell.Style.WrapText,

            background = cell.Style.BackgroundColor,

            format = cell.Style.NumberFormat
        };
        if (cell.AnalysisTextOffset is not { } offset) return model;
        var fragment = JsonSerializer.SerializeToNode(model)!.AsObject();
        fragment["textOffset"] = offset;
        return fragment;
    }

    /// <summary>
    /// セル範囲を簡略化する
    /// </summary>
    private static object BuildRange(CellRange range)
    {
        return new
        {
            startRow = range.Start.Row,

            startColumn = range.Start.Column,

            endRow = range.End.Row,

            endColumn = range.End.Column
        };
    }

    /// <summary>
    /// セル文字列の長さを制限する
    /// </summary>
    private string LimitText(string value)
    {
        if (value.Length <= _options.MaxCellTextLength)
        {
            return value;
        }

        throw new TemplateAnalysisException(
            "セルの文字数が上限を超えています。") { CapacityExceeded = true };
    }
}
