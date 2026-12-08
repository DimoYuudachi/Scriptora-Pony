using OjtAssistant.Core.Models.Memory;

namespace OjtAssistant.Application.Services.Memory;

/// <summary>
/// メモリ利用時のアクセス制御
/// </summary>
public sealed class MemoryAccessPolicy
{
    public const string SharedWorkspaceId = "shared";

    /// <summary>
    /// コンテキスト取得要求を検証する
    /// </summary>
    public void ValidateRequest(
        MemoryContextRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        ArgumentNullException.ThrowIfNull(request.Scope);
        if (request.TemplateRegistrationId == Guid.Empty)
            throw new ArgumentException("Template registration ID cannot be empty.", nameof(request));

        ArgumentException.ThrowIfNullOrWhiteSpace(
            request.TaskDescription);

        ArgumentNullException.ThrowIfNull(
            request.Keywords);

        ArgumentNullException.ThrowIfNull(
            request.PreferredCategories);

        if (request.MaximumEntries <= 0 ||
            request.MaximumEntries > 1000)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request.MaximumEntries));
        }

        if (request.MaximumCharacters < 256 ||
            request.MaximumCharacters > 1_000_000)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request.MaximumCharacters));
        }

        if (!Enum.IsDefined(request.ProcessingMode) ||
            !Enum.IsDefined(request.MaximumSensitivity))
        {
            throw new ArgumentException(
                "メモリの処理設定が正しくありません。");
        }

        if (request.ProcessingMode ==
                MemoryProcessingMode.ExternalAi &&
            !request.AllowExternalProcessing)
        {
            throw new UnauthorizedAccessException(
                "外部AIによる処理が許可されていません。");
        }
    }

    /// <summary>
    /// 個別メモリの利用可否を判定する
    /// </summary>
    public bool CanUse(
        MemoryEntry entry,
        MemoryContextRequest request)
    {
        ArgumentNullException.ThrowIfNull(entry);

        ArgumentNullException.ThrowIfNull(request);

        return entry.TemplateMemory is null && CanAccessEntry(entry, request);
    }

    private static bool CanAccessEntry(MemoryEntry entry, MemoryContextRequest request) =>
               entry.Status == MemoryStatus.Confirmed &&
               entry.TemplateRegistrationId == request.TemplateRegistrationId &&
               (entry.DocumentId is null || entry.DocumentId == request.DocumentId) &&
               (!request.BeforeDate.HasValue || !entry.RecordDate.HasValue || entry.RecordDate.Value < request.BeforeDate.Value) &&
               IsScopeAllowed(entry.Scope, request) &&
               IsSensitivityAllowed(
                   entry.Sensitivity, request);

    internal static bool CanUseTemplateEntry(MemoryEntry entry, MemoryContextRequest request,
        TemplateMemoryUse use, IReadOnlyDictionary<string, string> compatibleFields)
    {
        var now = DateTimeOffset.UtcNow;
        return entry.TemplateMemory is { Grant: { } grant } info && CanAccessEntry(entry, request) &&
            info.Supports(use) && grant.Use == use &&
            grant.ApprovedAt <= now && (grant.ExpiresAt is null || grant.ExpiresAt > now) &&
            compatibleFields.GetValueOrDefault(info.FieldId) == info.CompatibilityHash;
    }

    /// <summary>
    /// チェックポイントの利用可否を判定する
    /// </summary>
    public bool CanUse(
        TaskCheckpoint checkpoint,
        MemoryContextRequest request)
    {
        ArgumentNullException.ThrowIfNull(checkpoint);

        ArgumentNullException.ThrowIfNull(request);

        return request.IncludeCheckpoint &&
               checkpoint.CanResume &&
               checkpoint.TemplateRegistrationId == request.TemplateRegistrationId &&
               checkpoint.Scope == request.Scope &&
               IsSensitivityAllowed(
                   checkpoint.Sensitivity, request);
    }

    private static bool IsScopeAllowed(
        MemoryScope scope,
        MemoryContextRequest request)
    {
        if (scope.UserId != request.Scope.UserId)
        {
            return false;
        }

        if (scope.WorkspaceId ==
            request.Scope.WorkspaceId)
        {
            return true;
        }

        return IncludesSharedMemory(request) && scope.WorkspaceId == SharedWorkspaceId;
    }

    internal static bool IncludesSharedMemory(MemoryContextRequest request) =>
        request.TemplateRegistrationId is null && request.IncludeSharedMemory;

    private static bool IsSensitivityAllowed(MemorySensitivity sensitivity, MemoryContextRequest request) =>
        CanProcess(sensitivity, request.MaximumSensitivity, request.ProcessingMode, request.AllowExternalProcessing);

    internal static bool CanProcess(MemorySensitivity sensitivity, MemorySensitivity maximum,
        MemoryProcessingMode mode, bool allowExternalProcessing) =>
        Enum.IsDefined(sensitivity) && Enum.IsDefined(maximum) && Enum.IsDefined(mode) &&
        sensitivity != MemorySensitivity.Restricted && sensitivity <= maximum &&
        (mode != MemoryProcessingMode.ExternalAi || (allowExternalProcessing && sensitivity <= MemorySensitivity.Internal));
}
