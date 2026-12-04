using OjtAssistant.Core.Models.Templates;

namespace OjtAssistant.Core.Interfaces;

/// <summary>
/// テンプレート分析インターフェース
/// </summary>
public interface ITemplateAnalyzer
{
    Task<TemplateDefinition> AnalyzeAsync(
        TemplateAnalysisRequest request,
        CancellationToken cancellationToken = default);
}