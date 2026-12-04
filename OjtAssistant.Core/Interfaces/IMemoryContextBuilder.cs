using OjtAssistant.Core.Models.Memory;

namespace OjtAssistant.Core.Interfaces;

/// <summary>
/// メモリコンテキスト構築インターフェース
/// </summary>
public interface IMemoryContextBuilder
{
    Task<MemoryContext> BuildAsync(
        MemoryContextRequest request,
        CancellationToken cancellationToken = default);
}
