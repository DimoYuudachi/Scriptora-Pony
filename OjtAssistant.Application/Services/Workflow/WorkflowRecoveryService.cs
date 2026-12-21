using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Workflow;
using OjtAssistant.Core.Models.Writing;

namespace OjtAssistant.Application.Services.Workflow;

/// <summary>
/// 文書作成タスクの保存・復元サービス
/// </summary>
public sealed class WorkflowRecoveryService
{
    private readonly IWorkflowCheckpointStore _store;
    internal IWorkflowCheckpointStore Checkpoints => _store;

    public WorkflowRecoveryService(
        IWorkflowCheckpointStore store)
    {
        _store = store
            ?? throw new ArgumentNullException(
                nameof(store));
    }

    /// <summary>
    /// 新しい下書きを保存する
    /// </summary>
    public async Task<WorkflowCheckpoint> SaveDraftAsync(
        WorkflowDraft draft,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);

        var checkpoint = new WorkflowCheckpoint
        {
            Draft = draft,
            SchemaVersion = draft.TemplateContext is null ? WorkflowCheckpoint.LegacySchemaVersion : WorkflowCheckpoint.CurrentSchemaVersion,

            Revision = 1,

            UpdatedAt = DateTimeOffset.UtcNow
        };

        await _store.SaveAsync(
            checkpoint,
            expectedRevision: 0,
            cancellationToken);

