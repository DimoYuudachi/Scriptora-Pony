using System.Net.Http.Headers;
using System.Net.Http.Json;
using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.AI;

namespace OjtAssistant.Infrastructure.AI;

/// <summary>
/// OpenAI互換APIを使用したAI通信処理
/// </summary>
public sealed class OpenAiCompatibleProvider
    : IAiProvider
{
    private readonly HttpClient _httpClient;

    private readonly AiProviderOptions _options;

    public OpenAiCompatibleProvider(
        HttpClient httpClient,
        AiProviderOptions options)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(options);

        ValidateOptions(options);

        _httpClient = httpClient;
        _options = options;
    }

    public async Task<AiResponse> GenerateAsync(
        AiRequest request,
        CancellationToken cancellationToken = default)
    {
        var payload = AiRequestMapper.Map(
            request, _options);

        using var httpRequest = new HttpRequestMessage(
            HttpMethod.Post,
            _options.Endpoint);

        httpRequest.Content = JsonContent.Create(payload);

        if (!string.IsNullOrWhiteSpace(_options.ApiKey))
        {
            httpRequest.Headers.Authorization =
                new AuthenticationHeaderValue(
                    "Bearer",
                    _options.ApiKey);
        }

        try
        {
            using var response =
                await _httpClient.SendAsync(
                    httpRequest,
                    cancellationToken)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                throw new AiProviderException(
                    $"AI通信に失敗しました。" +
                    $" HTTP {(int)response.StatusCode}",
                    response.StatusCode);
            }

            string json = await response.Content
                .ReadAsStringAsync(cancellationToken)
                .ConfigureAwait(false);

            return AiResponseMapper.Map(
                json,
                request.RequireJson);
        }
        catch (HttpRequestException ex)
        {
            throw new AiProviderException(
                "AIサーバーに接続できませんでした。",
                innerException: ex);
        }
        catch (OperationCanceledException ex)
            when (!cancellationToken.IsCancellationRequested)
        {
            throw new AiProviderException(
                "AI通信がタイムアウトしました。",
                innerException: ex);
        }
    }

    /// <summary>
    /// 接続設定を検証する
    /// </summary>
    private static void ValidateOptions(
        AiProviderOptions options)
    {
        ArgumentNullException.ThrowIfNull(options.Endpoint);

        ArgumentException.ThrowIfNullOrWhiteSpace(
            options.ModelName);

        if (!options.Endpoint.IsAbsoluteUri ||
            (options.Endpoint.Scheme != Uri.UriSchemeHttps &&
             options.Endpoint.Scheme != Uri.UriSchemeHttp))
        {
            throw new ArgumentException(
                "APIのURLが正しくありません。");
        }

        // ローカル環境以外ではHTTPSを必須とする
        if (options.Endpoint.Scheme == Uri.UriSchemeHttp &&
            !options.Endpoint.IsLoopback)
        {
            throw new ArgumentException(
                "外部APIへの接続にはHTTPSが必要です。");
        }

        if (options.MaxOutputTokensParameter
            is not ("max_tokens" or "max_completion_tokens"))
        {
            throw new ArgumentException(
                "トークン数の設定項目が正しくありません。");
        }
    }
}
