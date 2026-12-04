using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.AI;
using OjtAssistant.Infrastructure.AI;
using System.ClientModel;

namespace OjtAssistant.Desktop.Configuration;

internal sealed class RefreshingChatGptProvider(ChatGptSession session, AiSettings settings) : IAiProvider
{
    public async Task<AiResponse> GenerateAsync(AiRequest request, CancellationToken cancellationToken = default)
    {
        var tokens = await session.TryResumeAsync(cancellationToken)
            ?? throw new UnauthorizedAccessException("ChatGPTにログインしてください。");
        try { return await new ChatGptProvider(tokens, settings.GetChatGptModel()).GenerateAsync(request, cancellationToken); }
        catch (ClientResultException exception) when (exception.Status == 401)
        {
            // One silent recovery attempt. Never register another client or switch billing paths.
            tokens = await session.TryResumeAsync(cancellationToken, forceRefresh: true)
                ?? throw new UnauthorizedAccessException("ChatGPTにログインしてください。");
            return await new ChatGptProvider(tokens, settings.GetChatGptModel()).GenerateAsync(request, cancellationToken);
        }
    }
}
