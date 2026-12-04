using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.Memory;

namespace OjtAssistant.Tests.Memory;

/// <summary>
/// テスト用メモリストレージ
/// </summary>
internal sealed class StubMemoryStore : IMemoryStore
{
    private readonly Dictionary<
        MemoryScope, MemorySnapshot> _snapshots = new();

    public List<MemoryScope> RequestedScopes { get; }
        = new();

    public void Add(MemorySnapshot snapshot)
    {
        _snapshots[snapshot.Scope] = snapshot;
    }

    public Task<MemorySnapshot?> LoadAsync(
        MemoryScope scope,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        RequestedScopes.Add(scope);

        _snapshots.TryGetValue(
            scope, out var snapshot);

        return Task.FromResult<MemorySnapshot?>(
            snapshot);
    }

    public Task<MemorySnapshot> SaveAsync(
        MemorySnapshot snapshot,
        long expectedVersion,
        string changeSummary,
        CancellationToken cancellationToken = default)
    {
        throw new NotSupportedException(
            "読み込み専用のテストストレージです。");
    }
}
