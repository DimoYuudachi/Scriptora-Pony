using OjtAssistant.Core.Models.Memory;

namespace OjtAssistant.Core.Validation;

/// <summary>
/// メモリスナップショットの整合性を検証する
/// </summary>
public sealed class MemorySnapshotValidator
{
    public void Validate(MemorySnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        if (snapshot.Scope is null)
        {
            throw new MemoryValidationException(
                "メモリの所属範囲が指定されていません。");
        }

        if (snapshot.SchemaVersion is < 1 or > MemorySnapshot.CurrentSchemaVersion)
        {
            throw new MemoryValidationException(
                "対応していないスキーマバージョンです。");
        }

        if (snapshot.Version < 0)
        {
            throw new MemoryValidationException(
                "メモリのバージョンが正しくありません。");
        }

        if (snapshot.Entries is null ||
            snapshot.Checkpoints is null || snapshot.Analyses is null || snapshot.DocumentAliases is null ||
            snapshot.SourceObservations is null || snapshot.AnalyzedSourceObservations is null)
        {
            throw new MemoryValidationException(
                "メモリの構造が正しくありません。");
        }

        var memoryIds = new HashSet<Guid>();
        var templateOwners = new Dictionary<Guid, (Guid TemplateId, string? DocumentId)>();

        foreach (var entry in snapshot.Entries)
        {
            ValidateEntry(entry, snapshot.Scope);

            if (!memoryIds.Add(entry.Id))
            {
                throw new MemoryValidationException(
                    "メモリIDが重複しています。");
            }
            if (entry.TemplateRegistrationId is { } templateId)
                templateOwners.Add(entry.Id, (templateId, entry.DocumentId));
        }

        var checkpointIds = new HashSet<Guid>();
        if (snapshot.DocumentAliases.Any(pair => pair.Key is not { Length: 64 } || pair.Value is not { Length: 64 } ||
            !pair.Key.All(Uri.IsHexDigit) || !pair.Value.All(Uri.IsHexDigit)))
            throw new MemoryValidationException("文書の関連情報が正しくありません。");
        if (snapshot.SourceObservations.Concat(snapshot.AnalyzedSourceObservations)
            .Any(pair => string.IsNullOrWhiteSpace(pair.Key) || pair.Value is not { Length: 64 } || !pair.Value.All(Uri.IsHexDigit)))
            throw new MemoryValidationException("文書の変更履歴が正しくありません。");

        var sourceIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var analysis in snapshot.Analyses)
        {
            if (analysis is null || string.IsNullOrWhiteSpace(analysis.SourceId) ||
                !sourceIds.Add(analysis.SourceId) || analysis.ContentHash is not { Length: 64 } ||
                !analysis.ContentHash.All(Uri.IsHexDigit) ||
                (analysis.DependencyHash is not null && !IsHash(analysis.DependencyHash)) || string.IsNullOrWhiteSpace(analysis.AnalyzerVersion) ||
                analysis.Revision < 1 || analysis.UpdatedAt == default || analysis.EntryIds is null ||
                analysis.EntryIds.Distinct().Count() != analysis.EntryIds.Count || analysis.EntryIds.Any(id => !memoryIds.Contains(id)))
                throw new MemoryValidationException("記憶の分析履歴が正しくありません。");

            var owner = analysis.TemplateSource?.TemplateId ?? analysis.Migration?.TemplateId;
            if ((analysis.TemplateSource is not null && analysis.Migration is not null) ||
                owner == Guid.Empty ||
                (owner.HasValue && analysis.EntryIds.Any(id =>
                    templateOwners.GetValueOrDefault(id) != (owner.Value, analysis.DocumentId))) ||
                (analysis.TemplateSource is { } source &&
                    (string.IsNullOrWhiteSpace(analysis.DocumentId) || string.IsNullOrWhiteSpace(source.SheetName) ||
                        string.IsNullOrWhiteSpace(source.ObserverId))) ||
                (analysis.Migration is { } migration && (migration.BatchId == Guid.Empty || migration.LegacyEntryId == Guid.Empty ||
                    string.IsNullOrWhiteSpace(migration.LegacySourceId) || !IsHash(migration.LegacyContentHash) ||
                    migration.LegacySourceRevision < 1 || migration.LegacyEntryRevision < 1 || analysis.EntryIds.Count != 1)))
                throw new MemoryValidationException("テンプレート記憶の分析履歴が正しくありません。");
        }

