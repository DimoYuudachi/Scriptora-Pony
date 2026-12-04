using System.Text;

namespace OjtAssistant.Infrastructure.Storage.Memory;

/// <summary>
/// ファイルを安全に新規作成する
/// </summary>
internal static class AtomicFileWriter
{
    public static async Task WriteNewAsync(
        string destination,
        string content,
        CancellationToken cancellationToken = default)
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
            var bytes =
                Encoding.UTF8.GetBytes(content);

            await using (var stream = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 8192,
                useAsync: true))
            {
                await stream.WriteAsync(
                    bytes.AsMemory(),
                    cancellationToken);

                await stream.FlushAsync(
                    cancellationToken);

                stream.Flush(flushToDisk: true);
            }

            cancellationToken
                .ThrowIfCancellationRequested();

            // 既存のバージョンは上書きしない
            File.Move(
                temporaryPath,
                destination,
                overwrite: false);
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
