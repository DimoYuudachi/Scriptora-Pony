using OjtAssistant.Core.Models.Memory;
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
    private readonly string profileDirectory;

    private readonly object modelLock = new object();

    private long modelContextVersion;

    private string? chatGptResponseModel;

    private string? apiResponseModel;

    internal MemoryProcessingMode GetProcessingMode() => UseChatGpt || !GetOptions().Endpoint.IsLoopback
        ? MemoryProcessingMode.ExternalAi : MemoryProcessingMode.Local;

    public string MemoryUserId
    {
        get
        {
            if (_memoryUserId != null)
            {
                return _memoryUserId;
            }
            var identity = UseChatGpt && _chatGptTokens is { } tokens
                ? "chatgpt:" + tokens.Subject : "local:" + Environment.UserName;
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

    public bool IsChatGptSignedIn => HasUsableTokens(_chatGptTokens);

    private static bool HasUsableTokens(ChatGptTokens? tokens) =>
        tokens is { CanUseChatGptPlan: true } && (!tokens.IsExpired || !string.IsNullOrWhiteSpace(tokens.RefreshToken));

    internal ChatGptTokens? StoredChatGptTokens => _chatGptTokens;

    public bool UseChatGpt => ConnectionMethod == AiConnectionMethod.ChatGpt;

    public AiSettings()
        : this(DefaultProfilePath)
    {
    }

    internal AiSettings(string profilePath)
    {
        ProfilePath = Path.GetFullPath(profilePath);
        profileDirectory = Path.GetDirectoryName(ProfilePath)
            ?? throw new ArgumentException("接続設定の保存先が正しくありません。", nameof(profilePath));
        try
        {
            ReloadSession();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or JsonException or InvalidDataException)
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
        var data = ProtectedData.Unprotect(File.ReadAllBytes(ProfilePath), null, DataProtectionScope.CurrentUser);
        Profile profile;
        try
        {
            profile = JsonSerializer.Deserialize<Profile>(data) ?? throw new InvalidDataException("接続設定を読み込めません。");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(data);
        }

        _options = profile.Options;
        _memoryUserId = profile.MemoryUserId ?? _memoryUserId;
        ChatGptRegistration = profile.Registration ??
            (!string.IsNullOrWhiteSpace(profile.ClientId) && !string.IsNullOrWhiteSpace(profile.Subject)
                ? new ChatGptRegistration(profile.ClientId, profile.Subject, profile.Tokens?.Email) : null);
        _chatGptTokens = profile.Tokens is { } tokens && profile.Expiry is { } expiry
            ? tokens with
            {
                Subject = profile.Subject ?? "",
                ClientId = profile.ClientId ?? "",
                Email = ChatGptRegistration?.Email,
                ExpiresAt = expiry
            }
            : null;
        _chatGptModel = profile.Model;
        ConnectionMethod = profile.ActiveMethod ?? (_chatGptTokens is not null
            ? AiConnectionMethod.ChatGpt : _options is not null ? AiConnectionMethod.ApiKey : AiConnectionMethod.None);
    }

    internal async Task<FileStream> AcquireSessionLockAsync(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(profileDirectory);
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(ProfilePath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            }
            catch (IOException ex) when ((ex.HResult & 0xFFFF) is 32 or 33)
            {
                await Task.Delay(100, cancellationToken);
            }
        }
    }

    private void Save()
    {
        Profile profile = new Profile(_options, _chatGptTokens, _chatGptModel, _chatGptTokens?.Subject, _chatGptTokens?.ClientId, _chatGptTokens?.ExpiresAt, ConnectionMethod, ChatGptRegistration, _memoryUserId);
        var data = JsonSerializer.SerializeToUtf8Bytes(profile);
        byte[] encrypted;
        try
        {
            encrypted = ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(data);
        }
        Directory.CreateDirectory(profileDirectory);
        string temp = ProfilePath + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(temp, encrypted);
            File.Move(temp, ProfilePath, overwrite: true);
        }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.TraceWarning("Connection profile temporary file cleanup failed ({0}).",
                    exception.GetType().Name);
            }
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
        var tokens = _chatGptTokens;
        if (tokens is null || !HasUsableTokens(tokens))
            throw new UnauthorizedAccessException("ChatGPTに再ログインしてください。");
        return tokens;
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
