using OjtAssistant.Core.Models.Memory;

namespace OjtAssistant.Core.Interfaces;

/// <summary>
/// メモリの履歴管理インターフェース
/// </summary>
public interface IMemoryVersionStore
{
    /// <summary>
    /// 保存済みバージョンの一覧を取得する
    /// </summary>
    Task<IReadOnlyList<MemoryVersionInfo>>
        GetVersionsAsync(
            MemoryScope scope,
            CancellationToken cancellationToken = default);

    /// <summary>
    /// 指定バージョンのメモリを読み込む
    /// </summary>
    Task<MemorySnapshot?> LoadVersionAsync(
        MemoryScope scope,
        long version,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 過去のバージョンを新しいバージョンとして復元する
    /// </summary>
    Task<MemorySnapshot> RestoreAsync(
        MemoryScope scope,
        long sourceVersion,
        long expectedCurrentVersion,
        CancellationToken cancellationToken = default);
}
