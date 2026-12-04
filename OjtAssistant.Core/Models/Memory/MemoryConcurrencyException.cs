namespace OjtAssistant.Core.Models.Memory;

/// <summary>
/// メモリの同時更新競合
/// </summary>
public sealed class MemoryConcurrencyException
    : Exception
{
    public long ExpectedVersion { get; }

    public long ActualVersion { get; }

    public MemoryConcurrencyException(
        long expectedVersion,
        long actualVersion)
        : base(
            "メモリが他の処理によって更新されています。")
    {
        ExpectedVersion = expectedVersion;

        ActualVersion = actualVersion;
    }
}
