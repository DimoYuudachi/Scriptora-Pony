using OjtAssistant.Core.Models.Memory;

namespace OjtAssistant.Core.Models.Generation;

/// <summary>
/// 今回の作業に関する事実情報
/// </summary>
public sealed record GenerationFact
{
    public required string Id { get; init; }

    public required string Content { get; init; }

    public MemorySensitivity Sensitivity { get; init; }
        = MemorySensitivity.Internal;
}
