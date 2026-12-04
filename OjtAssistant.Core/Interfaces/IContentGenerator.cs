using OjtAssistant.Core.Models.Generation;

namespace OjtAssistant.Core.Interfaces;

/// <summary>
/// コンテンツ生成インターフェース
/// </summary>
public interface IContentGenerator
{
    Task<ContentGenerationResult> GenerateAsync(
        ContentGenerationRequest request,
        CancellationToken cancellationToken = default);
}
