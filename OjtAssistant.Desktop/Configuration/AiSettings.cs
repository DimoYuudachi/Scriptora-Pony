using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using OjtAssistant.Desktop.Resources;
using OjtAssistant.Infrastructure.AI;

namespace OjtAssistant.Desktop.Configuration;

public enum AiConnectionMethod { None, ChatGpt, ApiKey }

public sealed class AiSettings
{
    private sealed record Profile(AiProviderOptions? Options, ChatGptTokens? Tokens, string? Model, string? Subject, string? ClientId, DateTimeOffset? Expiry, AiConnectionMethod? ActiveMethod = null, ChatGptRegistration? Registration = null, string? MemoryUserId = null);

    private AiProviderOptions? _options;

    private ChatGptTokens? _chatGptTokens;

    private string? _chatGptModel;

    private string? _memoryUserId;

    private static readonly string DefaultProfilePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OjtAssistant", "connection.bin");

    private readonly string ProfilePath;

    private readonly object modelLock = new object();

    private long modelContextVersion;

    private string? chatGptResponseModel;

    private string? apiResponseModel;

    public string MemoryUserId
    {
        get
        {
            if (_memoryUserId != null)
            {
                return _memoryUserId;
            }
            string identity = ((UseChatGpt && (object)_chatGptTokens != null) ? ("chatgpt:" + _chatGptTokens.Subject) : ("local:" + Environment.UserName));
            _memoryUserId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))).ToLowerInvariant();
            Save();
            return _memoryUserId;
        }
    }

    public ChatGptRegistration? ChatGptRegistration { get; private set; }

    public string? RestoreMessage { get; }

    public AiConnectionMethod ConnectionMethod { get; private set; }

    public event EventHandler? ResponseModelChanged;

    public long ModelContextVersion
    {
        get
        {
            lock (modelLock)
            {
                return modelContextVersion;
            }
        }
    }

    public bool HasApiSettings => _options != null;

    public bool ConnectionVerified { get; private set; }

    public bool IsConfigured => (ConnectionMethod == AiConnectionMethod.ChatGpt) ? IsChatGptSignedIn : (ConnectionMethod == AiConnectionMethod.ApiKey && HasApiSettings);

    public bool IsChatGptSignedIn => (object)_chatGptTokens != null && _chatGptTokens.CanUseChatGptPlan && (!_chatGptTokens.IsExpired || !string.IsNullOrWhiteSpace(_chatGptTokens.RefreshToken));

    internal ChatGptTokens? StoredChatGptTokens => _chatGptTokens;

    public bool UseChatGpt => ConnectionMethod == AiConnectionMethod.ChatGpt;

    public AiSettings()
        : this(DefaultProfilePath)
    {
    }

    internal AiSettings(string profilePath)
    {
        ProfilePath = profilePath;
        try
        {
            ReloadSession();
        }
        catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException || ex is CryptographicException || ex is JsonException) ? true : false)
        {
            RestoreMessage = UiText.Get("Settings.RestoreFailed");
        }
    }

    internal void ReloadSession()
    {
        if (!File.Exists(ProfilePath))
        {
            return;
        }
        byte[] data = ProtectedData.Unprotect(File.ReadAllBytes(ProfilePath), null, DataProtectionScope.CurrentUser);
        Profile profile = JsonSerializer.Deserialize<Profile>(data) ?? throw new InvalidDataException("接続設定を読み込めません。");
        _options = profile.Options;
        _memoryUserId = profile.MemoryUserId ?? _memoryUserId;
        ChatGptRegistration = profile.Registration ?? ((!string.IsNullOrWhiteSpace(profile.ClientId) && !string.IsNullOrWhiteSpace(profile.Subject)) ? new ChatGptRegistration(profile.ClientId, profile.Subject, profile.Tokens?.Email) : null);
        ChatGptTokens tokens = profile.Tokens;
        object chatGptTokens;
        if ((object)tokens != null)
        {
            DateTimeOffset? expiry = profile.Expiry;
            if (expiry.HasValue)
            {
                DateTimeOffset expiry2 = expiry.GetValueOrDefault();
                chatGptTokens = tokens with
                {
                    Subject = (profile.Subject ?? ""),
                    ClientId = (profile.ClientId ?? ""),
                    Email = ChatGptRegistration?.Email,
                    ExpiresAt = expiry2
                };
                goto IL_0138;
            }
        }
        chatGptTokens = null;
        goto IL_0138;
        IL_0138:
        _chatGptTokens = (ChatGptTokens?)chatGptTokens;
        _chatGptModel = profile.Model;
        ConnectionMethod = (AiConnectionMethod)(((int?)profile.ActiveMethod) ?? (((object)_chatGptTokens != null) ? 1 : ((_options != null) ? 2 : 0)));
    }

    internal async Task<FileStream> AcquireSessionLockAsync(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ProfilePath));
        int num = default;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(ProfilePath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            }
            catch (IOException ex) when (((Func<bool>)delegate
            {
                // Could not convert BlockContainer to single expression
                num = ex.HResult & 0xFFFF;
                return num == 32 || num == 33;
            }).Invoke())
            {
                await Task.Delay(100, cancellationToken);
            }
        }
    }

    private void Save()
    {
        Profile profile = new Profile(_options, _chatGptTokens, _chatGptModel, _chatGptTokens?.Subject, _chatGptTokens?.ClientId, _chatGptTokens?.ExpiresAt, ConnectionMethod, ChatGptRegistration, _memoryUserId);
        byte[] encrypted = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(profile), null, DataProtectionScope.CurrentUser);
        Directory.CreateDirectory(Path.GetDirectoryName(ProfilePath));
        string temp = ProfilePath + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(temp, encrypted);
            File.Move(temp, ProfilePath, overwrite: true);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    public string? GetResponseModel(AiConnectionMethod method)
    {
        lock (modelLock)
        {
            return (method == AiConnectionMethod.ChatGpt) ? chatGptResponseModel : apiResponseModel;
        }
    }

    public void RecordResponseModel(AiConnectionMethod method, long version, string? model)
    {
        lock (modelLock)
        {
            if (version != modelContextVersion) return;
            var value = string.IsNullOrWhiteSpace(model) ? null : model.Trim();
            if (method == AiConnectionMethod.ChatGpt) chatGptResponseModel = value;
            if (method == AiConnectionMethod.ApiKey) apiResponseModel = value;
        }

        ResponseModelChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ResetModelContext(AiConnectionMethod method, bool clearModel)
    {
        lock (modelLock)
        {
            modelContextVersion++;
            if (clearModel)
            {
                if (method == AiConnectionMethod.ChatGpt)
                {
                    chatGptResponseModel = null;
                }
                if (method == AiConnectionMethod.ApiKey)
                {
                    apiResponseModel = null;
                }
            }
        }
    }

    public void Apply(AiProviderOptions options)
    {
        ArgumentNullException.ThrowIfNull(options, "options");
        ConnectionVerified = true;
        ResetModelContext(AiConnectionMethod.ApiKey, clearModel: true);
        _options = options;
        ConnectionMethod = AiConnectionMethod.ApiKey;
        Save();
    }

    public AiProviderOptions GetOptions()
    {
        return _options ?? throw new InvalidOperationException("AIの接続設定を行ってください。");
    }

    public void ApplyChatGpt(ChatGptTokens tokens, string modelName)
    {
        ArgumentNullException.ThrowIfNull(tokens, "tokens");
        ArgumentException.ThrowIfNullOrWhiteSpace(modelName, "modelName");
        if (tokens.IsExpired || !tokens.CanUseChatGptPlan)
        {
            throw new UnauthorizedAccessException("ChatGPTの認証情報が無効です。");
        }
        ConnectionVerified = true;
        ResetModelContext(AiConnectionMethod.ChatGpt, clearModel: true);
        _chatGptTokens = tokens;
        ChatGptRegistration = (string.IsNullOrWhiteSpace(tokens.ClientId) ? null : new ChatGptRegistration(tokens.ClientId, tokens.Subject, tokens.Email));
        _chatGptModel = modelName;
        ConnectionMethod = AiConnectionMethod.ChatGpt;
        Save();
    }

    internal void UpdateChatGptTokens(ChatGptTokens expected, ChatGptTokens renewed)
    {
        if (_chatGptTokens != expected || expected.ClientId != renewed.ClientId || expected.Subject != renewed.Subject)
        {
            throw new InvalidOperationException("ChatGPTの接続が変更されました。");
        }
        _chatGptTokens = renewed;
        Save();
    }

    public ChatGptTokens GetChatGptTokens()
    {
        if (!IsChatGptSignedIn)
        {
            throw new UnauthorizedAccessException("ChatGPTに再ログインしてください。");
        }
        return _chatGptTokens;
    }

    public string GetChatGptModel()
    {
        return _chatGptModel ?? throw new InvalidOperationException("ChatGPTのモデルが設定されていません。");
    }

    public void ActivateChatGpt()
    {
        GetChatGptTokens();
        ResetModelContext(AiConnectionMethod.ChatGpt, clearModel: false);
        ConnectionMethod = AiConnectionMethod.ChatGpt;
        ConnectionVerified = false;
        Save();
    }

    public void SignOutChatGpt()
    {
        ResetModelContext(AiConnectionMethod.ChatGpt, clearModel: true);
        if (UseChatGpt)
        {
            ConnectionMethod = AiConnectionMethod.None;
            ConnectionVerified = false;
        }
        _chatGptTokens = null;
        _chatGptModel = null;
        Save();
    }
}