        return checkpoint;
    }

    /// <summary>
    /// 未完了タスクの一覧を取得する
    /// </summary>
    public async Task<IReadOnlyList<WorkflowCheckpoint>>
        ListPendingAsync(
            MemoryScope scope,
            CancellationToken cancellationToken = default)
    {
        var checkpoints = await _store.ListAsync(
            scope,
            cancellationToken);

        return checkpoints
            .Where(item => !item.IsCompleted)
            .ToArray();
    }

    /// <summary>
    /// 未完了タスクを復元する
    /// </summary>
    public async Task<WorkflowCheckpoint> ResumeAsync(
        MemoryScope scope,
        Guid draftId,
        CancellationToken cancellationToken = default)
    {
        var checkpoint = await GetPendingAsync(
            scope,
            draftId,
            cancellationToken);

        await ValidateSourceAsync(
            checkpoint.Draft,
            cancellationToken);

        return checkpoint;
    }

    /// <summary>
    /// ユーザーの確認・修正内容を保存する
    /// </summary>
    public async Task<WorkflowCheckpoint> SaveReviewAsync(
        MemoryScope scope,
        Guid draftId,
        long expectedRevision,
        IReadOnlyList<ApprovedFieldValue> approvedFields,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(
            approvedFields);

        var checkpoint = await GetPendingAsync(
            scope,
            draftId,
            cancellationToken);

        if (checkpoint.Revision != expectedRevision)
        {
            throw new InvalidOperationException(
                "確認内容が既に更新されています。");
        }

        if (checkpoint.Draft.TemplateContext is not null)
            OjtAssistant.Application.Services.Generation.TemplateDraftReview.Validate(checkpoint.Draft, approvedFields, publishing: false);
        else
            ValidateApprovedFields(checkpoint.Draft, approvedFields);

        var updated = checkpoint with
        {
            ApprovedFields = approvedFields.ToArray(),
            EmptyReviewConfirmed = checkpoint.Draft.TemplateContext is not null && approvedFields.Count == 0,
            Publication = null,
            OutputFilePath = null,
            PendingOutputHash = null,

            Revision = checked(
                checkpoint.Revision + 1),

            UpdatedAt = DateTimeOffset.UtcNow
        };

        await _store.SaveAsync(
            updated,
            expectedRevision,
            cancellationToken);

        return updated;
    }

    public async Task<WorkflowCheckpoint> PrepareExportAsync(WorkflowCheckpoint checkpoint, string outputPath,
        SpreadsheetWriteResult staged, CancellationToken cancellationToken = default)
    {
        outputPath = Path.GetFullPath(outputPath);
        if ((staged.WrittenCellCount == 0 && !checkpoint.EmptyReviewConfirmed) || staged.WrittenCellCount != checkpoint.ApprovedFields.Count ||
            string.Equals(outputPath, Path.GetFullPath(checkpoint.Draft.SourceFilePath), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("出力内容が正しくありません。");
        var hash = await DocumentWorkflowService.CalculateHashAsync(staged.OutputFilePath, cancellationToken);
        var pending = checkpoint with
        {
            OutputFilePath = outputPath,
            PendingOutputHash = hash,
            Revision = checked(checkpoint.Revision + 1),
            UpdatedAt = DateTimeOffset.UtcNow
        };
        await _store.SaveAsync(pending, checkpoint.Revision, cancellationToken);
        return pending;
    }

    public async Task<WorkflowCheckpoint?> RecoverPublishedExportAsync(WorkflowCheckpoint checkpoint,
        CancellationToken cancellationToken = default)
    {
        if (checkpoint.IsCompleted) return checkpoint;
        if (checkpoint.PendingOutputHash is null || !File.Exists(checkpoint.OutputFilePath)) return null;

        var path = checkpoint.OutputFilePath!;
        if (await DocumentWorkflowService.CalculateHashAsync(path, cancellationToken) != checkpoint.PendingOutputHash) return null;

        try
        {
            return await CompleteAsync(checkpoint.Draft.Scope, checkpoint.Draft.Id, checkpoint.Revision,
                new SpreadsheetWriteResult
                {
                    PlanId = checkpoint.Draft.Id,
                    OutputFilePath = path,
                    WrittenCellCount = checkpoint.ApprovedFields.Count
                }, cancellationToken);
        }
        catch (InvalidOperationException)
        {
            var current = await _store.LoadAsync(checkpoint.Draft.Scope, checkpoint.Draft.Id, cancellationToken);
            if (current is { IsCompleted: true } && current.OutputFilePath == path) return current;
            throw;
        }
    }

    /// <summary>
    /// 正常に出力されたタスクを完了状態にする
    /// </summary>
    public async Task<WorkflowCheckpoint> CompleteAsync(
        MemoryScope scope,
        Guid draftId,
        long expectedRevision,
        SpreadsheetWriteResult result,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(result);

        var checkpoint = await GetPendingAsync(
            scope,
            draftId,
            cancellationToken);

        if (checkpoint.Revision != expectedRevision)
        {
            throw new InvalidOperationException(
                "チェックポイントが既に更新されています。");
        }

        var outputPath = Path.GetFullPath(
            result.OutputFilePath);

        if (!File.Exists(outputPath))
        {
            throw new FileNotFoundException(
                "出力ファイルが存在しません。");
        }

        if (string.Equals(
            outputPath,
            Path.GetFullPath(
                checkpoint.Draft.SourceFilePath),
            StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "元のファイルは出力結果として指定できません。");
        }

        if ((result.WrittenCellCount == 0 && !checkpoint.EmptyReviewConfirmed) ||
            result.WrittenCellCount !=
                checkpoint.ApprovedFields.Count)
        {
            throw new InvalidDataException(
                "出力された項目数が一致しません。");
        }

        var updated = checkpoint with
        {
            IsCompleted = true,
            PublishedOutputHash = checkpoint.Draft.TemplateContext is null && checkpoint.Publication is null ? null : checkpoint.PendingOutputHash,
            PendingOutputHash = null,

            OutputFilePath = outputPath,

            Revision = checked(
                checkpoint.Revision + 1),

            UpdatedAt = DateTimeOffset.UtcNow
        };

        await _store.SaveAsync(
            updated,
            expectedRevision,
            cancellationToken);

        return updated;
    }

    /// <summary>
    /// 未完了チェックポイントを取得する
    /// </summary>
    private async Task<WorkflowCheckpoint> GetPendingAsync(
        MemoryScope scope,
        Guid draftId,
        CancellationToken cancellationToken)
    {
        var checkpoint = await _store.LoadAsync(
            scope,
            draftId,
            cancellationToken);

        if (checkpoint is null)
        {
            throw new KeyNotFoundException(
                "対象のタスクが存在しません。");
        }

        if (checkpoint.Draft.Scope != scope)
        {
            throw new UnauthorizedAccessException(
                "所属範囲が一致しません。");
        }

        if (checkpoint.IsCompleted)
        {
            throw new InvalidOperationException(
                "対象のタスクは既に完了しています。");
        }

        return checkpoint;
    }

    /// <summary>
    /// 元ファイルの状態を確認する
    /// </summary>
    private static async Task ValidateSourceAsync(
        WorkflowDraft draft,
        CancellationToken cancellationToken)
    {
        var hash = await DocumentWorkflowService.CalculateHashAsync(draft.SourceFilePath, cancellationToken);

        if (!string.Equals(
            hash,
            draft.SourceFileHash,
            StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "保存後に元のファイルが変更されています。");
        }
    }

    /// <summary>
    /// 確認済み項目の保存内容を検証する
    /// </summary>
    private static void ValidateApprovedFields(
        WorkflowDraft draft,
        IReadOnlyList<ApprovedFieldValue> approvedFields)
    {
        var generatedIds = draft.Generation.Fields
            .Select(field => field.FieldId)
            .ToHashSet(StringComparer.Ordinal);

        var templateFields = draft.Template
            .GetAllFields()
            .ToDictionary(
                field => field.Id,
                StringComparer.Ordinal);

        var approvedIds = new HashSet<string>(
            StringComparer.Ordinal);

        var positions =
            new HashSet<(int Row, int Column)>();

        foreach (var approved in approvedFields)
        {
            ArgumentNullException.ThrowIfNull(approved);

            if (!generatedIds.Contains(approved.FieldId) ||
                !approvedIds.Add(approved.FieldId))
            {
                throw new InvalidDataException(
                    "確認済み項目が正しくありません。");
            }

            if (!templateFields.TryGetValue(
                    approved.FieldId,
                    out var field) ||
                !field.Range.Contains(approved.Position))
            {
                throw new InvalidDataException(
                    "許可された範囲外の項目です。");
            }

            if (!positions.Add((
                approved.Position.Row,
                approved.Position.Column)))
            {
                throw new InvalidDataException(
                    "セルの位置が重複しています。");
            }

            if (string.IsNullOrWhiteSpace(approved.Value) ||
                approved.Value.Length > 32767)
            {
                throw new InvalidDataException(
                    "項目の値が正しくありません。");
            }
        }
    }
}
