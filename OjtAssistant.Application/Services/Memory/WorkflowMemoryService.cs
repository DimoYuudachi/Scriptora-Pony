using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Workflow;

namespace OjtAssistant.Application.Services.Memory;

/// <summary>
/// 文書作成タスクと長期記憶を連携するサービス
/// </summary>
public sealed class WorkflowMemoryService
{
    private readonly SourceMemoryLearningService _learning;

    public WorkflowMemoryService(SourceMemoryLearningService learning)
    {
        _learning = learning ?? throw new ArgumentNullException(nameof(learning));
    }

    /// <summary>
    /// 完了済みタスクから長期記憶を抽出して保存する
    /// </summary>
    public Task<MemorySnapshot> LearnAsync(
        WorkflowCheckpoint checkpoint,
        IReadOnlyList<string> explicitInstructions,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(checkpoint);
        ArgumentNullException.ThrowIfNull(explicitInstructions);

        cancellationToken.ThrowIfCancellationRequested();

        if (!checkpoint.IsCompleted)
        {
            throw new InvalidOperationException(
                "未完了のタスクから記憶を抽出できません。");
        }

        return _learning.LearnAsync(
            checkpoint, explicitInstructions, "draft:" + checkpoint.Draft.Id, cancellationToken: cancellationToken);
    }
}
