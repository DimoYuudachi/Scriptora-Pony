using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.ClientModel;
using OjtAssistant.Application.Services.Generation;
using OjtAssistant.Infrastructure.AI;

namespace OjtAssistant.Desktop.Resources;

/// <summary>Keeps technical exception details out of UI copy without changing the underlying failure.</summary>
internal static class UiError
{
    public static string Message(Exception exception, string fallbackKey, bool? chatGpt = null)
    {
        System.Diagnostics.Trace.TraceError("{0}: {1}\n{2}", fallbackKey, exception.GetType().FullName, exception.StackTrace);
        if (exception is AiProviderException { UsageLimitCode: not null }) return UiText.Get("Error.AiLimit");
        var status = exception switch {
            AiProviderException provider => provider.StatusCode,
            HttpRequestException request => request.StatusCode,
            ClientResultException result => (HttpStatusCode?)result.Status,
            _ => null
        };
        var key = status switch {
            HttpStatusCode.Unauthorized => chatGpt switch {
                true => "Error.LoginExpired", false => "Error.ApiCredentials", _ => "Error.ConnectionRestore"
            },
            HttpStatusCode.BadRequest => "Error.AiRequest",
            HttpStatusCode.Forbidden => "Error.AiUnavailable",
            HttpStatusCode.TooManyRequests => "Error.AiLimit",
            HttpStatusCode.RequestTimeout or HttpStatusCode.GatewayTimeout => "Error.Timeout",
            _ when (int?)status >= 500 => "Error.AiBusy",
            _ => null
        };
        if (key is not null) return UiText.Get(key);

        // Only report-specific validation is suitable for direct display. Other validation errors use the operation's wording.
        if (exception.TargetSite?.DeclaringType == typeof(WeeklyReportLearner)) return exception.Message;
        if (exception is FileNotFoundException or DirectoryNotFoundException) return UiText.Get("Error.FileMissing");
        if (exception is IOException io && (io.HResult & 0xffff) is 32 or 33) return UiText.Get("Error.FileInUse");
        if (exception is OperationCanceledException || exception.InnerException is OperationCanceledException)
            return UiText.Get("Error.Timeout");
        if (exception is HttpRequestException || exception.InnerException is HttpRequestException)
            return UiText.Get("Error.Network");
        if (fallbackKey == "Memory.SaveFailedDetails" && exception is InvalidDataException)
            return UiText.Get("Memory.InvalidData");
        if (exception is JsonException || exception is AiProviderException)
            return UiText.Get("Error.AiResponse");
        if (exception is UnauthorizedAccessException && fallbackKey is "Error.FileRead" or "Error.FileExport" or "Error.SettingsSave")
            return UiText.Get("Error.FileAccess");
        if (exception is UnauthorizedAccessException && chatGpt == true) return UiText.Get("Error.LoginExpired");
        return UiText.Get(fallbackKey);
    }
}
