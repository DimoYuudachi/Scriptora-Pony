using System.Net.Http;
using OjtAssistant.Infrastructure.AI;

namespace OjtAssistant.Desktop.Configuration;

/// <summary>Resume and rotate saved credentials. This service never opens an authorization browser.</summary>
public sealed class ChatGptSession(AiSettings settings, IHttpClientFactory clients)
{
    public async Task<ChatGptTokens?> TryResumeAsync(CancellationToken cancellationToken = default, bool forceRefresh = false,
        bool preserveInvalidSession = false)
    {
        using var lease = await settings.AcquireSessionLockAsync(cancellationToken);
        settings.ReloadSession();
        var tokens = settings.StoredChatGptTokens;
        if (tokens is null) return null;
        if (!forceRefresh && !tokens.IsExpired && tokens.ExpiresAt > DateTimeOffset.UtcNow.AddMinutes(1)) return tokens;
        if (string.IsNullOrWhiteSpace(tokens.RefreshToken)) return tokens.IsExpired ? null : tokens;
        using var client = clients.CreateClient();
        try
        {
            var renewed = await new ChatGptTokenClient(client).RefreshAsync(tokens, cancellationToken);
            // Persist a completed rotation even if cancellation arrives just after the HTTP response.
            settings.UpdateChatGptTokens(tokens, renewed);
            return renewed;
        }
        catch (ChatGptOAuthException ex) when (ex.RequiresSignIn && !preserveInvalidSession)
        {
            settings.SignOutChatGpt(); // Retains registration; no new dynamic client on the next sign-in.
            return null;
        }
    }

    public async Task<bool> SignOutAsync(CancellationToken cancellationToken = default)
    {
        using var lease = await settings.AcquireSessionLockAsync(cancellationToken);
        settings.ReloadSession();
        var tokens = settings.StoredChatGptTokens;
        var revoked = true;
        try
        {
            if (tokens is not null)
            {
                using var client = clients.CreateClient();
                client.Timeout = TimeSpan.FromSeconds(10);
                for (var attempt = 0; ; attempt++)
                {
                    try { await new ChatGptTokenClient(client).RevokeAsync(tokens, cancellationToken); break; }
                    catch (HttpRequestException ex) when (attempt == 0 && (ex.StatusCode is null || (int)ex.StatusCode >= 500))
                    { await Task.Delay(250, cancellationToken); }
                }
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or System.IO.InvalidDataException)
        { revoked = false; }
        finally { settings.SignOutChatGpt(); }
        return revoked;
    }
}
