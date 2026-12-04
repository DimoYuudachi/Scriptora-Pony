using OjtAssistant.Core.Models.Memory;

namespace OjtAssistant.Core.Interfaces;

/// <summary>
/// 長期記憶の抽出インターフェース
/// </summary>
public interface IMemoryExtractor
{
    Task<MemoryExtractionResult> ExtractAsync(
        MemoryExtractionRequest request,
        CancellationToken cancellationToken = default);
}
