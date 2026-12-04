using OjtAssistant.Core.Models.Memory;

namespace OjtAssistant.Core.Interfaces;

/// <summary>
/// 関連メモリの取得インターフェース
/// </summary>
public interface IMemoryRetriever
{
    Task<IReadOnlyList<MemoryEntry>> RetrieveAsync(
        MemoryContextRequest request,
        CancellationToken cancellationToken = default);
}
