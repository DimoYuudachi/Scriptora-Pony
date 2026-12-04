using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.Templates;

namespace OjtAssistant.Application.Services.Templates;

/// <summary>
/// AIを使用したテンプレート分析サービス
/// </summary>
public sealed class AiTemplateAnalyzer
    : ITemplateAnalyzer
{
    private readonly IAiProvider _aiProvider;

    private readonly SpreadsheetContextBuilder
        _contextBuilder;

    private readonly TemplateAnalysisPromptBuilder
        _promptBuilder;

    private readonly TemplateDefinitionParser
        _parser;

    private readonly TemplateDefinitionValidator
        _validator;

    public AiTemplateAnalyzer(
        IAiProvider aiProvider,
        TemplateAnalysisOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(aiProvider);

        var settings =
            options ?? new TemplateAnalysisOptions();

        ValidateOptions(settings);

        _aiProvider = aiProvider;

        _contextBuilder =
            new SpreadsheetContextBuilder(settings);

        _promptBuilder =
            new TemplateAnalysisPromptBuilder(settings);

        _parser =
            new TemplateDefinitionParser(settings);

        _validator =
            new TemplateDefinitionValidator(settings);
    }

    public async Task<TemplateDefinition> AnalyzeAsync(
        TemplateAnalysisRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        cancellationToken.ThrowIfCancellationRequested();

        // AI処理の許可を確認する
        if (!request.AllowAiProcessing)
        {
            throw new TemplateAnalysisException(
                "AIによるデータ処理が許可されていません。");
        }

        // 分析対象データを生成する
        string context =
            _contextBuilder.Build(request);

        // AIへの分析要求を生成する
        var aiRequest =
            _promptBuilder.Build(request, context);

        cancellationToken.ThrowIfCancellationRequested();

        // AIによるテンプレート分析を実行する
        var response = await _aiProvider.GenerateAsync(
                aiRequest,
                cancellationToken)
            .ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();

        // 分析結果をテンプレート定義に変換する
        var definition =
            _parser.Parse(response.Content);

        // テンプレート定義の妥当性を検証する
        _validator.Validate(definition, request);

        return definition;
    }

    /// <summary>
    /// 分析設定を検証する
    /// </summary>
    private static void ValidateOptions(
        TemplateAnalysisOptions options)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(
            options.MaxReferenceSheets);

        ArgumentOutOfRangeException.ThrowIfLessThan(
            options.MaxCellsPerSheet, 1);

        ArgumentOutOfRangeException.ThrowIfLessThan(
            options.MaxCellTextLength, 1);

        ArgumentOutOfRangeException.ThrowIfLessThan(
            options.MaxContextCharacters, 1);

        ArgumentOutOfRangeException.ThrowIfLessThan(
            options.MaxInstructionCharacters, 1);

        ArgumentOutOfRangeException.ThrowIfLessThan(
            options.MaxResponseCharacters, 1);

        ArgumentOutOfRangeException.ThrowIfLessThan(
            options.MaxFields, 1);

        ArgumentOutOfRangeException.ThrowIfLessThan(
            options.MaxOutputTokens, 1);
    }
}