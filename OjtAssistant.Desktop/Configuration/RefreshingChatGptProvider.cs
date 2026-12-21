using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.AI;
using OjtAssistant.Infrastructure.AI;
using System.ClientModel;

namespace OjtAssistant.Desktop.Configuration;

internal sealed class RefreshingChatGptProvider(ChatGptSession session, AiSettings settings,
    Func<ChatGptTokens, string, IAiProvider>? createProvider = null) : IAiProvider
{
    private IAiProvider Create(ChatGptTokens tokens) =>
        createProvider?.Invoke(tokens, settings.GetChatGptModel()) ?? new ChatGptProvider(tokens, settings.GetChatGptModel());

    public async Task<AiResponse> GenerateAsync(AiRequest request, CancellationToken cancellationToken = default)
    {
        var tokens = await session.TryResumeAsync(cancellationToken)
            ?? throw new UnauthorizedAccessException("ChatGPTにログインしてください。");
        try { return await Create(tokens).GenerateAsync(request, cancellationToken); }
        catch (ClientResultException exception) when (exception.Status == 401)
        {
            // One silent recovery attempt. Never register another client or switch billing paths.
            tokens = await session.TryResumeAsync(cancellationToken, forceRefresh: true)
                ?? throw new UnauthorizedAccessException("ChatGPTにログインしてください。");
            return await Create(tokens).GenerateAsync(request, cancellationToken);
        }
    }
}
