using OjtAssistant.Application.Services.Memory;
using OjtAssistant.Core.Models.Documents;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Templates;

namespace OjtAssistant.Application.Services.Templates;

internal static class TemplateLearningInventory
{
    // Only confirmed labels and explicit layout evidence may supply context outside a batch.
    // Mapped values are processed by the confirmed field path, never copied into unrelated prompts.
    internal static TemplateLearningSource[] Context(DocumentSheet sheet, TemplateSheetBinding binding,
        TemplateRegistration registration, bool reference)
    {
        var labels = binding.FixedLabels.ToHashSet();
        var mapped = binding.Fields.Values.Where(field => field.Range is not null)
            .Select(field => field.Range!.Start).ToHashSet();
        var evidence = registration.GetEvidence().Where(item => item.SheetName == sheet.Name).ToArray();
        var ranges = evidence.Where(item => item.Range is not null).Select(item => item.Range!).ToArray();
        var shapes = evidence.Where(item => item.ShapeId is not null).Select(item => item.ShapeId!.Value).ToHashSet();
        var selected = new DocumentSheet
        {
            Name = sheet.Name,
            Cells = sheet.Cells.Where(cell => !mapped.Contains(cell.Position) &&
                (labels.Contains(cell.Position) || ranges.Any(area => area.Contains(cell.Position)))).ToArray(),
            DrawingTexts = sheet.DrawingTexts.Where(drawing => shapes.Contains(drawing.ShapeId)).ToArray()
        };
        return ReadSheet(selected, reference).ToArray();
    }

    internal static IEnumerable<TemplateLearningSource> ReadSheet(DocumentSheet sheet, bool reference)
    {
        foreach (var cell in sheet.Cells.OrderBy(cell => cell.Position.Row).ThenBy(cell => cell.Position.Column))
        {
            var kind = cell.HasFormula ? TemplateLearningSourceKind.Formula : TemplateLearningSourceKind.Cell;
            string text = cell.HasFormula ? cell.Formula! :
                string.IsNullOrEmpty(cell.DisplayText) ? cell.RawValue : cell.DisplayText;
            var range = new CellRange(cell.Position, cell.Position);
            foreach (var fragment in Split(kind, range, null, text, cell.Style.NumberFormat, cell.DataType.ToString()))
                yield return fragment;
        }
        foreach (var merge in sheet.MergedRanges.OrderBy(range => range.Start.Row).ThenBy(range => range.Start.Column))
            yield return Split(TemplateLearningSourceKind.Merge, merge, null, "", null, null).Single();
        foreach (var drawing in sheet.DrawingTexts.OrderBy(drawing => drawing.ShapeId))
        {
            foreach (var fragment in Split(TemplateLearningSourceKind.Drawing, null, drawing.ShapeId,
                drawing.Text, null, drawing.Name))
                yield return fragment;
        }

        IEnumerable<TemplateLearningSource> Split(TemplateLearningSourceKind kind, CellRange? range, uint? shape,
            string text, string? format, string? label)
        {
            int offset = 0;
            do
            {
                int length = Math.Min(2000, text.Length - offset);
                if (offset + length < text.Length && char.IsHighSurrogate(text[offset + length - 1])) length--;
                string segment = text.Substring(offset, length);
                string id = TemplateMemoryCompatibility.Hash(new { sheet.Name, reference, kind, range, shape, offset });
                string version = TemplateMemoryCompatibility.Hash(new { segment, format, label });
                yield return new TemplateLearningSource(id, sheet.Name, reference, kind, range, shape,
                    offset, segment, version, format, label);
                offset += length;
            } while (offset < text.Length);
        }
    }
}
