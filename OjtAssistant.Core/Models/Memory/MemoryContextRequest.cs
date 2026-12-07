namespace OjtAssistant.Core.Models.Memory;

/// <summary>
/// メモリコンテキストの取得要求
/// </summary>
public sealed record MemoryContextRequest
{
    public required MemoryScope Scope { get; init; }

    public required string TaskDescription { get; init; }

    public string? TaskId { get; init; }
    public string? DocumentId { get; init; }
    public Guid? TemplateRegistrationId { get; init; }
    public DateOnly? BeforeDate { get; init; }

    public IReadOnlyList<string> Keywords { get; init; }
        = Array.Empty<string>();

    public IReadOnlyList<MemoryCategory> PreferredCategories
    {
        get;
        init;
    } = Array.Empty<MemoryCategory>();

    public bool IncludeSharedMemory { get; init; } = true;

    public bool IncludeCheckpoint { get; init; } = true;

    public int MaximumEntries { get; init; } = 30;

    public int MaximumCharacters { get; init; } = 12000;

    public MemoryProcessingMode ProcessingMode { get; init; }
        = MemoryProcessingMode.Local;

    public MemorySensitivity MaximumSensitivity { get; init; }
        = MemorySensitivity.Public;

    public bool AllowExternalProcessing { get; init; }
}
