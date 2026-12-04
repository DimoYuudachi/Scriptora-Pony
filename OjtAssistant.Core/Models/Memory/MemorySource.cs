namespace OjtAssistant.Core.Models.Memory;

/// <summary>
/// メモリ情報の取得元
/// </summary>
public enum MemorySource
{
    UserInput,
    UserFeedback,
    Document,
    AiInference,
    Imported
}
