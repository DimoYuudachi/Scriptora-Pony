using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OjtAssistant.Core.Models.Documents;

namespace OjtAssistant.Core.Models.Templates;

public sealed record TemplateStructureFingerprint
{
    private TemplateStructureFingerprint(string hash) => Hash = hash;

    public const int AlgorithmVersion = 1;
    public string Hash { get; }

    public static TemplateStructureFingerprint FromStored(int algorithmVersion, string hash)
    {
        if (algorithmVersion != AlgorithmVersion || hash is null || hash.Length != 64 || !hash.All(Uri.IsHexDigit))
            throw new ArgumentException("Invalid template structure fingerprint.", nameof(hash));
        return new TemplateStructureFingerprint(hash.ToUpperInvariant());
    }

    public static TemplateStructureFingerprint Compute(DocumentSheet sheet, CellRange layout,
        IEnumerable<CellPosition> fixedLabels, IEnumerable<CellRange> fieldRanges)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        var labels = fixedLabels.Distinct().OrderBy(cell => cell.Row).ThenBy(cell => cell.Column).ToArray();
        var fields = fieldRanges.Distinct().OrderBy(range => range.Start.Row).ThenBy(range => range.Start.Column)
            .ThenBy(range => range.End.Row).ThenBy(range => range.End.Column).ToArray();
        if (labels.Any(cell => !layout.Contains(cell)) ||
            fields.Any(range => !layout.Contains(range.Start) || !layout.Contains(range.End)))
            throw new ArgumentException("Labels and field slots must be inside the fixed layout.");

        var anchors = fields.Select(range => range.Start).ToHashSet();
        var labelSet = labels.ToHashSet();
        var cells = new Dictionary<CellPosition, DocumentCell>();
        var formulas = new List<CellPosition>();
        foreach (var cell in sheet.Cells)
        {
            if (!layout.Contains(cell.Position))
                continue;
            if (cell.HasFormula)
                formulas.Add(cell.Position);
            if (anchors.Contains(cell.Position) || labelSet.Contains(cell.Position))
                cells.Add(cell.Position, cell);
        }

        int Row(CellPosition position) => position.Row - layout.Start.Row;
        int Column(CellPosition position) => position.Column - layout.Start.Column;
        static string Normalize(string? value) => (value ?? "").ReplaceLineEndings("\n").Normalize(NormalizationForm.FormC);

        var payload = new
        {
            Version = AlgorithmVersion,
            Height = Row(layout.End) + 1,
            Width = Column(layout.End) + 1,
            Labels = labels.Select(cell => new { Row = Row(cell), Column = Column(cell),
                Text = Normalize(cells.GetValueOrDefault(cell)?.DisplayText) }),
            Fields = fields.Select(range => new { Row = Row(range.Start), Column = Column(range.Start),
                EndRow = Row(range.End), EndColumn = Column(range.End),
                Format = Normalize(cells.GetValueOrDefault(range.Start)?.Style.NumberFormat) }),
            Formulas = formulas.OrderBy(cell => cell.Row).ThenBy(cell => cell.Column)
                .Select(cell => new { Row = Row(cell), Column = Column(cell) }),
            Merges = sheet.MergedRanges.Where(layout.Overlaps)
                .OrderBy(range => range.Start.Row).ThenBy(range => range.Start.Column)
                .ThenBy(range => range.End.Row).ThenBy(range => range.End.Column)
                .Select(range => new { Row = Row(range.Start), Column = Column(range.Start),
                    EndRow = Row(range.End), EndColumn = Column(range.End) })
        };
        var bytes = sheet.DrawingTexts.Count == 0 ? JsonSerializer.SerializeToUtf8Bytes(payload) :
            JsonSerializer.SerializeToUtf8Bytes(new { Layout = payload, DrawingTexts = sheet.DrawingTexts.OrderBy(item => item.ShapeId) });
        return new TemplateStructureFingerprint(Convert.ToHexString(SHA256.HashData(bytes)));
    }

}
