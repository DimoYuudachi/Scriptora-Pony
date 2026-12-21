using OjtAssistant.Core.Models.Generation;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Templates;

namespace OjtAssistant.Core.Models.Workflow;

/// <summary>
/// 文書作成ワークフローの下書き
/// </summary>
public sealed record WorkflowDraft
{
    public const int CurrentTemplateApprovalVersion = 2;

    public Guid Id { get; init; } = Guid.NewGuid();

    public required MemoryScope Scope { get; init; }

    public required string TemplateId { get; init; }

    public required TemplateDefinition Template { get; init; }

    public required ContentGenerationResult Generation
    {
        get;
        init;
    }

    public required string SourceFilePath { get; init; }

    public required string SourceFileHash { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public TemplateGenerationContext? TemplateContext { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? TemplateApprovalVersion { get; init; }
    public IReadOnlyList<DateOnly> UsedMemoryDates { get; init; } = [];
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public MemoryProcessingMode? WeeklyProcessingMode { get; init; }
    public IReadOnlyList<string> MemoryInstructions { get; init; } = Array.Empty<string>();

    public DateTimeOffset CreatedAt { get; init; }
        = DateTimeOffset.UtcNow;
}
