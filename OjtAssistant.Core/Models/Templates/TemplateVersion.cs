using System.Collections.ObjectModel;
using OjtAssistant.Core.Models.Documents;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Validation;

namespace OjtAssistant.Core.Models.Templates;

public sealed class TemplateVersion
{
    private TemplateVersion(Guid templateId, int number, MemoryScope scope, TemplateDefinition definition,
        TemplateStructureFingerprint structureFingerprint,
        IReadOnlyDictionary<string, FieldCondition> conditions, string approvedBy, DateTimeOffset approvedAt,
        IReadOnlyDictionary<string, FieldDataType> publishedTypes)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(conditions);
        ArgumentException.ThrowIfNullOrWhiteSpace(approvedBy);
        ArgumentException.ThrowIfNullOrWhiteSpace(definition.Name);
        ArgumentException.ThrowIfNullOrWhiteSpace(definition.TargetSheetName);
        ArgumentNullException.ThrowIfNull(structureFingerprint);
        if (definition.ReferenceSheetNames is null || definition.ReferenceSheetNames.Any(string.IsNullOrWhiteSpace) ||
            definition.ReferenceSheetNames.Contains(definition.TargetSheetName, StringComparer.OrdinalIgnoreCase) ||
            definition.ReferenceSheetNames.Distinct(StringComparer.OrdinalIgnoreCase).Count() != definition.ReferenceSheetNames.Count)
            throw new ArgumentException("Invalid reference sheet names.", nameof(definition));

        var sectionIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (definition.Sections is null || definition.Sections.Any(section => section is null ||
            string.IsNullOrWhiteSpace(section.Id) || string.IsNullOrWhiteSpace(section.Name) ||
            section.Fields is null || !sectionIds.Add(section.Id)))
            throw new ArgumentException("Invalid or duplicate template section.", nameof(definition));
        TemplateId = templateId;
        Number = number;
        Scope = scope;
        ApprovedBy = approvedBy;
        ApprovedAt = approvedAt;
        StructureFingerprint = structureFingerprint;
        Definition = new TemplateDefinition
        {
            Name = definition.Name,
            DocumentType = definition.DocumentType,
            Description = definition.Description,
            TargetSheetName = definition.TargetSheetName,
            ReferenceSheetNames = Array.AsReadOnly(definition.ReferenceSheetNames.ToArray()),
            GeneralInstructions = definition.GeneralInstructions,
            Sections = Array.AsReadOnly(definition.Sections.Select(section => new TemplateSection
            {
                Id = section.Id, Name = section.Name, Description = section.Description,
                Fields = Array.AsReadOnly(section.Fields.ToArray())
            }).ToArray())
        };
        Conditions = new ReadOnlyDictionary<string, FieldCondition>(
            new Dictionary<string, FieldCondition>(conditions, StringComparer.Ordinal));
        var fields = Definition.GetAllFields().ToArray();
        var types = new Dictionary<string, FieldDataType>(publishedTypes, StringComparer.OrdinalIgnoreCase);
        var active = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ranges = new List<CellRange>();
        if (fields.Length == 0)
            throw new ArgumentException("The template must declare fields.", nameof(definition));

        foreach (var field in fields)
        {
            if (field is null || string.IsNullOrWhiteSpace(field.Id) || string.IsNullOrWhiteSpace(field.Name) ||
                field.Range is null ||
                !active.Add(field.Id) || !Enum.IsDefined(field.DataType) ||
                (types.TryGetValue(field.Id, out var previousType) && previousType != field.DataType))
                throw new ArgumentException("Invalid field or changed type for a published field ID.", nameof(definition));
            if (TemplateFieldConstraints.GetError(field) is { } error)
                throw new ArgumentException(error, nameof(definition));
            if (ranges.Any(field.Range.Overlaps))
                throw new ArgumentException("Template field ranges cannot overlap.", nameof(definition));
            ranges.Add(field.Range);
            types[field.Id] = field.DataType;
        }

