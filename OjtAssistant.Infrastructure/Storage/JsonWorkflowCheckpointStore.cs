using System.Security.Cryptography;
using System.Text.Json;
using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Workflow;

namespace OjtAssistant.Infrastructure.Storage;

/// <summary>
/// JSON形式のワークフローチェックポイント保存処理
/// </summary>
public sealed class JsonWorkflowCheckpointStore
    : IWorkflowCheckpointStore
{
    private const long MaximumFileSize =
        32L * 1024 * 1024;

    private readonly string _rootDirectory;

    private readonly JsonSerializerOptions _options = new()
    {
        WriteIndented = true,
        MaxDepth = 64
    };

    public JsonWorkflowCheckpointStore(
        string rootDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(
            rootDirectory);

        _rootDirectory = Path.GetFullPath(
            rootDirectory);
    }

    /// <summary>
    /// チェックポイントを保存する
    /// </summary>
    public async Task SaveAsync(
        WorkflowCheckpoint checkpoint,
        long expectedRevision,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(checkpoint);

        ArgumentNullException.ThrowIfNull(
            checkpoint.Draft);

        cancellationToken.ThrowIfCancellationRequested();

        ValidateCheckpoint(
            checkpoint,
            checkpoint.Draft.Scope,
            checkpoint.Draft.Id);

        if (expectedRevision < 0 ||
            expectedRevision == long.MaxValue ||
            checkpoint.Revision != expectedRevision + 1)
        {
            throw new InvalidDataException(
                "リビジョンが正しくありません。");
        }

        var directory = GetScopeDirectory(
            checkpoint.Draft.Scope);

        Directory.CreateDirectory(directory);

        var path = GetFilePath(
            checkpoint.Draft.Scope,
            checkpoint.Draft.Id);

        var temporaryPath = Path.Combine(
            directory,
            $".{Guid.NewGuid():N}.tmp");

        // プロセス間の同時書き込みを防止する
        await using var lockStream = new FileStream(
            path + ".lock",
            FileMode.OpenOrCreate,
            FileAccess.ReadWrite,
            FileShare.None);

        var current = await LoadAsync(
            checkpoint.Draft.Scope,
            checkpoint.Draft.Id,
            cancellationToken);

        var currentRevision = current?.Revision ?? 0;

        if (currentRevision != expectedRevision)
        {
            throw new InvalidOperationException(
                "チェックポイントが既に更新されています。");
        }

        // Completed exports are immutable except for the multi-sheet retry flag.
        if (current?.IsCompleted == true && (current.Publication is null ||
            current.LearningFailed == checkpoint.LearningFailed ||
            JsonSerializer.Serialize(current with { Revision = checkpoint.Revision, LearningFailed = checkpoint.LearningFailed }, _options)
                != JsonSerializer.Serialize(checkpoint, _options)))
        {
            throw new InvalidOperationException(
                "完了済みのタスクは更新できません。");
        }

        try
        {
            await using (var stream = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None))
            {
                await JsonSerializer.SerializeAsync(
                    stream,
                    checkpoint,
                    _options,
                    cancellationToken);

                if (stream.Length > MaximumFileSize)
                {
                    throw new InvalidDataException(
                        "保存データのサイズが上限を超えています。");
                }

                await stream.FlushAsync(
                    cancellationToken);

                stream.Flush(flushToDisk: true);
            }

            cancellationToken.ThrowIfCancellationRequested();

            File.Move(
                temporaryPath,
                path,
                overwrite: current is not null);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    /// <summary>
    /// チェックポイントを読み込む
    /// </summary>
    public async Task<WorkflowCheckpoint?> LoadAsync(
        MemoryScope scope,
        Guid draftId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var path = GetFilePath(scope, draftId);

        if (!File.Exists(path))
        {
            return null;
        }

        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read | FileShare.Delete);

        if (stream.Length > MaximumFileSize)
        {
            throw new InvalidDataException(
                "保存データのサイズが上限を超えています。");
        }

        var checkpoint =
            await JsonSerializer.DeserializeAsync<
                WorkflowCheckpoint>(
                    stream,
                    _options,
                    cancellationToken);

        if (checkpoint is null)
        {
            throw new InvalidDataException(
                "チェックポイントを読み込めません。");
        }

        ValidateCheckpoint(
            checkpoint,
            scope,
            draftId);

        return checkpoint;
    }

    /// <summary>
    /// 指定された所属範囲のチェックポイント一覧を取得する
    /// </summary>
    public async Task<IReadOnlyList<WorkflowCheckpoint>>
        ListAsync(
            MemoryScope scope,
            CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var directory = GetScopeDirectory(scope);

        if (!Directory.Exists(directory))
        {
            return Array.Empty<WorkflowCheckpoint>();
        }

        var checkpoints = new List<WorkflowCheckpoint>();

        foreach (var path in Directory.EnumerateFiles(
            directory,
            "*.json",
            SearchOption.TopDirectoryOnly))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var fileName =
                Path.GetFileNameWithoutExtension(path);

            if (!Guid.TryParseExact(
                fileName,
                "N",
                out var draftId))
            {
                continue;
            }

            var checkpoint = await LoadAsync(
                scope,
                draftId,
                cancellationToken);

            if (checkpoint is not null)
            {
                checkpoints.Add(checkpoint);
            }
        }

        return checkpoints
            .OrderByDescending(item => item.UpdatedAt)
            .ToArray();
    }

    /// <summary>
    /// 所属範囲ごとの保存先を生成する
    /// </summary>
    private string GetScopeDirectory(
        MemoryScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);

        var scopeBytes =
            JsonSerializer.SerializeToUtf8Bytes(scope);

        var scopeHash = Convert.ToHexString(
            SHA256.HashData(scopeBytes));

        return Path.Combine(
            _rootDirectory,
            scopeHash);
    }

    private string GetFilePath(
        MemoryScope scope,
        Guid draftId)
    {
        if (draftId == Guid.Empty)
        {
            throw new ArgumentException(
                "下書きIDが正しくありません。",
                nameof(draftId));
        }

        return Path.Combine(
            GetScopeDirectory(scope),
            $"{draftId:N}.json");
    }

    /// <summary>
    /// 保存データの基本的な整合性を検証する
    /// </summary>
    private static void ValidateCheckpoint(
        WorkflowCheckpoint checkpoint,
        MemoryScope scope,
        Guid draftId)
    {
        if (checkpoint.SchemaVersion !=
            (checkpoint.Draft?.TemplateContext is null ? WorkflowCheckpoint.LegacySchemaVersion : WorkflowCheckpoint.CurrentSchemaVersion))
        {
            throw new NotSupportedException(
                "未対応のデータ形式です。");
        }

        ArgumentNullException.ThrowIfNull(
            checkpoint.Draft);

        ArgumentNullException.ThrowIfNull(
            checkpoint.Draft.Generation);

        ArgumentNullException.ThrowIfNull(
            checkpoint.Draft.Template);

        ArgumentNullException.ThrowIfNull(
            checkpoint.ApprovedFields);

        if (checkpoint.Draft.Scope != scope ||
            checkpoint.Draft.Generation.Scope != scope)
        {
            throw new UnauthorizedAccessException(
                "所属範囲が一致しません。");
        }

        if (checkpoint.Draft.Id != draftId)
        {
            throw new InvalidDataException(
                "下書きIDが一致しません。");
        }

        if (!string.Equals(
            checkpoint.Draft.TemplateId,
            checkpoint.Draft.Generation.TemplateId,
            StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                "テンプレートIDが一致しません。");
        }

        if (checkpoint.Revision < 1)
        {
            throw new InvalidDataException(
                "リビジョンが正しくありません。");
        }

        if (checkpoint.IsCompleted &&
            string.IsNullOrWhiteSpace(
                checkpoint.OutputFilePath))
        {
            throw new InvalidDataException(
                "出力ファイルの情報がありません。");
        }
    }
}
