using System.Diagnostics;
using System.Net;
using System.Text;

namespace OjtAssistant.Infrastructure.AI;

/// <summary>
/// ブラウザを使用したChatGPTへのログイン
/// </summary>
public sealed class ChatGptSignInService
{
    private const string RedirectUri =
        "http://127.0.0.1:1455/auth/callback";

    private readonly ChatGptHostIdentity _hostIdentity;
    private readonly ChatGptTokenClient _tokenClient;

    public ChatGptSignInService(
        ChatGptHostIdentity hostIdentity,
        ChatGptTokenClient tokenClient)
    {
        _hostIdentity = hostIdentity
            ?? throw new ArgumentNullException(nameof(hostIdentity));

        _tokenClient = tokenClient
            ?? throw new ArgumentNullException(nameof(tokenClient));
    }

    /// <summary>
    /// ChatGPTにログインしてトークンを取得する
    /// </summary>
    public async Task<ChatGptTokens> SignInAsync(
        CancellationToken cancellationToken = default,
        ChatGptRegistration? registration = null,
        string? idTokenHint = null)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var authorization = new ChatGptAuthorization();
        var hostId = _hostIdentity.GetOrCreate();

        using var timeout =
            CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken);

        timeout.CancelAfter(TimeSpan.FromMinutes(5));

        using var listener = new HttpListener();

        listener.Prefixes.Add(
            "http://127.0.0.1:1455/");

        listener.Start();

        var authorizationUri =
            authorization.CreateAuthorizationUri(
                hostId,
                RedirectUri, registration?.ClientId, idTokenHint, registration?.Email);

        using var browser = Process.Start(
            new ProcessStartInfo
            {
                FileName = authorizationUri.AbsoluteUri,
                UseShellExecute = true
            });

        while (true)
        {
            var context = await listener
                .GetContextAsync()
                .WaitAsync(timeout.Token);

            if (context.Request.HttpMethod != "GET" ||
                context.Request.Url?.AbsolutePath !=
                    "/auth/callback")
            {
                context.Response.StatusCode = 404;
                context.Response.Close();

                continue;
            }

            var query = context.Request.QueryString;

            if (!string.Equals(
                    query["state"],
                    authorization.State,
                    StringComparison.Ordinal))
            {
                await RespondAsync(
                    context,
                    400,
                    "ログイン情報を確認できませんでした。アプリからログインし直してください。");

                continue;
            }

            if (!string.IsNullOrWhiteSpace(query["error"]))
            {
                await RespondAsync(
                    context,
                    400,
                    "ログインがキャンセルされました。");

                throw new UnauthorizedAccessException(
                    "ChatGPTへのログインが許可されませんでした。");
            }

            var code = query["code"];
            string clientId;
            try { clientId = ChatGptAuthorization.ResolveClientId(registration?.ClientId, query["client_id"]); }
            catch (InvalidDataException)
            {
                await RespondAsync(context, 400, "ログイン情報が一致しません。アプリからログインし直してください。");
                throw;
            }

            if (string.IsNullOrWhiteSpace(code) ||
                string.IsNullOrWhiteSpace(clientId) ||
                clientId == "dynamic_agent_client")
            {
                await RespondAsync(
                    context,
                    400,
                    "ログイン情報を取得できませんでした。アプリからログインし直してください。");

                throw new InvalidDataException(
                    "認証情報が不足しています。");
            }

            try
            {
                var tokens = await _tokenClient.ExchangeAsync(
                    clientId,
                    code,
                    RedirectUri,
                    authorization,
                    timeout.Token);

                if (registration is not null && !string.Equals(tokens.Subject, registration.Subject, StringComparison.Ordinal))
                    throw new UnauthorizedAccessException("保存済みのChatGPTアカウントと一致しません。");

                await RespondAsync(
                    context,
                    200,
                    "ログインに成功しました。" +
                    $"{ChatGptApplication.ProductName}に戻ってください。");

                return tokens;
            }
            catch
            {
                await RespondAsync(
                    context,
                    400,
                    "ログインできませんでした。アプリからもう一度お試しください。");

                throw;
            }
        }
    }

    internal static string BuildResultPage(bool success, string message)
    {
        var title = success ? "ログインが完了しました" : "ログインを完了できませんでした";
        var symbol = success ? "✓" : "!";
        var color = success ? "#16a34a" : "#dc2626";
        var detail = success ? "このタブを閉じて、アプリに戻ってください。" : WebUtility.HtmlEncode(message);
        var product = WebUtility.HtmlEncode(ChatGptApplication.ProductName);
        return $$"""
            <!doctype html>
            <html lang="ja">
            <head>
              <meta charset="utf-8">
              <meta name="viewport" content="width=device-width, initial-scale=1">
              <title>{{title}} - {{product}}</title>
              <style>
                * { box-sizing: border-box; }
                body { margin: 0; min-height: 100vh; display: grid; place-items: center;
                       padding: 24px; background: #f7f8fa; color: #1e293b;
                       font-family: "Yu Gothic UI", "Meiryo", sans-serif; }
                main { width: 100%; max-width: 440px; padding: 36px 28px;
                       border: 1px solid #d8dfea; border-radius: 14px; background: white; text-align: center; }
                .mark { width: 44px; height: 44px; margin: 0 auto 20px; display: grid; place-items: center;
                        border-radius: 50%; color: {{color}}; background: #f1f5f9; font-size: 26px; }
                h1 { margin: 0 0 14px; font-size: 20px; font-weight: 600; }
                p { margin: 0; font-size: 14px; line-height: 1.8; }
                footer { margin-top: 24px; color: #64748b; font-size: 13px; }
              </style>
            </head>
            <body>
              <main>
                <div class="mark" aria-hidden="true">{{symbol}}</div>
                <h1>{{title}}</h1>
                <p>{{detail}}</p>
                <footer>{{product}}</footer>
              </main>
              <script>
                // Replace the authorization query in the current history entry without navigating.
                history.replaceState(null, "", "/auth/complete");
              </script>
            </body>
            </html>
            """;
    }

    private static async Task RespondAsync(
        HttpListenerContext context,
        int statusCode,
        string message)
    {
        var success = statusCode is >= 200 and < 300;
        var bytes = Encoding.UTF8.GetBytes(BuildResultPage(success, message));

        context.Response.StatusCode = statusCode;
        context.Response.ContentType =
            "text/html; charset=utf-8";
        context.Response.Headers["Cache-Control"] = "no-store";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
        context.Response.Headers["Content-Security-Policy"] =
            "default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'";

        context.Response.ContentLength64 =
            bytes.Length;

        try
        {
            await context.Response.OutputStream
                .WriteAsync(bytes.AsMemory());
        }
        finally
        {
            context.Response.Close();
        }
    }
}

