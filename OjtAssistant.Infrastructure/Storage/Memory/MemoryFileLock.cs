using System.Diagnostics;

namespace OjtAssistant.Infrastructure.Storage.Memory;

/// <summary>
/// プロセス間の排他制御
/// </summary>
internal static class MemoryFileLock
{
    public static async Task<FileStream> AcquireAsync(
        string lockPath,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        if (timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(timeout));
        }

        var directory =
            Path.GetDirectoryName(lockPath)
            ?? throw new ArgumentException(
                "ロックファイルのパスが正しくありません。");

        Directory.CreateDirectory(directory);

        var stopwatch = Stopwatch.StartNew();

        while (true)
        {
            cancellationToken
                .ThrowIfCancellationRequested();

            try
            {
                return new FileStream(
                    lockPath,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None);
            }
            catch (IOException exception) when ((exception.HResult & 0xffff) is 32 or 33 or 11)
            {
                if (stopwatch.Elapsed >= timeout)
                {
                    throw new TimeoutException(
                        "メモリのロックを取得できませんでした。",
                        exception);
                }

                await Task.Delay(
                    50, cancellationToken);
            }
        }
    }
}
