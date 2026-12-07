namespace OjtAssistant.Core.Models.Memory;

/// <summary>
/// タスク再開用のチェックポイント
/// </summary>
public sealed record TaskCheckpoint
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public required MemoryScope Scope { get; init; }

    public required string TaskId { get; init; }

    public required string TaskName { get; init; }

    public required string CurrentStage { get; init; }

    public string Summary { get; init; } = "";

    public string NextAction { get; init; } = "";

    public CheckpointStatus Status { get; init; }
        = CheckpointStatus.InProgress;

    public MemorySensitivity Sensitivity { get; init; }
        = MemorySensitivity.Internal;

    public IReadOnlyList<string> CompletedSteps
    {
        get;
        init;
    } = Array.Empty<string>();

    public IReadOnlyList<string> PendingSteps
    {
        get;
        init;
    } = Array.Empty<string>();

    public IReadOnlyList<Guid> RelatedMemoryIds
    {
        get;
        init;
    } = Array.Empty<Guid>();

    public string? TemplateId { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Guid? TemplateRegistrationId { get; init; }

    public DateTimeOffset CreatedAt { get; init; }
        = DateTimeOffset.UtcNow;

    public DateTimeOffset UpdatedAt { get; init; }
        = DateTimeOffset.UtcNow;

    public int Revision { get; init; } = 1;

    /// <summary>
    /// タスクを再開できるかどうかを判定する
    /// </summary>
    public bool CanResume =>
        Status is CheckpointStatus.InProgress
            or CheckpointStatus.WaitingForUser;
}
