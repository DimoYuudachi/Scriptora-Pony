namespace OjtAssistant.Application.Services.Templates;

/// <summary>
/// テンプレート分析処理に関する例外
/// </summary>
public sealed class TemplateAnalysisException : Exception
{
    internal bool CapacityExceeded { get; init; }
    internal bool EvidenceInvalid { get; init; }

    public TemplateAnalysisException(string message)
        : base(message)
    {
    }

    public TemplateAnalysisException(
        string message,
        Exception innerException)
        : base(message, innerException)
    {
    }
}
