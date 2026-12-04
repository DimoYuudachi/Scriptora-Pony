using OjtAssistant.Core.Models.Workflow;

namespace OjtAssistant.Core.Models.Memory;

/// <summary>
/// 長期記憶の抽出要求
/// </summary>
public sealed record MemoryExtractionRequest
{
    public required MemoryScope Scope { get; init; }

    public required WorkflowCheckpoint Checkpoint { get; init; }

    public IReadOnlyList<MemoryEntry> ExistingMemories
    {
        get;
        init;
    } = Array.Empty<MemoryEntry>();

    public IReadOnlyList<string> ExplicitInstructions
    {
        get;
        init;
    } = Array.Empty<string>();
}