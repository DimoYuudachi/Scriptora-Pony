using System.Diagnostics;
using System.IO;

namespace OjtAssistant.Desktop.Resources;

internal static class MemoryDiagnostics
{
    internal static void RecordExportFailure(Exception exception, bool chatGpt)
    {
        var diagnostics = new List<string>();
        for (Exception? error = exception; error is not null; error = error.InnerException)
        {
            var frame = new StackTrace(error).GetFrames()
                .Select(item => item.GetMethod())
                .FirstOrDefault(method => method?.DeclaringType?.Assembly.GetName().Name?
                    .StartsWith("OjtAssistant.", StringComparison.Ordinal) == true);
            var httpStatus = error is System.Net.Http.HttpRequestException { StatusCode: { } status }
                ? $" http={(int)status}" : "";
            diagnostics.Add($"{error.GetType().Name} hresult=0x{error.HResult:X8}{httpStatus} at={frame?.DeclaringType?.Name}.{frame?.Name}");
        }
        try
        {
            var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OjtAssistant");
            Directory.CreateDirectory(directory);
            File.AppendAllText(Path.Combine(directory, "memory-error.log"),
                $"{DateTimeOffset.UtcNow:O} stage=LearnExport provider={(chatGpt ? "ChatGPT" : "API")} exceptions={string.Join(" > ", diagnostics)}{Environment.NewLine}");
        }
        catch (Exception logError) when (logError is IOException or UnauthorizedAccessException)
        {
            Trace.TraceError("Memory diagnostic write failed ({0}).", logError.GetType().Name);
        }
    }
}
