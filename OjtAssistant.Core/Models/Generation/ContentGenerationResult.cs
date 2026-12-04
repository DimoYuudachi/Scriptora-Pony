using OjtAssistant.Core.Models.Memory;

namespace OjtAssistant.Core.Models.Generation;

/// <summary>
/// コンテンツ生成結果
/// </summary>
public sealed record ContentGenerationResult
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public required MemoryScope Scope { get; init; }

    public required string TemplateId { get; init; }

    public required DateOnly TargetDate { get; init; }

    public IReadOnlyList<GeneratedFieldValue> Fields
    {
        get;
        init;
    } = Array.Empty<GeneratedFieldValue>();

    public IReadOnlyList<string> SkippedFieldIds
    {
        get;
        init;
    } = Array.Empty<string>();

    public string ModelName { get; init; }
        = string.Empty;

    public int? InputTokens { get; init; }

    public int? OutputTokens { get; init; }

    public DateTimeOffset GeneratedAt { get; init; }
        = DateTimeOffset.UtcNow;

    public bool RequiresReview => true;
}
