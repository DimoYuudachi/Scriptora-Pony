using System.Net;
using System.Text;
using System.Text.Json;
using OjtAssistant.Infrastructure.AI;

namespace OjtAssistant.Tests.AI;

public sealed class ChatGptOAuthTests
{
    private const string Callback = "http://127.0.0.1:1455/auth/callback";
    private static Dictionary<string, string> Query(Uri uri) => Form(uri.Query.TrimStart('?'));
    private static Dictionary<string, string> Form(string text) => text.Split('&').Select(part => part.Split('=', 2))
        .ToDictionary(pair => Uri.UnescapeDataString(pair[0]), pair => Uri.UnescapeDataString(pair[1].Replace('+', ' ')));

    [Fact]
    public void InitialRegistrationUsesDynamicClientOnlyOnce()
    {
        var values = Query(new ChatGptAuthorization().CreateAuthorizationUri("urn:uuid:host", Callback));
        Assert.Equal("dynamic_agent_client", values["client_id"]);
        Assert.Equal("Scriptora Pony", values["agent_name_hint"]);
        Assert.False(values.ContainsKey("prompt"));
        Assert.False(values.ContainsKey("force_reconsent"));
    }

    [Fact]
    public void ReturningSignInReusesClientAndHostWithFreshProof()
    {
        var first = Query(new ChatGptAuthorization().CreateAuthorizationUri("urn:uuid:host", Callback,
            "oaiapp_saved", "retained-id", "account@example.test"));
        var second = Query(new ChatGptAuthorization().CreateAuthorizationUri("urn:uuid:host", Callback, "oaiapp_saved"));
        Assert.Equal("oaiapp_saved", first["client_id"]);
        Assert.Equal(first["ext_agent_host_id"], second["ext_agent_host_id"]);
        Assert.Equal("retained-id", first["id_token_hint"]);
        Assert.False(first.ContainsKey("agent_name_hint"));
        Assert.NotEqual(first["state"], second["state"]);
        Assert.NotEqual(first["nonce"], second["nonce"]);
        Assert.NotEqual(first["code_challenge"], second["code_challenge"]);
    }

    [Theory]
    [InlineData("oaiapp_saved", null, "oaiapp_saved")]
    [InlineData("oaiapp_saved", "oaiapp_saved", "oaiapp_saved")]
    [InlineData(null, "oaiapp_new", "oaiapp_new")]
    public void CallbackKeepsSelectedRegistration(string? selected, string? returned, string expected) =>
        Assert.Equal(expected, ChatGptAuthorization.ResolveClientId(selected, returned));

    [Theory]
    [InlineData("oaiapp_saved", "oaiapp_other")]
    [InlineData(null, null)]
    [InlineData(null, "dynamic_agent_client")]
    public void CallbackRejectsIncompleteOrDifferentRegistration(string? selected, string? returned) =>
        Assert.Throws<InvalidDataException>(() => ChatGptAuthorization.ResolveClientId(selected, returned));

    [Fact]
    public async Task RefreshRotatesCredentialsWithoutNewAuthorization()
    {
        using var handler = new Handler(async request => {
            Assert.Equal("/api/accounts/oauth/token", request.RequestUri!.AbsolutePath);
            var form = Form(await request.Content!.ReadAsStringAsync());
            Assert.Equal("refresh_token", form["grant_type"]);
            Assert.Equal("oaiapp_saved", form["client_id"]);
            Assert.Equal("refresh-before", form["refresh_token"]);
            Assert.Equal("https://api.openai.com/v1", form["resource"]);
            Assert.False(form.ContainsKey("scope"));
            return Json(HttpStatusCode.OK, """{"access_token":"access-after","refresh_token":"refresh-after","expires_in":3600,"token_type":"Bearer"}""");
        });
        using var client = new HttpClient(handler);
        var before = Tokens();
        var after = await new ChatGptTokenClient(client).RefreshAsync(before);
        Assert.Equal("access-after", after.AccessToken);
        Assert.Equal("refresh-after", after.RefreshToken);
        Assert.Equal(before.ClientId, after.ClientId);
        Assert.Equal(before.Subject, after.Subject);
        Assert.Equal(before.Scope, after.Scope);
        Assert.Equal(before.IdToken, after.IdToken);
        Assert.True(after.ExpiresAt > DateTimeOffset.UtcNow.AddMinutes(59));
        Assert.Equal(1, handler.Requests);
    }

    [Theory]
    [InlineData("invalid_grant", true)]
    [InlineData("invalid_client", false)]
    [InlineData("temporarily_unavailable", false)]
    public async Task RefreshDistinguishesTerminalAndRecoverableErrors(string code, bool requiresSignIn)
    {
        using var handler = new Handler(_ => Task.FromResult(Json(HttpStatusCode.BadRequest,
            JsonSerializer.Serialize(new { error = code, error_description = "private-server-diagnostic" }))));
        using var client = new HttpClient(handler);
        var error = await Assert.ThrowsAsync<ChatGptOAuthException>(() => new ChatGptTokenClient(client).RefreshAsync(Tokens()));
        Assert.Equal(code, error.ErrorCode);
        Assert.Equal(requiresSignIn, error.RequiresSignIn);
        Assert.DoesNotContain("private-server-diagnostic", error.Message);
    }

    [Fact]
    public async Task RefreshCancellationReachesHttpLayer()
    {
        using var handler = new BlockingHandler();
        using var client = new HttpClient(handler);
        using var cancellation = new CancellationTokenSource();
        var refresh = new ChatGptTokenClient(client).RefreshAsync(Tokens(), cancellation.Token);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => refresh);
    }

    [Fact]
    public async Task LogoutRevokesSessionAtDiscoveredEndpoint()
    {
        using var handler = new Handler(async request => {
            if (request.Method == HttpMethod.Get)
                return Json(HttpStatusCode.OK, """{"revocation_endpoint":"https://auth.openai.com/oauth/revoke"}""");
            Assert.Equal("/oauth/revoke", request.RequestUri!.AbsolutePath);
            var form = Form(await request.Content!.ReadAsStringAsync());
            Assert.Equal("refresh-before", form["token"]);
            Assert.Equal("refresh_token", form["token_type_hint"]);
            Assert.Equal("oaiapp_saved", form["client_id"]);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using var client = new HttpClient(handler);
        await new ChatGptTokenClient(client).RevokeAsync(Tokens());
        Assert.Equal(2, handler.Requests);
    }

    private static ChatGptTokens Tokens() => new() {
        AccessToken = "access-before", RefreshToken = "refresh-before", IdToken = "trusted-retained-id",
        TokenType = "Bearer", Scope = "openid offline_access chatgpt.tokens.use.direct",
        ClientId = "oaiapp_saved", Subject = "account", ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1)
    };
    private static HttpResponseMessage Json(HttpStatusCode status, string body) => new(status) {
        Content = new StringContent(body, Encoding.UTF8, "application/json")
    };
    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        public int Requests { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        { Requests++; return send(request); }
    }
    private sealed class BlockingHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        { await Task.Delay(Timeout.Infinite, token); throw new InvalidOperationException(); }
    }
}
