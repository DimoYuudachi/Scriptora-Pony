namespace OjtAssistant.Core.Models.Memory;

/// <summary>
/// タスクの進行状態
/// </summary>
public enum CheckpointStatus
{
    InProgress,
    WaitingForUser,
    Completed,
    Cancelled
}
