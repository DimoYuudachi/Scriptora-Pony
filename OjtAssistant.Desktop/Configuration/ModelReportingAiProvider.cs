using System.Diagnostics;
using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.AI;

namespace OjtAssistant.Desktop.Configuration;

/// <summary>Records only model names returned by successful server responses.</summary>
internal sealed class ModelReportingAiProvider(IAiProvider inner, AiSettings settings,
    AiConnectionMethod method, long version) : IAiProvider
{
    public async Task<AiResponse> GenerateAsync(AiRequest request, CancellationToken cancellationToken = default)
    {
        var start = Stopwatch.GetTimestamp();
        AiMetrics.Requests.Add(1);
        try
        {
            var response = await inner.GenerateAsync(request, cancellationToken);
            if (response.InputTokens is >= 0) AiMetrics.InputTokens.Add(response.InputTokens.Value);
            if (response.OutputTokens is >= 0) AiMetrics.OutputTokens.Add(response.OutputTokens.Value);
            cancellationToken.ThrowIfCancellationRequested();
            settings.RecordResponseModel(method, version, response.ModelName);
            return response;
        }
        finally
        {
            AiMetrics.Duration.Record(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }
    }
}
