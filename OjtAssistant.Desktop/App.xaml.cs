using System.Windows;
using System.IO;
using Microsoft.Extensions.DependencyInjection;
using System.Net.Http;
using OjtAssistant.Desktop.Configuration;
using OjtAssistant.Desktop.Resources;

namespace OjtAssistant.Desktop;

/// <summary>
/// アプリケーションの起動と終了を管理する
/// </summary>
public partial class App : System.Windows.Application
{
    private ServiceProvider? _serviceProvider;
    private readonly CancellationTokenSource shutdown = new();

    protected override void OnStartup(
        StartupEventArgs e)
    {
        base.OnStartup(e);

        try
        {
            var services = new ServiceCollection();

            services.AddApplicationServices();

            _serviceProvider =
                services.BuildServiceProvider(
                    new ServiceProviderOptions
                    {
                        ValidateOnBuild = true,
                        ValidateScopes = true
                    });

            MainWindow = _serviceProvider
                .GetRequiredService<MainWindow>();

            MainWindow.Show();
            _ = ResumeChatGptAsync();
            _ = AppUpdates.DownloadAsync(shutdown.Token);
        }
        catch (Exception exception)
        {
            WriteStartupDiagnostic(exception);
            MessageBox.Show(
                UiError.Message(exception, "Error.Startup"),
                UiText.Get("Error.StartupTitle"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);

            Shutdown(-1);
        }
    }

    private static void WriteStartupDiagnostic(Exception exception)
    {
        try
        {
            var directory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "OjtAssistant");
            Directory.CreateDirectory(directory);

            var details = new System.Text.StringBuilder()
                .AppendLine(DateTimeOffset.Now.ToString("O"));
            for (Exception? cause = exception; cause is not null; cause = cause.InnerException)
            {
                details.AppendLine(cause.GetType().FullName)
                    .AppendLine(cause.StackTrace);
            }

            File.WriteAllText(Path.Combine(directory, "startup-error.log"), details.ToString());
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private async Task ResumeChatGptAsync()
    {
        var services = _serviceProvider;
        if (services is null) return;
        var settings = services.GetRequiredService<AiSettings>();
        if (!settings.UseChatGpt) return;
        try { await services.GetRequiredService<ChatGptSession>().TryResumeAsync(); }
        catch (HttpRequestException) { } // Transient failures preserve saved credentials; generation can retry.
        catch (TaskCanceledException) { }
        catch (Exception exception)
        {
            if (MainWindow?.DataContext is ViewModels.MainWindowViewModel model)
                model.GenerationMessage = UiError.Message(exception, "Error.ConnectionRestore");
        }
        finally
        {
            if (MainWindow?.DataContext is ViewModels.MainWindowViewModel model) model.RefreshConnection();
        }
    }

    protected override void OnExit(
        ExitEventArgs e)
    {
        shutdown.Cancel();
        shutdown.Dispose();
        _serviceProvider?.Dispose();

        base.OnExit(e);
    }
}
