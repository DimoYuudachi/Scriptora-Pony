using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.Templates;
using OjtAssistant.Core.Models.AI;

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
            new TemplateDefinitionValidator();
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
            _promptBuilder.Build(request, context, compactText: true);

        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            return await AnalyzeRequestAsync(aiRequest).ConfigureAwait(false);
        }
        catch (TemplateAnalysisException error) when (request.StructureOnlyReferences && error.EvidenceInvalid)
        {
            return await AnalyzeRequestAsync(new AiRequest
            {
                RequireJson = aiRequest.RequireJson, MaxOutputTokens = aiRequest.MaxOutputTokens,
                Temperature = aiRequest.Temperature,
                Messages =
                [
                    .. aiRequest.Messages,
                    new(AiRole.User, "前回の構造根拠を確認できませんでした。存在する座標、シート名、図形IDだけを用いて、定義全体を返してください。")
                ]
            }).ConfigureAwait(false);
        }

        async Task<TemplateDefinition> AnalyzeRequestAsync(AiRequest payload)
        {
            var response = await _aiProvider.GenerateAsync(payload, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            var definition = _parser.Parse(response.Content);
            _validator.Validate(definition, request);
            return definition;
        }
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
            options.MaxOutputTokens, 1);
    }
}
