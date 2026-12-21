using OjtAssistant.Core.Models.Documents;
using OjtAssistant.Core.Models.Templates;

namespace OjtAssistant.Application.Services.Templates;

internal static class TemplateStructureBatches
{
    internal static (TemplateAnalysisRequest First, TemplateAnalysisRequest Second)? Split(TemplateAnalysisRequest request)
    {
        if (request.ReferenceSheetNames.Count > 1)
        {
            int midpoint = request.ReferenceSheetNames.Count / 2;
            return (request with { ReferenceSheetNames = request.ReferenceSheetNames.Take(midpoint).ToArray() },
                request with { ReferenceSheetNames = request.ReferenceSheetNames.Skip(midpoint).ToArray() });
        }

        var (target, history) = new SpreadsheetContextBuilder(new()).SelectSheets(request);
        DocumentSheet[] selected = [target, .. history];
        foreach (bool splitRows in new[] { true, false })
        {
            int Start(CellRange range) => splitRows ? range.Start.Row : range.Start.Column;
            int End(CellRange range) => splitRows ? range.End.Row : range.End.Column;
            int Coordinate(CellPosition position) => splitRows ? position.Row : position.Column;
            var used = selected.Where(sheet => sheet.UsedRange is not null).Select(sheet => sheet.UsedRange!).ToArray();
            if (used.Length == 0) break;
            int min = used.Min(Start), max = used.Max(End);
            if (min == max) continue;
            var crossing = selected.SelectMany(sheet => sheet.MergedRanges)
                .Where(range => Start(range) < End(range)).OrderBy(Start).ToArray();
            int center = min + ((max - min) / 2);
            // A boundary at k allocates complete coordinates <= k to the first batch.
            int before = center, after = center;
            foreach (var range in crossing)
                if (Start(range) <= after && End(range) > after) after = End(range);
            foreach (var range in crossing.Reverse())
                if (Start(range) <= before && End(range) > before) before = Start(range) - 1;
            if (before < min && after >= max) continue;
            int boundary = before >= min && (after >= max || center - before <= after - center) ? before : after;

            return (Slice(first: true), Slice(first: false));

            TemplateAnalysisRequest Slice(bool first)
            {
                bool Contains(int value) => first ? value <= boundary : value > boundary;
                return request with
                {
                    Document = new SpreadsheetDocument
                    {
                        FileName = request.Document.FileName,
                        Sheets = selected.Select(sheet => new DocumentSheet
                        {
                            Name = sheet.Name,
                            UsedRange = Clip(sheet.UsedRange),
                            Cells = sheet.Cells.Where(cell => Contains(Coordinate(cell.Position))).ToArray(),
                            MergedRanges = sheet.MergedRanges.Where(range => Contains(Start(range))).ToArray(),
                            DrawingTexts = first ? sheet.DrawingTexts : []
                        }).ToArray()
                    }
                };

                CellRange? Clip(CellRange? range)
                {
                    if (range is null) return null;
                    int lo = first ? Start(range) : Math.Max(Start(range), boundary + 1);
                    int hi = first ? Math.Min(End(range), boundary) : End(range);
                    if (lo > hi) return null;
                    return splitRows ? new(new(lo, range.Start.Column), new(hi, range.End.Column)) :
                        new(new(range.Start.Row, lo), new(range.End.Row, hi));
                }
            }
        }
        // A single long cell may still exceed the request budget after spatial subdivision.
        foreach (var sheet in selected)
        {
            if (request.StructureOnlyReferences && sheet != target) continue;
            var cell = sheet.Cells.Where(cell => !cell.HasFormula)
                .OrderByDescending(cell => Math.Max(cell.DisplayText.Length, cell.RawValue.Length)).FirstOrDefault();
            if (cell is null || Math.Max(cell.DisplayText.Length, cell.RawValue.Length) <= 1) continue;
            int midpoint = Math.Max(cell.DisplayText.Length, cell.RawValue.Length) / 2;
            while (midpoint > 0 && (SplitsSurrogate(cell.DisplayText, midpoint) || SplitsSurrogate(cell.RawValue, midpoint)))
                midpoint--;
            if (midpoint == 0) continue;
            return (Fragment(first: true), Fragment(first: false));

            TemplateAnalysisRequest Fragment(bool first) => request with
            {
                Document = new SpreadsheetDocument
                {
                    FileName = request.Document.FileName,
                    Sheets = selected.Select(item => item != sheet ? item : new DocumentSheet
                    {
                        Name = sheet.Name, UsedRange = sheet.UsedRange, MergedRanges = sheet.MergedRanges,
                        DrawingTexts = sheet.DrawingTexts,
                        Cells = sheet.Cells.Select(current => current != cell ? current : new DocumentCell
                        {
                            Position = cell.Position, Style = cell.Style, DataType = cell.DataType,
                            RawValue = Part(cell.RawValue, first), DisplayText = Part(cell.DisplayText, first),
                            AnalysisTextOffset = cell.AnalysisTextOffset.GetValueOrDefault() + (first ? 0 : midpoint)
                        }).ToArray()
                    }).ToArray()
                }
            };

            string Part(string text, bool first)
            {
                int cut = Math.Min(midpoint, text.Length);
                return first ? text[..cut] : text[cut..];
            }
        }
        var drawings = selected.SelectMany(sheet => sheet.DrawingTexts.Select(drawing => (Sheet: sheet, Drawing: drawing)))
            .OrderByDescending(item => item.Drawing.Text.Length).ToArray();
        if (drawings.Length > 0 && drawings[0].Drawing.Text.Length > 2)
        {
            var (sheet, drawing) = drawings[0];
            int midpoint = drawing.Text.Length / 2;
            if (SplitsSurrogate(drawing.Text, midpoint)) midpoint--;
            if (midpoint > 0) return (Fragment(first: true), Fragment(first: false));

            TemplateAnalysisRequest Fragment(bool first) => request with
            {
                Document = new SpreadsheetDocument
                {
                    FileName = request.Document.FileName,
                    Sheets = selected.Select(item => item != sheet ? item : new DocumentSheet
                    {
                        Name = sheet.Name, UsedRange = sheet.UsedRange, MergedRanges = sheet.MergedRanges,
                        Cells = sheet.Cells,
                        DrawingTexts = sheet.DrawingTexts.Select(text => text != drawing ? text : text with
                        {
                            Text = first ? drawing.Text[..midpoint] : drawing.Text[midpoint..],
                            AnalysisTextOffset = drawing.AnalysisTextOffset.GetValueOrDefault() + (first ? 0 : midpoint)
                        }).ToArray()
                    }).ToArray()
                }
            };
        }
        return null;

        static bool SplitsSurrogate(string text, int offset) => offset < text.Length && char.IsHighSurrogate(text[offset - 1]);
    }

