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

    public Task<IReadOnlyList<MemoryEntry>>
        RetrieveAsync(
            MemoryContextRequest request,
            CancellationToken cancellationToken = default) =>
        RetrieveCoreAsync(request, entry => _accessPolicy.CanUse(entry, request), null, cancellationToken);

    internal Task<IReadOnlyList<MemoryEntry>> RetrieveTemplateAsync(MemoryContextRequest request, TemplateMemoryUse use,
        IReadOnlyDictionary<string, string> compatibleFields, MemorySnapshot current, CancellationToken cancellationToken) =>
        RetrieveCoreAsync(request, entry => MemoryAccessPolicy.CanUseTemplateEntry(entry, request, use, compatibleFields),
            current, cancellationToken);

    private async Task<IReadOnlyList<MemoryEntry>> RetrieveCoreAsync(MemoryContextRequest request,
        Func<MemoryEntry, bool> canUse, MemorySnapshot? current, CancellationToken cancellationToken)
    {
        _accessPolicy.ValidateRequest(request);

        cancellationToken.ThrowIfCancellationRequested();

        var entries = new List<MemoryEntry>();

        if (current is not null)
        {
            if (current.Scope != request.Scope)
                throw new MemoryValidationException("取得したメモリの所属範囲が一致しません。");
            entries.AddRange(current.Entries);
        }
        else
            await AddEntriesAsync(entries, request.Scope, cancellationToken);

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
            .Where(canUse)
            .OrderByDescending(entry =>
                _scorer.Calculate(entry, request))
            .ThenByDescending(entry => entry.UpdatedAt)
            .ThenBy(entry => entry.Id)
            .GroupBy(entry => current is null
                ? entry.Content.Trim()
                : entry.TemplateMemory!.FieldId + "\u001f" + entry.Content.Trim(), StringComparer.OrdinalIgnoreCase)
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
