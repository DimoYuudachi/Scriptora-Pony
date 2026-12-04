using OjtAssistant.Desktop.Resources;
using OjtAssistant.Desktop.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OjtAssistant.Core.Models.AI;
using OjtAssistant.Desktop.Configuration;
using OjtAssistant.Infrastructure.AI;
using System.IO;
using System.Net.Http;

namespace OjtAssistant.Desktop.ViewModels;

/// <summary>
/// AI接続設定画面のViewModel
/// </summary>
public sealed partial class AiSettingsViewModel
    : ObservableObject
{
    private readonly AiSettings _settings;
    private readonly IHttpClientFactory _clientFactory;

    [ObservableProperty]
    private string endpoint = string.Empty;

    [ObservableProperty]
    private string modelName = string.Empty;

    [ObservableProperty]
    private string apiKey = string.Empty;

    [ObservableProperty]
    private string maxOutputTokensParameter = "max_tokens";

    [ObservableProperty]
    private string statusMessage = string.Empty;

    [ObservableProperty]
    private bool isBusy;

    [ObservableProperty]
    private bool isApiEditorOpen;

    private AiProviderOptions? _testedOptions;
    private string testedResponseModel = "";

    [ObservableProperty]
    private string apiTestMessage = string.Empty;
    [ObservableProperty]
    private StatusState apiTestLight = StatusState.Neutral;

    private bool isCheckingChatGptModel;

    public bool ShowChatGptModel => ChatGptModel.Length > 0;

    public string ChatGptModel => isCheckingChatGptModel
        ? UiText.Get("Connection.ModelChecking")
        : _settings.IsChatGptSignedIn
            ? _settings.GetResponseModel(AiConnectionMethod.ChatGpt) ?? string.Empty
            : string.Empty;

    internal event EventHandler? ResponseModelChanged
    {
        add => _settings.ResponseModelChanged += value;
        remove => _settings.ResponseModelChanged -= value;
    }

    public string ChatGptState => _settings.IsChatGptSignedIn ? UiText.Get("Message.018") : UiText.Get("Message.019");
    public StatusState ChatGptLight => _settings.IsChatGptSignedIn ? StatusState.Success : StatusState.Warning;
    public bool HasSavedApi => _settings.HasApiSettings;
    public string ApiModel => _settings.GetResponseModel(AiConnectionMethod.ApiKey) ?? string.Empty;

    private bool HasApiInputs() => Uri.TryCreate(Endpoint.Trim(), UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
        !string.IsNullOrWhiteSpace(ModelName);

    private bool CanTestApi() => !IsBusy && HasApiInputs();

    partial void OnIsBusyChanged(bool value)
    {
        TestApiCommand.NotifyCanExecuteChanged();
        SaveApiCommand.NotifyCanExecuteChanged();
    }

    [ObservableProperty]
    private bool isLogoutConfirmationOpen;

    public bool IsApiActive => _settings.ConnectionMethod == AiConnectionMethod.ApiKey;
    public string ApiCardSubtitle => ApiModel.Length > 0 ? $"使用モデル：{ApiModel}" : string.Empty;
    public bool IsChatGptActive => _settings.UseChatGpt;
    public bool CanSwitchToChatGpt => _settings.IsChatGptSignedIn && !_settings.UseChatGpt;
    public string ChatGptBadge => _settings.UseChatGpt ? UiText.Get("Message.024") : UiText.Get("Message.025");
    public string ApiBadge => _settings.ConnectionMethod == AiConnectionMethod.ApiKey ? UiText.Get("Message.024") : UiText.Get("Message.025");

    partial void OnEndpointChanged(string value) => InvalidateApiTest();
    partial void OnModelNameChanged(string value) => InvalidateApiTest();
    partial void OnApiKeyChanged(string value) => InvalidateApiTest();
    partial void OnMaxOutputTokensParameterChanged(string value) => InvalidateApiTest();

    private void InvalidateApiTest()
    {
        _testedOptions = null;
        testedResponseModel = "";
        ApiTestMessage = "";
        SaveApiCommand.NotifyCanExecuteChanged();
        TestApiCommand.NotifyCanExecuteChanged();
    }

    private bool CanSaveApi() => !IsBusy && HasApiInputs();

    [RelayCommand(CanExecute = nameof(CanSaveApi), IncludeCancelCommand = true)]
    private async Task SaveApiAsync(CancellationToken cancellationToken)
    {
        if (!CanSaveApi()) return;
        if (_testedOptions is null) await TestApiAsync(cancellationToken);
        if (_testedOptions is null || cancellationToken.IsCancellationRequested) return;
        try
        {
            _settings.Apply(_testedOptions!);
            _settings.RecordResponseModel(AiConnectionMethod.ApiKey, _settings.ModelContextVersion, testedResponseModel);
            RefreshConnection();
            ApiTestLight = StatusState.Success;
            ApiTestMessage = UiText.Get("Message.026");
        }
        catch (Exception ex) { ApiTestLight = StatusState.Error; ApiTestMessage = UiError.Message(ex, "Error.ConnectionSave", chatGpt: false); }
    }

    [RelayCommand]
    private void UseChatGpt()
    {
        if (IsBusy) return;
        try
        {
            _settings.ActivateChatGpt();
            RefreshConnection();
            StatusMessage = string.Empty;
        }
        catch (Exception ex) { StatusMessage = UiError.Message(ex, "Error.ConnectionSwitch", chatGpt: true); }
    }

    public string ChatGptAction => _settings.IsChatGptSignedIn ? UiText.Get("Message.027") : UiText.Get("Message.028");
    public string ActiveModel => _settings.GetResponseModel(_settings.ConnectionMethod) ?? string.Empty;

    public string ActiveEndpoint => !_settings.UseChatGpt && _settings.IsConfigured
        ? _settings.GetOptions().Endpoint.GetLeftPart(UriPartial.Authority) : "";

    public void RefreshConnection()
    {
        IsChatGptSignedIn = _settings.IsChatGptSignedIn;
        OnPropertyChanged(nameof(ActiveModel));
        OnPropertyChanged(nameof(ActiveEndpoint));
        OnPropertyChanged(nameof(ChatGptAction));
        OnPropertyChanged(nameof(ChatGptBadge));
        OnPropertyChanged(nameof(ChatGptState));
        OnPropertyChanged(nameof(IsChatGptActive));
        OnPropertyChanged(nameof(IsApiActive));
        OnPropertyChanged(nameof(ApiCardSubtitle));
        OnPropertyChanged(nameof(ApiBadge));
        OnPropertyChanged(nameof(CanSwitchToChatGpt));
        OnPropertyChanged(nameof(ChatGptModel));
        OnPropertyChanged(nameof(ShowChatGptModel));
        OnPropertyChanged(nameof(ChatGptState));
        OnPropertyChanged(nameof(ChatGptLight));
        OnPropertyChanged(nameof(ApiModel));
        OnPropertyChanged(nameof(HasSavedApi));

    }

    public IReadOnlyList<string> TokenParameters { get; } =
        new[]
        {
            "max_tokens",
            "max_completion_tokens"
        };

    public AiSettingsViewModel(
        AiSettings settings,
        IHttpClientFactory clientFactory)
    {
        _settings = settings;
        _clientFactory = clientFactory;
        RefreshConnection();
        if (settings.HasApiSettings)
        {
            var options = settings.GetOptions();
            Endpoint = options.Endpoint.ToString();
            ModelName = options.ModelName;
            MaxOutputTokensParameter = options.MaxOutputTokensParameter;
            ApiKey = options.ApiKey ?? "";

        }

    }

    /// <summary>
    /// AIへの接続を確認して設定を反映する
    /// </summary>
    [RelayCommand(IncludeCancelCommand = true, CanExecute = nameof(CanTestApi))]
    private async Task TestApiAsync(
        CancellationToken cancellationToken)
    {
        if (IsBusy) return;
        _testedOptions = null;
        testedResponseModel = "";
        IsBusy = true;
        ApiTestLight = StatusState.Busy;
        ApiTestMessage = UiText.Get("Message.029");

        try
        {
            var options = new AiProviderOptions
            {
                Endpoint = new Uri(
                    Endpoint.Trim(),
                    UriKind.Absolute),

                ModelName = ModelName.Trim(),

                ApiKey = ApiKey.Trim(),

                MaxOutputTokensParameter =
                    MaxOutputTokensParameter
            };

            using var client =
                _clientFactory.CreateClient();

            var provider = new OpenAiCompatibleProvider(
                client,
                options);

            var response = await provider.GenerateAsync(
                new AiRequest
                {
                    Messages = new[]
                    {
                        new AiMessage(
                            AiRole.User,
                            """
                            接続確認です。
                            {"status":"ok"}とだけ返してください。
                            """)
                    },

                    RequireJson = true
                },
                cancellationToken);

            using var json =
                System.Text.Json.JsonDocument.Parse(
                    response.Content);

            if (!json.RootElement.TryGetProperty(
                    "status", out var status) ||
                status.ValueKind !=
                    System.Text.Json.JsonValueKind.String ||
                status.GetString() != "ok")
            {
                throw new InvalidOperationException(
                    UiText.Get("Message.030"));
            }

            _testedOptions = options;
            testedResponseModel = response.ModelName;

            ApiTestLight = StatusState.Success;
            ApiTestMessage = UiText.Get("Message.031");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            ApiTestLight = StatusState.Warning;
            ApiTestMessage = UiText.Get("Message.032");
        }
        catch (Exception exception)
        {
            ApiTestLight = StatusState.Error;
            ApiTestMessage =
                UiError.Message(exception, "Error.ConnectionTest", chatGpt: false);
        }
        finally
        {
            IsBusy = false;
            SaveApiCommand.NotifyCanExecuteChanged();
        TestApiCommand.NotifyCanExecuteChanged();
        }
    }

    [ObservableProperty]
    private bool isChatGptSignedIn;

    /// <summary>
    /// ChatGPTアカウントでログインする
    /// </summary>
    [RelayCommand(IncludeCancelCommand = true)]
    private async Task SignInChatGptAsync(
        CancellationToken cancellationToken)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        isCheckingChatGptModel = true;
        RefreshConnection();
        StatusMessage = UiText.Get("Login.CheckingSession");
        var loginSaved = false;

        try
        {
            var session = new ChatGptSession(_settings, _clientFactory);
            var tokens = await session.TryResumeAsync(cancellationToken);
            if (tokens is null)
            {
                using var client = _clientFactory.CreateClient();
                var service = new ChatGptSignInService(
                    new ChatGptHostIdentity(),
                    new ChatGptTokenClient(client));

                StatusMessage = UiText.Get("Message.033");
                tokens = await service.SignInAsync(
                    cancellationToken, _settings.ChatGptRegistration, _settings.StoredChatGptTokens?.IdToken);

                const string defaultModel = "gpt-6.2-sol";
                using (await _settings.AcquireSessionLockAsync(cancellationToken))
                    _settings.ApplyChatGpt(tokens, defaultModel);
            }
            else
            {
                _settings.ActivateChatGpt();
            }

            loginSaved = true;
            var version = _settings.ModelContextVersion;
            var provider = new ChatGptProvider(tokens, _settings.GetChatGptModel());
            using var checkTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            checkTimeout.CancelAfter(TimeSpan.FromSeconds(30));
            StatusMessage = UiText.Get("Message.034");

            var response = await provider.GenerateAsync(
                new AiRequest
                {
                    Messages = new[]
                    {
                    new AiMessage(
                        AiRole.User,
                        """
                        接続確認です。
                        {"status":"ok"}とだけ返してください。
                        """)
                    },
                    RequireJson = true
                },
                checkTimeout.Token);

            using var document =
                System.Text.Json.JsonDocument.Parse(
                    response.Content);

            if (!document.RootElement.TryGetProperty(
                    "status", out var status) ||
                status.ValueKind !=
                    System.Text.Json.JsonValueKind.String ||
                status.GetString() != "ok")
            {
                throw new InvalidDataException(
                    UiText.Get("Message.030"));
            }

            _settings.RecordResponseModel(AiConnectionMethod.ChatGpt, version, response.ModelName);

            RefreshConnection();
            IsApiEditorOpen = false;
            StatusMessage = UiText.Get("Login.Reconnected");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            StatusMessage = UiText.Get(loginSaved ? "Login.CheckCancelled" : "Message.035");
        }
        catch (Exception exception)
        {
            StatusMessage =
                UiError.Message(exception, loginSaved ? "Error.LoginConnection" : "Error.Login", chatGpt: true);
        }
        finally
        {
            isCheckingChatGptModel = false;
            RefreshConnection();
            IsBusy = false;
        }
    }

    /// <summary>
    /// ChatGPTからログアウトする
    /// </summary>
    [RelayCommand]
    private async Task SignOutChatGptAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var revoked = await new ChatGptSession(_settings, _clientFactory).SignOutAsync();
            StatusMessage = revoked ? string.Empty : UiText.Get("Logout.RevocationUnconfirmed");
        }
        catch (Exception exception) { StatusMessage = UiError.Message(exception, "Error.Logout"); }
        finally { RefreshConnection(); IsBusy = false; }
    }
}


























