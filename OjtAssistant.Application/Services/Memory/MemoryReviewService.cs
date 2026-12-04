using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.Memory;

namespace OjtAssistant.Application.Services.Memory;

/// <summary>
/// 長期記憶の確認サービス
/// </summary>
public sealed class MemoryReviewService
{
    private readonly IMemoryStore _store;

    public MemoryReviewService(IMemoryStore store)
    {
        _store = store
            ?? throw new ArgumentNullException(nameof(store));
    }

    /// <summary>
    /// 記憶候補を承認または却下する
    /// </summary>
    public async Task<MemorySnapshot> ReviewAsync(
        MemoryScope scope,
        Guid memoryId,
        bool approved,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        cancellationToken.ThrowIfCancellationRequested();

        var snapshot = await _store.LoadAsync(
            scope,
            cancellationToken)
            ?? throw new KeyNotFoundException(
                "メモリが存在しません。");

        if (snapshot.Scope != scope)
        {
            throw new UnauthorizedAccessException(
                "メモリの所属範囲が一致しません。");
        }

        var entry = snapshot.Entries
            .SingleOrDefault(item => item.Id == memoryId)
            ?? throw new KeyNotFoundException(
                "対象の記憶が存在しません。");

        if (entry.Scope != scope)
        {
            throw new UnauthorizedAccessException(
                "記憶の所属範囲が一致しません。");
        }

        if (entry.Status != MemoryStatus.PendingReview)
        {
            throw new InvalidOperationException(
                "確認待ちの記憶ではありません。");
        }

        var reviewed = entry with
        {
            Status = approved
                ? MemoryStatus.Confirmed
                : MemoryStatus.Rejected,

            UpdatedAt = DateTimeOffset.UtcNow,

            Revision = checked(entry.Revision + 1)
        };

        var updated = snapshot with
        {
            Entries = snapshot.Entries
                .Select(item => item.Id == memoryId
                    ? reviewed
                    : item)
                .ToArray()
        };

        return await _store.SaveAsync(
            updated,
            snapshot.Version,
            approved ? "記憶を承認" : "記憶を却下",
            cancellationToken);
    }
}
