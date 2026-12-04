using Velopack;
using Velopack.Sources;

namespace OjtAssistant.Desktop.Configuration;

internal static class AppUpdates
{
    private const string ReleaseRepository =
        "https://github.com/DimoYuudachi/Scriptora-Pony-Releases";

    public static async Task DownloadAsync(CancellationToken cancellationToken)
    {
        try
        {
            var manager = new UpdateManager(
                new GithubSource(ReleaseRepository, accessToken: null, prerelease: true));
            if (!manager.IsInstalled || manager.IsPortable || manager.UpdatePendingRestart is not null)
                return;

            var update = await manager.CheckForUpdatesAsync().WaitAsync(cancellationToken);
            if (update is not null)
                await manager.DownloadUpdatesAsync(update, cancelToken: cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception)
        {
            System.Diagnostics.Trace.TraceWarning("Update check failed ({0}).", exception.GetType().Name);
        }
    }
}
