using System.Text;

namespace OjtAssistant.Infrastructure.Storage.Memory;

/// <summary>
/// ファイルを安全に新規作成する
/// </summary>
internal static class AtomicFileWriter
{
    public static Task WriteNewAsync(
        string destination,
        string content,
        CancellationToken cancellationToken = default) =>
        WriteAsync(destination, (stream, token) => stream.WriteAsync(
            Encoding.UTF8.GetBytes(content).AsMemory(), token).AsTask(), overwrite: false, cancellationToken);

    public static async Task WriteAsync(string destination,
        Func<Stream, CancellationToken, Task> write, bool overwrite, CancellationToken cancellationToken)
    {
        var directory =
            Path.GetDirectoryName(destination)
            ?? throw new ArgumentException(
                "保存先が正しくありません。",
                nameof(destination));

        Directory.CreateDirectory(directory);

        var temporaryPath = Path.Combine(
            directory,
            $".{Guid.NewGuid():N}.tmp");

        try
        {
            await using (var stream = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 8192,
                useAsync: true))
            {
                await write(stream, cancellationToken);

                await stream.FlushAsync(
                    cancellationToken);

                stream.Flush(flushToDisk: true);
            }

            cancellationToken
                .ThrowIfCancellationRequested();

            File.Move(
                temporaryPath,
                destination,
                overwrite);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }
}
