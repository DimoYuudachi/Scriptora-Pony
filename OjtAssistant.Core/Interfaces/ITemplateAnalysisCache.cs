using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Templates;

namespace OjtAssistant.Core.Interfaces;

/// <summary>
/// テンプレート分析結果の永続化
/// </summary>
public interface ITemplateAnalysisCache
{
    Task<TemplateDefinition?> LoadAsync(
        MemoryScope scope, string key,
        CancellationToken cancellationToken = default);

    Task SaveAsync(
        MemoryScope scope, string key, TemplateDefinition definition,
        CancellationToken cancellationToken = default);
}