        var names = fields.Select(field => field.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var (fieldId, condition) in Conditions)
        {
            if (!names.Contains(fieldId) || condition is null ||
                string.IsNullOrWhiteSpace(condition.InputId) ||
                (condition.FromField && !names.Contains(condition.InputId)) ||
                (condition.ExpectedValue is not null && string.IsNullOrWhiteSpace(condition.ExpectedValue)))
                throw new ArgumentException("Invalid field condition.", nameof(conditions));

            var visited = new HashSet<string>(StringComparer.Ordinal) { fieldId };
            var dependency = condition;
            while (dependency.FromField)
            {
                if (!visited.Add(dependency.InputId))
                    throw new ArgumentException("Field conditions must be acyclic.", nameof(conditions));
                if (!Conditions.TryGetValue(dependency.InputId, out var next) || next is null)
                    break;
                dependency = next;
            }
        }

        PublishedTypes = new ReadOnlyDictionary<string, FieldDataType>(types);
    }

    public Guid TemplateId { get; }
    public int Number { get; }
    public MemoryScope Scope { get; }
    public TemplateDefinition Definition { get; }
    public TemplateStructureFingerprint StructureFingerprint { get; }
    public IReadOnlyDictionary<string, FieldCondition> Conditions { get; }
    public string ApprovedBy { get; }
    public DateTimeOffset ApprovedAt { get; }
    public IReadOnlyDictionary<string, FieldDataType> PublishedTypes { get; }

    public static TemplateVersion FromStored(Guid templateId, int number, MemoryScope scope, TemplateDefinition definition,
        TemplateStructureFingerprint structureFingerprint,
        IReadOnlyDictionary<string, FieldCondition> conditions, string approvedBy, DateTimeOffset approvedAt,
        IReadOnlyDictionary<string, FieldDataType> publishedTypes)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(number);
        if (templateId == Guid.Empty || publishedTypes is null ||
            publishedTypes.Any(pair => string.IsNullOrWhiteSpace(pair.Key) || !Enum.IsDefined(pair.Value)))
            throw new ArgumentException("Invalid stored template identity or field history.");

        var version = new TemplateVersion(templateId, number, scope, definition, structureFingerprint,
            conditions, approvedBy, approvedAt, publishedTypes);
        if (version.PublishedTypes.Count != publishedTypes.Count)
            throw new ArgumentException("Stored template field history is incomplete.", nameof(publishedTypes));
        return version;
    }

    public static TemplateVersion Register(MemoryScope scope, TemplateDefinition definition,
        TemplateStructureFingerprint structureFingerprint,
        IReadOnlyDictionary<string, FieldCondition> conditions, string approvedBy, DateTimeOffset approvedAt)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return new TemplateVersion(Guid.NewGuid(), 1, scope, definition, structureFingerprint, conditions, approvedBy, approvedAt,
            new Dictionary<string, FieldDataType>());
    }

    public TemplateVersion PublishNext(TemplateDefinition definition, TemplateStructureFingerprint structureFingerprint,
        IReadOnlyDictionary<string, FieldCondition> conditions, string approvedBy, DateTimeOffset approvedAt)
    {
        var next = new TemplateVersion(TemplateId, checked(Number + 1), Scope, definition, structureFingerprint,
            conditions, approvedBy, approvedAt, PublishedTypes);
        var activeIds = Definition.GetAllFields().Select(field => field.Id).ToHashSet(StringComparer.Ordinal);
        if (next.Definition.GetAllFields().Any(field => PublishedTypes.ContainsKey(field.Id) && !activeIds.Contains(field.Id)))
            throw new ArgumentException("A retired field ID cannot be reassigned.", nameof(definition));

        return next;
    }

    public TemplateVersion Restore(TemplateVersion previous, string approvedBy, DateTimeOffset approvedAt)
    {
        ArgumentNullException.ThrowIfNull(previous);
        if (previous.Scope != Scope || previous.TemplateId != TemplateId || previous.Number >= Number)
            throw new ArgumentException("Only an earlier version of this template can be restored.", nameof(previous));

        return new TemplateVersion(TemplateId, checked(Number + 1), Scope, previous.Definition,
            previous.StructureFingerprint, previous.Conditions, approvedBy, approvedAt, PublishedTypes);
    }
}
