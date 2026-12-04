using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.AI;

namespace OjtAssistant.Tests.Templates;

/// <summary>
/// テンプレート分析テスト用AIプロバイダー
/// </summary>
internal sealed class StubAiProvider : IAiProvider
{
    private readonly string _response;

    public int CallCount { get; private set; }

    public AiRequest? LastRequest { get; private set; }

    public StubAiProvider(string response)
    {
        _response = response;
    }

    public Task<AiResponse> GenerateAsync(
        AiRequest request,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        CallCount++;

        LastRequest = request;

        return Task.FromResult(
            new AiResponse
            {
                Content = _response,

                ModelName = "stub-model"
            });
    }
}
