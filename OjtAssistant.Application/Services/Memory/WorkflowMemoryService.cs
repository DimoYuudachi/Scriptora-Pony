using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Workflow;

namespace OjtAssistant.Application.Services.Memory;

/// <summary>
/// 文書作成タスクと長期記憶を連携するサービス
/// </summary>
public sealed class WorkflowMemoryService
{
    private readonly IMemoryStore _store;
    private readonly IMemoryExtractor _extractor;
    private readonly MemoryUpdateService _updater;

    public WorkflowMemoryService(
        IMemoryStore store,
        IMemoryExtractor extractor,
        MemoryUpdateService updater)
    {
        _store = store
            ?? throw new ArgumentNullException(nameof(store));

        _extractor = extractor
            ?? throw new ArgumentNullException(nameof(extractor));

        _updater = updater
            ?? throw new ArgumentNullException(nameof(updater));
    }

    /// <summary>
    /// 完了済みタスクから長期記憶を抽出して保存する
    /// </summary>
    public async Task<MemorySnapshot> LearnAsync(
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

        return await new SourceMemoryLearningService(_store, _extractor, _updater.Validator).LearnAsync(
            checkpoint, explicitInstructions, "draft:" + checkpoint.Draft.Id, cancellationToken: cancellationToken);
    }
}
