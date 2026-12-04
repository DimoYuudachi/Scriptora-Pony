namespace OjtAssistant.Infrastructure.Storage.Memory;

/// <summary>
/// メモリストレージの設定
/// </summary>
public sealed class MemoryStorageOptions
{
    public string RootDirectory { get; init; } =
        Path.Combine(
            Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData),
            "OjtAssistant",
            "Memory");

    public TimeSpan LockTimeout { get; init; } =
        TimeSpan.FromSeconds(10);
}
