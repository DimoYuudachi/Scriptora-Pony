using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Templates;

namespace OjtAssistant.Core.Models.Generation;

public sealed record TemplateCurrentFact(string? FieldId, GenerationFact Fact);

public sealed record TemplateMemoryReference(Guid Id, string FieldId, TemplateMemoryUse Use,
    string Content, DateTimeOffset ApprovedAt, DateTimeOffset? ExpiresAt, int Revision);

public sealed record TemplateGenerationContext(Guid RegistrationId, int Version, string DocumentId,
    string BindingHash, DateOnly? Period, string InputCulture, IReadOnlyList<string> ReferenceSheets,
    IReadOnlyList<string> RequiredFields, IReadOnlyDictionary<string, FieldCondition> Conditions,
    IReadOnlyDictionary<string, string?> ConfirmedInputs, IReadOnlyList<TemplateCurrentFact> Facts,
    IReadOnlyList<TemplateMemoryReference> Memory, MemoryProcessingMode ProcessingMode,
    MemorySensitivity MaximumSensitivity, bool AllowExternalProcessing);
