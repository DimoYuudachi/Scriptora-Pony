namespace OjtAssistant.Core.Validation;

/// <summary>
/// メモリ情報の検証例外
/// </summary>
public sealed class MemoryValidationException
    : Exception
{
    public MemoryValidationException(string message)
        : base(message)
    {
    }
}
