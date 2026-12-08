using System.Security.Cryptography;
using System.Text.Json;
using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Templates;

namespace OjtAssistant.Application.Services.Templates;

/// <summary>
/// 同一の分析要求に対する結果を復元し、AI呼び出しを削減する
/// </summary>
public sealed class CachedTemplateAnalysisService
{
    private readonly ITemplateAnalysisCache _cache;
    private readonly Func<ITemplateAnalyzer> _createAnalyzer;
    private readonly SpreadsheetContextBuilder _contextBuilder;
    private readonly TemplateAnalysisPromptBuilder _promptBuilder;
    private readonly TemplateDefinitionValidator _validator;

    public CachedTemplateAnalysisService(
        ITemplateAnalysisCache cache,
        Func<ITemplateAnalyzer> createAnalyzer)
    {
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _createAnalyzer = createAnalyzer ?? throw new ArgumentNullException(nameof(createAnalyzer));
        var options = new TemplateAnalysisOptions();
        _contextBuilder = new SpreadsheetContextBuilder(options);
        _promptBuilder = new TemplateAnalysisPromptBuilder(options);
        _validator = new TemplateDefinitionValidator(options);
    }

    public async Task<(TemplateDefinition Definition, bool IsRestored)> AnalyzeAsync(
        MemoryScope scope,
        TemplateAnalysisRequest request,
        bool force = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        if (!request.AllowAiProcessing)
            throw new TemplateAnalysisException("AIによるデータ処理が許可されていません。");

        // 実際の分析入力をキーにする。ファイル名や無関係なシートには依存しない。
        var context = _contextBuilder.Build(request);
        var prompt = _promptBuilder.Build(request, context);
        var key = Convert.ToHexString(SHA256.HashData(
            JsonSerializer.SerializeToUtf8Bytes(new { Version = 1, Prompt = prompt })))
            .ToLowerInvariant();

        if (!force)
        {
            var saved = await _cache.LoadAsync(scope, key, cancellationToken);
            if (saved is not null)
            {
                try
                {
                    _validator.Validate(saved, request);
                    if (saved.GetAllFields().Any())
                        return (saved, true);
                }
                catch (TemplateAnalysisException)
                {
                    // 現在のシートに適合しない定義は使用しない。
                }
            }
        }

        // キャッシュがない場合に限ってAIサービスを生成する。
        var definition = await _createAnalyzer().AnalyzeAsync(request, cancellationToken);
        _validator.Validate(definition, request);
        cancellationToken.ThrowIfCancellationRequested();
        if (definition.GetAllFields().Any())
            await _cache.SaveAsync(scope, key, definition, cancellationToken);

        return (definition, false);
    }
}
