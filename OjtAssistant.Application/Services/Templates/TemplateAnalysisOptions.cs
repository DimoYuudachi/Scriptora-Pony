namespace OjtAssistant.Application.Services.Templates;

/// <summary>
/// テンプレート分析設定
/// </summary>
public sealed class TemplateAnalysisOptions
{
    public int MaxReferenceSheets { get; init; } = 3;

    public int MaxCellsPerSheet { get; init; } = 3000;

    public int MaxCellTextLength { get; init; } = 2000;

    public int MaxContextCharacters { get; init; } = 180_000;

    public int MaxInstructionCharacters { get; init; } = 4000;

    public int MaxResponseCharacters { get; init; } = 200_000;

    public int MaxFields { get; init; } = 500;

    public int MaxOutputTokens { get; init; } = 16_000;
}
