using OjtAssistant.Core.Models.Documents;

namespace OjtAssistant.Core.Models.Templates;

/// <summary>
/// テンプレート分析要求
/// </summary>
public sealed record TemplateAnalysisRequest
{
    public required SpreadsheetDocument Document
    {
        get;
        init;
    }

    public required string TargetSheetName
    {
        get;
        init;
    }

    public IReadOnlyList<string> ReferenceSheetNames
    {
        get;
        init;
    } = Array.Empty<string>();

    public string UserInstructions
    {
        get;
        init;
    } = "";

    public bool AllowAiProcessing
    {
        get;
        init;
    }

    public bool StructureOnlyReferences { get; init; }
}
