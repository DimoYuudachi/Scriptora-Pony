using OjtAssistant.Core.Models.Documents;

namespace OjtAssistant.Core.Models.Templates;

public enum TemplateEvidenceKind
{
    TargetLayout,
    HistoricalLayout
}

public sealed record TemplateEvidenceReference(TemplateEvidenceKind Kind, string SheetName, CellRange? Range,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    uint? ShapeId = null);

public sealed record TemplateFieldEvidence
{
    public TemplateFieldEvidence(string fieldId, TemplateEvidenceKind kind, string documentId, string sheetName,
        CellRange? range, string contentVersion, uint? shapeId = null)
    {
        if (!Enum.IsDefined(kind))
            throw new ArgumentOutOfRangeException(nameof(kind));
        ArgumentException.ThrowIfNullOrWhiteSpace(fieldId);
        ArgumentException.ThrowIfNullOrWhiteSpace(documentId);
        ArgumentException.ThrowIfNullOrWhiteSpace(sheetName);
        ArgumentException.ThrowIfNullOrWhiteSpace(contentVersion);
        if ((range is null) == (shapeId is null))
            throw new ArgumentException("Evidence requires exactly one source location.");
        ShapeId = shapeId;
        FieldId = fieldId;
        Kind = kind;
        DocumentId = documentId;
        SheetName = sheetName;
        Range = range;
        ContentVersion = contentVersion;
    }

    public string FieldId { get; }
    public TemplateEvidenceKind Kind { get; }
    public string DocumentId { get; }
    public string SheetName { get; }
    public uint? ShapeId { get; }
    public CellRange? Range { get; }
    public string ContentVersion { get; }
}
