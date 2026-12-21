using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace OjtAssistant.Infrastructure.Excel;

internal static class WorksheetDrawingPreserver
{
    // ClosedXML can omit DrawingML text boxes while writing an otherwise valid workbook.
    // Copy the original drawing part and its related resources as a single graph.
    internal static void Restore(Stream original, string stagedFile, CancellationToken token)
    {
        original.Position = 0;
        using var source = SpreadsheetDocument.Open(original, false);
        using var output = SpreadsheetDocument.Open(stagedFile, true);
        var sheets = WorksheetDrawingReader.Sheets(output);
        foreach (var (name, sourceSheet) in WorksheetDrawingReader.Sheets(source))
        {
            token.ThrowIfCancellationRequested();
            var target = sheets[name];
            RestoreImplicitWidth(sourceSheet, target);
            if (sourceSheet.DrawingsPart is null) continue;
            var reference = target.Worksheet.GetFirstChild<Drawing>();
            if (target.DrawingsPart is { } generated) target.DeletePart(generated);
            var restored = target.AddPart(sourceSheet.DrawingsPart!);
            if (reference is null)
            {
                reference = new Drawing();
                target.Worksheet.AddChild(reference, true);
            }
            reference.Id = target.GetIdOfPart(restored);
            target.Worksheet.Save();
        }
    }

    // ClosedXML can turn an inherited width into a fixed width for gaps before a custom column.
    private static void RestoreImplicitWidth(WorksheetPart source, WorksheetPart target)
    {
        using var reader = DocumentFormat.OpenXml.OpenXmlReader.Create(source);
        Column[] original = [];
        while (reader.Read())
        {
            if (reader.ElementType == typeof(SheetData)) break;
            if (!reader.IsStartElement) continue;
            if (reader.ElementType == typeof(SheetFormatProperties) &&
                reader.LoadCurrentElement() is SheetFormatProperties { DefaultColumnWidth: not null }) return;
            if (reader.ElementType == typeof(Columns))
            {
                original = reader.LoadCurrentElement()!.Elements<Column>().ToArray();
                break;
            }
        }
        var format = target.Worksheet.GetFirstChild<SheetFormatProperties>();
        if (format?.DefaultColumnWidth is not { } width) return;
        format.DefaultColumnWidth = null;
        var columns = target.Worksheet.GetFirstChild<Columns>();
        if (columns is null) return;
        foreach (var column in columns.Elements<Column>().ToArray())
        {
            if (column.Width?.Value == width.Value && column.Style?.Value is null or 0 &&
                !original.Any(item => item.Min!.Value <= column.Max!.Value && item.Max!.Value >= column.Min!.Value))
                column.Remove();
        }
        if (!columns.HasChildren) columns.Remove();
    }
}
