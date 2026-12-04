using OjtAssistant.Core.Models.AI;

namespace OjtAssistant.Core.Interfaces;

/// <summary>
/// AIモデルとの通信インターフェース
/// </summary>
public interface IAiProvider
{
    Task<AiResponse> GenerateAsync(
        AiRequest request,
        CancellationToken cancellationToken = default);
}
