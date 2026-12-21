using OjtAssistant.Core.Models.Documents;

namespace OjtAssistant.Core.Models.Templates;

public enum FieldBindingState
{
    Pending,
    Absent,
    Bound
}

public sealed record FieldBinding(FieldBindingState State, CellRange? Range = null);

public sealed record TemplateSheetBinding(
    string SheetName,
    CellRange Layout,
    IReadOnlyList<CellPosition> FixedLabels,
    IReadOnlyDictionary<string, FieldBinding> Fields,
    int FingerprintAlgorithm,
    string Fingerprint);

public sealed record TemplateWorkbookBinding(
    string DocumentId,
    string ContentVersion,
    DateOnly? Period,
    string ConfirmedBy,
    DateTimeOffset ConfirmedAt,
    TemplateSheetBinding Target,
    IReadOnlyList<TemplateSheetBinding> History);

public sealed record TemplateRegistration(
    TemplateVersion Version,
    IReadOnlyList<TemplateWorkbookBinding> Bindings,
    string ApprovalDocumentId,
    string ApprovalContentVersion)
{
    public IEnumerable<TemplateFieldEvidence> GetEvidence() => Version.Definition.GetAllFields()
        .SelectMany(field => (field.Evidence ?? []).Select(reference => new TemplateFieldEvidence(field.Id,
            reference.Kind, ApprovalDocumentId, reference.SheetName, reference.Range, ApprovalContentVersion, reference.ShapeId)));
}
