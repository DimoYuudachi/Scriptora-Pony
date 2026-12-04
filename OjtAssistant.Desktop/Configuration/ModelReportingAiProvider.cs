using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.AI;

namespace OjtAssistant.Desktop.Configuration;

/// <summary>Records only model names returned by successful server responses.</summary>
internal sealed class ModelReportingAiProvider(IAiProvider inner, AiSettings settings,
    AiConnectionMethod method, long version) : IAiProvider
{
    public async Task<AiResponse> GenerateAsync(AiRequest request, CancellationToken cancellationToken = default)
    {
        var response = await inner.GenerateAsync(request, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        settings.RecordResponseModel(method, version, response.ModelName);
        return response;
    }
}
