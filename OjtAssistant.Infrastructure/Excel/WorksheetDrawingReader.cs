using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using OjtAssistant.Core.Models.Documents;
using A = DocumentFormat.OpenXml.Drawing;
using Xdr = DocumentFormat.OpenXml.Drawing.Spreadsheet;

namespace OjtAssistant.Infrastructure.Excel;

internal static class WorksheetDrawingReader
{
    internal static IReadOnlyDictionary<string, WorksheetPart> Sheets(DocumentFormat.OpenXml.Packaging.SpreadsheetDocument document)
    {
        var workbook = document.WorkbookPart ?? throw new InvalidDataException("Missing workbook part.");
        return workbook.Workbook.Sheets!.Elements<Sheet>()
            .Where(sheet => workbook.GetPartById(sheet.Id!) is WorksheetPart)
            .ToDictionary(sheet => sheet.Name!.Value!, sheet => (WorksheetPart)workbook.GetPartById(sheet.Id!),
                StringComparer.Ordinal);
    }

    internal static IReadOnlyList<SheetDrawingText> Read(WorksheetPart sheet)
    {
        var drawing = sheet.DrawingsPart?.WorksheetDrawing;
        if (drawing is null) return [];
        var results = new List<SheetDrawingText>();
        foreach (var shape in drawing.Descendants<Xdr.Shape>())
        {
            if (shape.TextBody is not { } body) continue;
            var text = string.Join("\n", body.Elements<A.Paragraph>().Select(paragraph =>
                string.Concat(paragraph.Descendants().Select(element => element switch
                {
                    A.Text run => run.Text,
                    A.Break => "\n",
                    _ => ""
                }))));
            if (string.IsNullOrWhiteSpace(text)) continue;
            var properties = shape.NonVisualShapeProperties?.NonVisualDrawingProperties;
            var id = properties?.Id?.Value ?? throw new InvalidDataException("Missing drawing ID.");
            results.Add(new SheetDrawingText(id, properties?.Name?.Value ?? "", text));
        }
        return results;
    }
}
