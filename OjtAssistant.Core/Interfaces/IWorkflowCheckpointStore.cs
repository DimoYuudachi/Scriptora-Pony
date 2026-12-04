using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Workflow;

namespace OjtAssistant.Core.Interfaces;

/// <summary>
/// ワークフローチェックポイントの保存インターフェース
/// </summary>
public interface IWorkflowCheckpointStore
{
    Task SaveAsync(
        WorkflowCheckpoint checkpoint,
        long expectedRevision,
        CancellationToken cancellationToken = default);

    Task<WorkflowCheckpoint?> LoadAsync(
        MemoryScope scope,
        Guid draftId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<WorkflowCheckpoint>> ListAsync(
        MemoryScope scope,
        CancellationToken cancellationToken = default);
}
