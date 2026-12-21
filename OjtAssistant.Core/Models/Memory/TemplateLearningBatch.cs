using OjtAssistant.Core.Models.Documents;

namespace OjtAssistant.Core.Models.Memory;

public enum TemplateLearningSourceKind { Cell, Formula, Merge, Drawing }

public sealed record TemplateLearningSource(string Id, string SheetName, bool IsReference,
    TemplateLearningSourceKind Kind, CellRange? Range, uint? ShapeId, int Offset, string Text,
    string SourceVersion, string? Format = null, string? Label = null);

public sealed record TemplateLearningSuggestion(string SourceId, TemplateMemoryKind Kind, string Title,
    string Content, string? SuggestedFieldId = null);

public sealed record TemplateLearningBatch(IReadOnlyList<TemplateLearningSource> Sources,
    IReadOnlyList<TemplateLearningSuggestion> Suggestions, string Model, int? InputTokens, int? OutputTokens,
    long ElapsedMilliseconds, bool SplitRequired = false,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    int? RequestCount = null);
