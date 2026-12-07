using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Validation;

namespace OjtAssistant.Application.Services.Memory;

/// <summary>
/// 現在のタスクに関連するメモリを取得する
/// </summary>
public sealed class MemoryRetriever : IMemoryRetriever
{
    private readonly IMemoryStore _memoryStore;

    private readonly MemoryAccessPolicy _accessPolicy;

    private readonly MemoryRelevanceScorer _scorer;

    private readonly MemorySnapshotValidator _validator =
        new();

    public MemoryRetriever(
        IMemoryStore memoryStore,
        MemoryAccessPolicy accessPolicy,
        MemoryRelevanceScorer scorer)
    {
        _memoryStore = memoryStore
            ?? throw new ArgumentNullException(
                nameof(memoryStore));

        _accessPolicy = accessPolicy
            ?? throw new ArgumentNullException(
                nameof(accessPolicy));

        _scorer = scorer
            ?? throw new ArgumentNullException(
                nameof(scorer));
    }

    public async Task<IReadOnlyList<MemoryEntry>>
        RetrieveAsync(
            MemoryContextRequest request,
            CancellationToken cancellationToken = default)
    {
        _accessPolicy.ValidateRequest(request);

        cancellationToken.ThrowIfCancellationRequested();

        var entries = new List<MemoryEntry>();

        await AddEntriesAsync(
            entries,
            request.Scope,
            cancellationToken);

        if (MemoryAccessPolicy.IncludesSharedMemory(request) &&
            request.Scope.WorkspaceId !=
                MemoryAccessPolicy.SharedWorkspaceId)
        {
            var sharedScope = new MemoryScope(
                request.Scope.UserId,
                MemoryAccessPolicy.SharedWorkspaceId);

            await AddEntriesAsync(
                entries,
                sharedScope,
                cancellationToken);
        }

        cancellationToken.ThrowIfCancellationRequested();

        var results = entries
            .Where(entry =>
                _accessPolicy.CanUse(entry, request))
            .OrderByDescending(entry =>
                _scorer.Calculate(entry, request))
            .ThenByDescending(entry => entry.UpdatedAt)
            .ThenBy(entry => entry.Id)
            .GroupBy(entry => entry.Content.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .Take(request.MaximumEntries)
            .ToArray();

        return Array.AsReadOnly(results);
    }

    /// <summary>
    /// 指定された範囲のメモリを読み込む
    /// </summary>
    private async Task AddEntriesAsync(
        List<MemoryEntry> destination,
        MemoryScope scope,
        CancellationToken cancellationToken)
    {
        var snapshot = await _memoryStore.LoadAsync(
            scope,
            cancellationToken);

        if (snapshot is null)
        {
            return;
        }

        _validator.Validate(snapshot);

        if (snapshot.Scope != scope)
        {
            throw new MemoryValidationException(
                "取得したメモリの所属範囲が一致しません。");
        }

        destination.AddRange(snapshot.Entries);
    }
}
