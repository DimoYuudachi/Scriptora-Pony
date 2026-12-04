using OjtAssistant.Core.Models.History;

namespace OjtAssistant.Core.Interfaces;

/// <summary>
/// 過去事例の分析インターフェース
/// </summary>
public interface IHistoricalExampleAnalyzer
{
    HistoricalAnalysisResult Analyze(
        HistoricalAnalysisRequest request,
        CancellationToken cancellationToken = default);
}
