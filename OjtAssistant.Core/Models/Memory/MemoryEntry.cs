namespace OjtAssistant.Core.Models.Memory;

/// <summary>
/// 個別のメモリ情報
/// </summary>
public sealed record MemoryEntry
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public required MemoryScope Scope { get; init; }

    public required string Title { get; init; }

    public required string Content { get; init; }

    public MemoryCategory Category { get; init; }

    public MemorySource Source { get; init; }

    public MemorySensitivity Sensitivity { get; init; }
        = MemorySensitivity.Internal;

    public MemoryStatus Status { get; init; }
        = MemoryStatus.PendingReview;

    public string? SourceReference { get; init; }
    public string? Evidence { get; init; }
    public string? DocumentId { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Guid? TemplateRegistrationId { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public TemplateMemoryInfo? TemplateMemory { get; init; }
    public DateOnly? RecordDate { get; init; }

    public IReadOnlyList<string> Tags { get; init; }
        = Array.Empty<string>();

    public DateTimeOffset CreatedAt { get; init; }
        = DateTimeOffset.UtcNow;

    public DateTimeOffset UpdatedAt { get; init; }
        = DateTimeOffset.UtcNow;

    public int Revision { get; init; } = 1;

    /// <summary>
    /// メモリが確認済みかどうかを判定する
    /// </summary>
    public bool IsConfirmed =>
        Status == MemoryStatus.Confirmed;
}
