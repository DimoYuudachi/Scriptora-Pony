using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Encodings.Web;
using System.Text.Unicode;
using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Validation;

namespace OjtAssistant.Application.Services.Memory;

/// <summary>
/// AI処理用のメモリコンテキストを構築する
/// </summary>
public sealed class MemoryContextBuilder
    : IMemoryContextBuilder
{
    private readonly IMemoryStore _memoryStore;

    private readonly IMemoryRetriever _retriever;

    private readonly MemoryAccessPolicy _accessPolicy;

    private readonly MemorySnapshotValidator _validator =
        new();

    private static readonly JsonSerializerOptions
        JsonOptions = new()
        {
            PropertyNamingPolicy =
                JsonNamingPolicy.CamelCase,

            Encoder = JavaScriptEncoder.Create(
                UnicodeRanges.All),

            WriteIndented = false,

            Converters =
            {
                new JsonStringEnumConverter()
            }
        };

    public MemoryContextBuilder(
        IMemoryStore memoryStore,
        IMemoryRetriever retriever,
        MemoryAccessPolicy accessPolicy)
    {
        _memoryStore = memoryStore
            ?? throw new ArgumentNullException(
                nameof(memoryStore));

        _retriever = retriever
            ?? throw new ArgumentNullException(
                nameof(retriever));

        _accessPolicy = accessPolicy
            ?? throw new ArgumentNullException(
                nameof(accessPolicy));
    }

    public async Task<MemoryContext> BuildAsync(
        MemoryContextRequest request,
        CancellationToken cancellationToken = default)
    {
        _accessPolicy.ValidateRequest(request);

        var retrieved = await _retriever.RetrieveAsync(
            request,
            cancellationToken);

        // 取得結果に対してもアクセス制御を適用する
        var candidates = retrieved
            .Where(entry =>
                _accessPolicy.CanUse(entry, request))
            .Take(request.MaximumEntries)
            .ToArray();

        var selected = new List<MemoryEntry>();

        var checkpoint = await FindCheckpointAsync(
            request,
            cancellationToken);

        var truncated = false;

        foreach (var entry in candidates)
        {
            cancellationToken
                .ThrowIfCancellationRequested();

            selected.Add(entry);

            var candidateContent = SerializeContext(
                selected,
                checkpoint: null);

            if (candidateContent.Length >
                request.MaximumCharacters)
            {
                selected.RemoveAt(selected.Count - 1);

                truncated = true;
            }
        }

        if (checkpoint is not null)
        {
            var selectedIds = selected
                .Select(entry => entry.Id)
                .ToHashSet();

            // 参照先のメモリが不足している場合は復元しない
            if (!checkpoint.RelatedMemoryIds.All(
                selectedIds.Contains))
            {
                checkpoint = null;

                truncated = true;
            }
        }

        var content = SerializeContext(
            selected,
            checkpoint);

        if (content.Length >
            request.MaximumCharacters &&
            checkpoint is not null)
        {
            checkpoint = null;

            truncated = true;

            content = SerializeContext(
                selected,
                checkpoint);
        }

        if (content.Length > request.MaximumCharacters)
        {
            throw new InvalidOperationException(
                "コンテキストのサイズが上限を超えています。");
        }

        return new MemoryContext
        {
            Scope = request.Scope,

            TaskDescription = request.TaskDescription,

            Entries = selected.AsReadOnly(),

            Checkpoint = checkpoint,

            Content = content,

            IsTruncated = truncated
        };
    }

    /// <summary>
    /// 現在のタスクのチェックポイントを取得する
    /// </summary>
    private async Task<TaskCheckpoint?>
        FindCheckpointAsync(
            MemoryContextRequest request,
            CancellationToken cancellationToken)
    {
        if (!request.IncludeCheckpoint ||
            string.IsNullOrWhiteSpace(request.TaskId))
        {
            return null;
        }

        var snapshot = await _memoryStore.LoadAsync(
            request.Scope,
            cancellationToken);

        if (snapshot is null)
        {
            return null;
        }

        _validator.Validate(snapshot);

        if (snapshot.Scope != request.Scope)
        {
            throw new MemoryValidationException(
                "チェックポイントの所属範囲が一致しません。");
        }

        return snapshot.Checkpoints
            .Where(checkpoint =>
                checkpoint.TaskId == request.TaskId &&
                _accessPolicy.CanUse(
                    checkpoint, request))
            .OrderByDescending(
                checkpoint => checkpoint.UpdatedAt)
            .ThenByDescending(
                checkpoint => checkpoint.Revision)
            .ThenBy(checkpoint => checkpoint.Id)
            .FirstOrDefault();
    }

    /// <summary>
    /// メモリを参考データとしてJSONに変換する
    /// </summary>
    private static string SerializeContext(
        IReadOnlyList<MemoryEntry> entries,
        TaskCheckpoint? checkpoint)
    {
        var payload = new
        {
            dataType = "memory_context",

            trustLevel = "reference_data",

            memories = entries.Select(entry => new
            {
                entry.Category,

                entry.Title,

                entry.Content,

                entry.Source,

                entry.UpdatedAt
            }),

            checkpoint = checkpoint is null
                ? null
                : new
                {
                    checkpoint.TaskName,

                    checkpoint.CurrentStage,

                    checkpoint.Summary,

                    checkpoint.NextAction,

                    checkpoint.Status,

                    checkpoint.CompletedSteps,

                    checkpoint.PendingSteps
                }
        };

        return JsonSerializer.Serialize(
            payload,
            JsonOptions);
    }
}
