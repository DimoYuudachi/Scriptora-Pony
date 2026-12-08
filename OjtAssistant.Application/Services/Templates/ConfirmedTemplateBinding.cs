using System.Collections.ObjectModel;
using OjtAssistant.Core.Models.Documents;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Templates;

namespace OjtAssistant.Application.Services.Templates;

/// <summary>An approved mapping for one workbook sheet, independent of the analysis cache.</summary>
public sealed class ConfirmedTemplateBinding
{
    private readonly CellRange _layout;
    private readonly IReadOnlyList<CellPosition> _labels;
    private readonly IReadOnlyList<CellRange> _slots;

    public ConfirmedTemplateBinding(TemplateVersion version, string documentId, DocumentSheet sheet,
        CellRange layout, IEnumerable<CellPosition> fixedLabels, IReadOnlyDictionary<string, FieldBinding> fields,
        string confirmedBy, DateTimeOffset confirmedAt, DateOnly? period = null, bool historical = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(documentId);
        ArgumentException.ThrowIfNullOrWhiteSpace(confirmedBy);
        if (sheet.IsHidden)
            throw new TemplateAnalysisException("Hidden sheets cannot be bound.");

        Version = version;
        DocumentId = documentId;
        SheetName = sheet.Name;
        Period = period;
        IsHistorical = historical;
        ConfirmedBy = confirmedBy;
        ConfirmedAt = confirmedAt;
        _layout = layout;
        _labels = Array.AsReadOnly(fixedLabels.ToArray());
        Fields = new ReadOnlyDictionary<string, FieldBinding>(
            new Dictionary<string, FieldBinding>(fields, StringComparer.Ordinal));

        var fieldIds = version.Definition.GetAllFields().Select(field => field.Id).ToHashSet(StringComparer.Ordinal);
        if (!fieldIds.SetEquals(Fields.Keys) ||
            Fields.Values.Any(field => field is null || !Enum.IsDefined(field.State) ||
                (field.State == FieldBindingState.Bound) != (field.Range is not null)))
            throw new TemplateAnalysisException("Every declared field needs a valid binding state.");

        _slots = Array.AsReadOnly(Fields.Values.Where(field => field.Range is not null)
            .Select(field => field.Range!).ToArray());
        for (int i = 0; i < _slots.Count; i++)
        {
            var slot = _slots[i];
            if (_labels.Any(slot.Contains))
                throw new TemplateAnalysisException("Field mappings cannot overlap fixed labels.");
            if (_slots.Take(i).Any(slot.Overlaps))
                throw new TemplateAnalysisException("Field mappings cannot overlap.");
            if (!historical)
                TemplateDefinitionValidator.ValidateRange(slot, sheet);
            else
                ValidateHistoricalRange(slot, sheet);
        }

        Fingerprint = ComputeFingerprint(sheet);
    }

    public TemplateVersion Version { get; }
    public string DocumentId { get; }
    public string SheetName { get; }
    public DateOnly? Period { get; }
    public bool IsHistorical { get; }
    public string ConfirmedBy { get; }
    public DateTimeOffset ConfirmedAt { get; }
    public TemplateStructureFingerprint Fingerprint { get; }
    public CellRange Layout => _layout;
    public IReadOnlyList<CellPosition> FixedLabels => _labels;
    public IReadOnlyDictionary<string, FieldBinding> Fields { get; }

    public bool CanReuse(MemoryScope scope, Guid templateId, int templateVersion, string documentId, DocumentSheet sheet) =>
        scope == Version.Scope && templateId == Version.TemplateId && templateVersion == Version.Number &&
        documentId == DocumentId && MatchesCurrentSheet(sheet, SheetName, _layout, _labels, _slots, Fingerprint.Hash, IsHistorical);

    internal static bool MatchesCurrentSheet(DocumentSheet sheet, TemplateSheetBinding binding, bool historical) =>
        binding.FingerprintAlgorithm == TemplateStructureFingerprint.AlgorithmVersion &&
        MatchesCurrentSheet(sheet, binding.SheetName, binding.Layout, binding.FixedLabels,
            binding.Fields.Values.Where(field => field.Range is not null).Select(field => field.Range!).ToArray(),
            binding.Fingerprint, historical);

    private static bool MatchesCurrentSheet(DocumentSheet sheet, string name, CellRange layout,
        IReadOnlyList<CellPosition> labels, IReadOnlyList<CellRange> slots, string fingerprint, bool historical) =>
        sheet.Name == name && !sheet.IsHidden &&
        slots.All(slot => sheet.UsedRange is { } used && used.Contains(slot.Start) && used.Contains(slot.End)) &&
        (historical || !sheet.Cells.Any(cell => !cell.IsEmpty && slots.Any(slot => slot.Contains(cell.Position)))) &&
        fingerprint == TemplateStructureFingerprint.Compute(sheet, layout, labels, slots).Hash;

    public IReadOnlyList<string> GetPublishBlockers(IReadOnlyDictionary<string, string?> confirmedInputs,
        IReadOnlyDictionary<string, string?> confirmedFields) =>
        Version.Definition.GetAllFields().Where(field => field.IsRequired &&
            IsBlocked(field.Id, confirmedInputs, confirmedFields))
            .Select(field => field.Id).ToArray();

    private bool IsBlocked(string fieldId, IReadOnlyDictionary<string, string?> confirmedInputs,
        IReadOnlyDictionary<string, string?> confirmedFields)
    {
        bool? applies = Version.Conditions.TryGetValue(fieldId, out var condition)
            ? condition.Evaluate(confirmedInputs, confirmedFields) : true;
        return applies != false && (applies is null || Fields[fieldId].State != FieldBindingState.Bound ||
            !confirmedFields.TryGetValue(fieldId, out var value) || string.IsNullOrWhiteSpace(value));
    }

    private TemplateStructureFingerprint ComputeFingerprint(DocumentSheet sheet) =>
        TemplateStructureFingerprint.Compute(sheet, _layout, _labels, _slots);

    private static void ValidateHistoricalRange(CellRange range, DocumentSheet sheet)
    {
        if (sheet.UsedRange is null || !sheet.UsedRange.Contains(range.Start) || !sheet.UsedRange.Contains(range.End))
            throw new TemplateAnalysisException("Historical mapping is outside the used range.");

        var merges = sheet.MergedRanges.Where(range.Overlaps).ToArray();
        if (merges.Length == 0 ? range.Start != range.End : merges.Length != 1 || merges[0] != range)
            throw new TemplateAnalysisException("Historical mapping must be a cell or a complete merge.");
    }
}
