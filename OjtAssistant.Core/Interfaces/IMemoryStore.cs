using OjtAssistant.Core.Models.Memory;

namespace OjtAssistant.Core.Interfaces;

/// <summary>
/// メモリの永続化インターフェース
/// </summary>
public interface IMemoryStore
{
    /// <summary>
    /// 最新のメモリを読み込む
    /// </summary>
    Task<MemorySnapshot?> LoadAsync(
        MemoryScope scope,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// メモリを新しいバージョンとして保存する
    /// </summary>
    Task<MemorySnapshot> SaveAsync(
        MemorySnapshot snapshot,
        long expectedVersion,
        string changeSummary,
        CancellationToken cancellationToken = default);
}
