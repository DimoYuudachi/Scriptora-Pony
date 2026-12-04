namespace OjtAssistant.Core.Models.AI;

/// <summary>
/// AIに送信するメッセージ
/// </summary>
public sealed record AiMessage(
    AiRole Role,
    string Content);