    internal static TemplateDefinition Merge(TemplateAnalysisRequest request, TemplateDefinition first, TemplateDefinition second)
    {
        if (!string.IsNullOrWhiteSpace(first.DocumentType) && !string.IsNullOrWhiteSpace(second.DocumentType) &&
            first.DocumentType != second.DocumentType)
            throw new TemplateAnalysisException("分割した範囲の文書種別が一致しません。");
        var proposals = first.Sections.Concat(second.Sections).SelectMany(section =>
            section.Fields.Select(field => (Section: section, Field: field))).ToArray();
        var groups = proposals.GroupBy(proposal => proposal.Field.Range).ToArray();
        foreach (var group in groups)
        {
            if (group.Select(item => (item.Field.DataType, item.Field.IsRequired, item.Field.MinValue,
                item.Field.MaxValue, item.Field.MaxLength, item.Field.Name,
                item.Field.AllowHistoricalDraft, item.Field.UseMiddleDotBullets, item.Field.OmitFinalPeriod)).Distinct().Count() > 1)
                throw new TemplateAnalysisException($"R{group.Key.Start.Row}C{group.Key.Start.Column} に異なる項目名または入力条件が検出されました。");
        }
        var sections = groups.GroupBy(group => Join(group.Select(item => item.Section.Name)), StringComparer.Ordinal);
        int sectionIndex = 0, fieldIndex = 0;
        return new TemplateDefinition
        {
            Name = Join([first.Name, second.Name]), Description = Join([first.Description, second.Description]),
            DocumentType = string.IsNullOrWhiteSpace(first.DocumentType) ? second.DocumentType : first.DocumentType,
            TargetSheetName = request.TargetSheetName, ReferenceSheetNames = request.ReferenceSheetNames,
            GeneralInstructions = Join([first.GeneralInstructions, second.GeneralInstructions]),
            Sections = sections.Select(section => new TemplateSection
            {
                Id = $"section-{++sectionIndex}", Name = section.Key,
                Description = Join(section.SelectMany(group => group.Select(item => item.Section.Description))),
                Fields = section.Select(group =>
                {
                    var field = group.First().Field;
                    return new TemplateField
                    {
                        Id = $"item-{++fieldIndex}", Range = field.Range, DataType = field.DataType, Name = field.Name,
                        Description = Join(group.Select(item => item.Field.Description)),
                        Instructions = Join(group.Select(item => item.Field.Instructions)), IsRequired = field.IsRequired,
                        MinValue = field.MinValue, MaxValue = field.MaxValue, MaxLength = field.MaxLength,
                        AllowHistoricalDraft = field.AllowHistoricalDraft, UseMiddleDotBullets = field.UseMiddleDotBullets,
                        OmitFinalPeriod = field.OmitFinalPeriod,
                        Evidence = group.SelectMany(item => item.Field.Evidence ?? []).Distinct().ToArray()
                    };
                }).ToArray()
            }).ToArray()
        };
    }

    private static string Join(IEnumerable<string> values) =>
        string.Join("\n", values.Where(value => !string.IsNullOrWhiteSpace(value))
            .SelectMany(value => value.ReplaceLineEndings("\n").Split('\n')).Distinct(StringComparer.Ordinal));
}
