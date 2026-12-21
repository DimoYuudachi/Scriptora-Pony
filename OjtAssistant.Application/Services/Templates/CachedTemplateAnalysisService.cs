using System.Security.Cryptography;
using System.Text.Json;
using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.AI;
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
        _validator = new TemplateDefinitionValidator();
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
        return await AnalyzeCoreAsync(scope, request, force, isBatch: false, cancellationToken);
    }

    private async Task<(TemplateDefinition Definition, bool IsRestored)> AnalyzeCoreAsync(MemoryScope scope,
        TemplateAnalysisRequest request, bool force, bool isBatch, CancellationToken cancellationToken)
    {
        string? key = null;
        try
        {
            key = BuildKey(request);
            return await AnalyzeSingleAsync(scope, request, key, force, isBatch, cancellationToken);
        }
        catch (Exception error) when (error is TemplateAnalysisException { CapacityExceeded: true } or AiCapacityException ||
            error.InnerException is AiCapacityException)
        {
            if (TemplateStructureBatches.Split(request) is not { } split) throw;
            var first = await AnalyzeCoreAsync(scope, split.First, force, isBatch: true, cancellationToken);
            var second = await AnalyzeCoreAsync(scope, split.Second, force, isBatch: true, cancellationToken);
            var merged = TemplateStructureBatches.Merge(request, first.Definition, second.Definition);
            _validator.Validate(merged, request);
            if (key is not null) await _cache.SaveAsync(scope, key, merged, cancellationToken);
            return (merged, first.IsRestored && second.IsRestored);
        }
    }

    private string BuildKey(TemplateAnalysisRequest request)
    {
        // 実際の分析入力をキーにする。ファイル名や無関係なシートには依存しない。
        var context = _contextBuilder.Build(request);
        var prompt = _promptBuilder.Build(request, context);
        return Convert.ToHexString(SHA256.HashData(
            JsonSerializer.SerializeToUtf8Bytes(new { Version = 2, Prompt = prompt })))
            .ToLowerInvariant();
    }

    private async Task<(TemplateDefinition Definition, bool IsRestored)> AnalyzeSingleAsync(MemoryScope scope,
        TemplateAnalysisRequest request, string key, bool force, bool isBatch, CancellationToken cancellationToken)
    {
        if (!force)
        {
            var saved = await _cache.LoadAsync(scope, key, cancellationToken);
            if (saved is not null)
            {
                try
                {
                    _validator.Validate(saved, request);
                    if (isBatch || saved.GetAllFields().Any())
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
        if (isBatch || definition.GetAllFields().Any())
            await _cache.SaveAsync(scope, key, definition, cancellationToken);

        return (definition, false);
    }
}