        foreach (var checkpoint in snapshot.Checkpoints)
        {
            ValidateCheckpoint(
                checkpoint,
                snapshot.Scope,
                memoryIds);

            if (!checkpointIds.Add(checkpoint.Id))
            {
                throw new MemoryValidationException(
                    "チェックポイントIDが重複しています。");
            }
        }
    }

    /// <summary>
    /// 個別メモリを検証する
    /// </summary>
    private static void ValidateEntry(
        MemoryEntry entry,
        MemoryScope expectedScope)
    {
        if (entry is null)
        {
            throw new MemoryValidationException(
                "メモリ情報が存在しません。");
        }

        ValidateScope(entry.Scope, expectedScope);

        if (entry.Id == Guid.Empty ||
            string.IsNullOrWhiteSpace(entry.Title) ||
            string.IsNullOrWhiteSpace(entry.Content))
        {
            throw new MemoryValidationException(
                "メモリ情報が正しくありません。");
        }

        if (!Enum.IsDefined(entry.Category) ||
            !Enum.IsDefined(entry.Source) ||
            !Enum.IsDefined(entry.Sensitivity) ||
            !Enum.IsDefined(entry.Status))
        {
            throw new MemoryValidationException(
                "メモリの分類が正しくありません。");
        }

        ValidateRevision(
            entry.Revision,
            entry.CreatedAt,
            entry.UpdatedAt);

        ValidateStrings(entry.Tags);

        if (entry.TemplateMemory is { } info && (entry.TemplateRegistrationId is null || entry.TemplateRegistrationId == Guid.Empty ||
            !Enum.IsDefined(info.Kind) || string.IsNullOrWhiteSpace(info.FieldId) ||
            info.TemplateVersion < 1 || !IsHash(info.CompatibilityHash) ||
            (info.Grant is { } grant && (entry.Status != MemoryStatus.Confirmed || !info.Supports(grant.Use) ||
                grant.ApprovedAt == default || grant.ExpiresAt <= grant.ApprovedAt))))
            throw new MemoryValidationException("テンプレート記憶の利用権限が正しくありません。");
    }

    private static bool IsHash(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);

    /// <summary>
    /// チェックポイントを検証する
    /// </summary>
    private static void ValidateCheckpoint(
        TaskCheckpoint checkpoint,
        MemoryScope expectedScope,
        HashSet<Guid> memoryIds)
    {
        if (checkpoint is null)
        {
            throw new MemoryValidationException(
                "チェックポイントが存在しません。");
        }

        ValidateScope(
            checkpoint.Scope,
            expectedScope);

        if (checkpoint.Id == Guid.Empty ||
            string.IsNullOrWhiteSpace(checkpoint.TaskId) ||
            string.IsNullOrWhiteSpace(checkpoint.TaskName) ||
            string.IsNullOrWhiteSpace(
                checkpoint.CurrentStage))
        {
            throw new MemoryValidationException(
                "チェックポイントが正しくありません。");
        }

        if (!Enum.IsDefined(checkpoint.Status) ||
            !Enum.IsDefined(checkpoint.Sensitivity))
        {
            throw new MemoryValidationException(
                "チェックポイントの分類が正しくありません。");
        }

        ValidateRevision(
            checkpoint.Revision,
            checkpoint.CreatedAt,
            checkpoint.UpdatedAt);

        ValidateStrings(checkpoint.CompletedSteps);

        ValidateStrings(checkpoint.PendingSteps);

        if (checkpoint.RelatedMemoryIds is null ||
            checkpoint.RelatedMemoryIds.Any(
                id => !memoryIds.Contains(id)))
        {
            throw new MemoryValidationException(
                "参照先のメモリが存在しません。");
        }

        if (checkpoint.CanResume &&
            string.IsNullOrWhiteSpace(
                checkpoint.NextAction))
        {
            throw new MemoryValidationException(
                "次回の作業内容が指定されていません。");
        }
    }

    /// <summary>
    /// メモリの所属範囲を検証する
    /// </summary>
    private static void ValidateScope(
        MemoryScope actual,
        MemoryScope expected)
    {
        if (actual != expected)
        {
            throw new MemoryValidationException(
                "メモリの所属範囲が一致しません。");
        }
    }

    /// <summary>
    /// 更新情報を検証する
    /// </summary>
    private static void ValidateRevision(
        int revision,
        DateTimeOffset createdAt,
        DateTimeOffset updatedAt)
    {
        if (revision < 1 ||
            createdAt == default ||
            updatedAt < createdAt)
        {
            throw new MemoryValidationException(
                "メモリの更新情報が正しくありません。");
        }
    }

    /// <summary>
    /// 文字列一覧を検証する
    /// </summary>
    private static void ValidateStrings(
        IReadOnlyList<string> values)
    {
        if (values is null ||
            values.Any(string.IsNullOrWhiteSpace))
        {
            throw new MemoryValidationException(
                "メモリの一覧情報が正しくありません。");
        }
    }
}
