using OjtAssistant.Core.Models.History;

namespace OjtAssistant.Core.Interfaces;

/// <summary>
/// 過去事例を抽出するインターフェース
/// </summary>
public interface IHistoricalExampleExtractor
{
    IReadOnlyList<HistoricalExample> Extract(
        HistoricalExtractionRequest request,
        CancellationToken cancellationToken = default);
}
