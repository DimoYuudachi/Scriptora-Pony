using System.Globalization;
using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Validation;

namespace OjtAssistant.Infrastructure.Storage.Memory;

/// <summary>
/// JSON形式のメモリストレージ
/// </summary>
public sealed class JsonMemoryStore
    : IMemoryStore, IMemoryVersionStore, IMemoryAnalysisLock, IMemoryAuthorizationStore
{
    private const int RetainedVersions = 20;
    private readonly MemoryPathResolver _paths;

    private readonly MemorySnapshotValidator _validator =
        new();

    private readonly TimeSpan _lockTimeout;

    public JsonMemoryStore(
        MemoryStorageOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (options.LockTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options.LockTimeout));
        }

        _paths = new MemoryPathResolver(options);

        _lockTimeout = options.LockTimeout;
    }

    /// <summary>
    /// 最新のメモリを読み込む
    /// </summary>
    public async Task<MemorySnapshot?> LoadAsync(
        MemoryScope scope,
        CancellationToken cancellationToken = default)
    {
        Exception? failure = null;
        foreach (var version in GetVersionNumbers(scope).OrderDescending())
        {
            cancellationToken.ThrowIfCancellationRequested();
            try { var loaded = await LoadVersionAsync(scope, version, cancellationToken); if (loaded is not null) return loaded; }
            catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidDataException or MemoryValidationException)
            {
                // Retain damaged files for diagnosis; a complete immutable predecessor is safe to read.
                failure = ex;
                System.Diagnostics.Trace.TraceError("Memory version {0} could not be read ({1}).", version, ex.GetType().Name);
            }
        }
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        return null;
    }

    public async Task<MemorySnapshot?> LoadCurrentAsync(MemoryScope scope, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        long latest = GetLatestVersion(scope);
        if (latest == 0)
            return null;
        try
        {
            return await LoadVersionAsync(scope, latest, cancellationToken)
                ?? throw new InvalidDataException("The current authorization snapshot is missing.");
        }
        catch (Exception exception) when (exception is System.Text.Json.JsonException or MemoryValidationException)
        {
            throw new InvalidDataException("The current authorization snapshot cannot be verified.", exception);
        }
    }

    /// <summary>
    /// 新しいバージョンとして保存する
    /// </summary>
    public async Task<MemorySnapshot> SaveAsync(
        MemorySnapshot snapshot,
        long expectedVersion,
        string changeSummary,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        ArgumentNullException.ThrowIfNull(changeSummary);

        // 呼び出し元のコレクションから分離する
        snapshot = MemoryJsonSerializer
            .Deserialize<MemorySnapshot>(
                MemoryJsonSerializer.Serialize(snapshot));

        _validator.Validate(snapshot);

        if (expectedVersion < 0 ||
            snapshot.Version != expectedVersion)
        {
            throw new ArgumentException(
                "保存対象のバージョンが一致しません。",
                nameof(expectedVersion));
        }

        await using var fileLock =
            await MemoryFileLock.AcquireAsync(
                _paths.GetLockPath(snapshot.Scope),
                _lockTimeout,
                cancellationToken);

        var actualVersion = (await LoadAsync(snapshot.Scope, cancellationToken))?.Version ?? 0;

        EnsureExpectedVersion(
            expectedVersion, actualVersion);

        var latestVersion = GetLatestVersion(snapshot.Scope);
        return await CommitAsync(
            actualVersion == latestVersion ? snapshot : ClearTemplateGrants(snapshot),
            latestVersion,
            changeSummary,
            actualVersion,
            restoredFromVersion: null,
            cancellationToken);
    }

    /// <summary>
    /// 保存済みバージョンの一覧を取得する
    /// </summary>
    public async Task<IReadOnlyList<MemoryVersionInfo>>
        GetVersionsAsync(
            MemoryScope scope,
            CancellationToken cancellationToken = default)
    {
        var results =
            new List<MemoryVersionInfo>();

        foreach (var version in GetVersionNumbers(scope)
                     .OrderByDescending(x => x))
        {
            cancellationToken
                .ThrowIfCancellationRequested();

            try { results.Add((await ReadStoredVersionAsync(scope, version, cancellationToken)).VersionInfo); }
            catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidDataException or MemoryValidationException)
            { System.Diagnostics.Trace.TraceError("Memory version {0} is damaged ({1}).", version, ex.GetType().Name); }
        }

        return results.AsReadOnly();
    }

    /// <summary>
    /// 指定されたバージョンを読み込む
    /// </summary>
    public async Task<MemorySnapshot?> LoadVersionAsync(
        MemoryScope scope,
        long version,
        CancellationToken cancellationToken = default)
    {
        cancellationToken
            .ThrowIfCancellationRequested();

        var path =
            _paths.GetVersionPath(scope, version);

        if (!File.Exists(path))
        {
            return null;
        }

        var stored = await ReadStoredVersionAsync(
            scope,
            version,
            cancellationToken);

        return stored.Snapshot;
    }

    /// <summary>
    /// 過去のメモリを新しいバージョンとして復元する
    /// </summary>
    public async Task<MemorySnapshot> RestoreAsync(
        MemoryScope scope,
        long sourceVersion,
        long expectedCurrentVersion,
        CancellationToken cancellationToken = default)
    {
        if (sourceVersion <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(sourceVersion));
        }

        await using var fileLock =
            await MemoryFileLock.AcquireAsync(
                _paths.GetLockPath(scope),
                _lockTimeout,
                cancellationToken);

        var actualVersion = (await LoadAsync(scope, cancellationToken))?.Version ?? 0;

        EnsureExpectedVersion(
            expectedCurrentVersion,
            actualVersion);

        var source = await LoadVersionAsync(
            scope,
            sourceVersion,
            cancellationToken)
            ?? throw new FileNotFoundException(
                "復元対象のバージョンが存在しません。");

        return await CommitAsync(
            ClearTemplateGrants(source),
            GetLatestVersion(scope),
            $"バージョン{sourceVersion}から復元",
            actualVersion,
            sourceVersion,
            cancellationToken);
    }

    private static MemorySnapshot ClearTemplateGrants(MemorySnapshot snapshot)
    {
        if (!snapshot.Entries.Any(entry => entry.TemplateMemory?.Grant is not null))
            return snapshot;

        var now = DateTimeOffset.UtcNow;
        return snapshot with
        {
            Entries = snapshot.Entries.Select(entry => entry.TemplateMemory is { Grant: not null } info
                ? entry with { TemplateMemory = info with { Grant = null }, Revision = checked(entry.Revision + 1), UpdatedAt = now }
                : entry).ToArray()
        };
    }

    /// <summary>
    /// 新しいバージョンを確定する
    /// </summary>
    private async Task<MemorySnapshot> CommitAsync(
        MemorySnapshot snapshot,
        long currentVersion,
        string changeSummary,
        long previousValidVersion,
        long? restoredFromVersion,
        CancellationToken cancellationToken)
    {
        var nextVersion =
            checked(currentVersion + 1);

        var now = DateTimeOffset.UtcNow;

        var nextSnapshot = snapshot with
        {
            SchemaVersion = snapshot.Entries.Any(entry => entry.TemplateMemory is not null) ||
                snapshot.Analyses.Any(analysis => analysis.TemplateSource is not null || analysis.Migration is not null) ||
                snapshot.SourceObservations.Keys.Any(key => key.StartsWith("template-memory:", StringComparison.Ordinal)) ||
                snapshot.AnalyzedSourceObservations.Keys.Any(key => key.StartsWith("template-memory:", StringComparison.Ordinal))
                    ? MemorySnapshot.CurrentSchemaVersion : MemorySnapshot.LegacySchemaVersion,
            Version = nextVersion,
            UpdatedAt = now
        };

        _validator.Validate(nextSnapshot);

        var stored = new StoredMemoryVersion
        {
            Snapshot = nextSnapshot,
            SnapshotHash = SnapshotHash(nextSnapshot),

            VersionInfo = new MemoryVersionInfo
            {
                Scope = nextSnapshot.Scope,

                Version = nextVersion,

                SavedAt = now,

                EntryCount =
                    nextSnapshot.Entries.Count,

                CheckpointCount =
                    nextSnapshot.Checkpoints.Count,

                ChangeSummary = changeSummary,

                RestoredFromVersion =
                    restoredFromVersion
            }
        };

        var path = _paths.GetVersionPath(
            snapshot.Scope,
            nextVersion);

        var json =
            MemoryJsonSerializer.Serialize(stored);

        await AtomicFileWriter.WriteNewAsync(
            path,
            json,
            cancellationToken);

        foreach (var version in GetVersionNumbers(snapshot.Scope).OrderDescending().Skip(RetainedVersions))
        {
            if (version == previousValidVersion) continue;
            try { File.Delete(_paths.GetVersionPath(snapshot.Scope, version)); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.TraceWarning("Memory version cleanup failed ({0}).", exception.GetType().Name);
            }
        }

        return nextSnapshot;
    }

    /// <summary>
    /// 保存済みデータを読み込み、整合性を検証する
    /// </summary>
    private async Task<StoredMemoryVersion>
        ReadStoredVersionAsync(
            MemoryScope scope,
            long version,
            CancellationToken cancellationToken)
    {
        var path =
            _paths.GetVersionPath(scope, version);

        var json = await File.ReadAllTextAsync(
            path,
            cancellationToken);

        var stored =
            MemoryJsonSerializer
                .Deserialize<StoredMemoryVersion>(json);

        if (stored.Snapshot is null ||
            stored.VersionInfo is null)
        {
            throw new InvalidDataException(
                "保存データの構造が正しくありません。");
        }

        if (stored.Snapshot.SchemaVersion > MemorySnapshot.CurrentSchemaVersion)
            throw new NotSupportedException("このバージョンの記憶は、新しいアプリで保存されています。");
        using (var document = System.Text.Json.JsonDocument.Parse(json))
            if (stored.SnapshotHash is not null && stored.SnapshotHash != HashJson(document.RootElement.GetProperty("snapshot").GetRawText()))
                throw new InvalidDataException("記憶ファイルの内容が変更されています。");
        _validator.Validate(stored.Snapshot);

        if (stored.Snapshot.Scope != scope ||
            stored.VersionInfo.Scope != scope ||
            stored.Snapshot.Version != version ||
            stored.VersionInfo.Version != version ||
            stored.VersionInfo.EntryCount !=
                stored.Snapshot.Entries.Count ||
            stored.VersionInfo.CheckpointCount !=
                stored.Snapshot.Checkpoints.Count)
        {
            throw new InvalidDataException(
                "保存データの整合性が確認できません。");
        }

        return stored;
    }

    private static string SnapshotHash(MemorySnapshot snapshot) => HashJson(MemoryJsonSerializer.Serialize(snapshot));
    private static string HashJson(string json)
    {
        using var document = System.Text.Json.JsonDocument.Parse(json);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(document.RootElement)));
    }

    public async Task<IAsyncDisposable> AcquireAnalysisLockAsync(MemoryScope scope, string sourceId, CancellationToken cancellationToken = default)
    {
        var key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(sourceId)));
        return await MemoryFileLock.AcquireAsync(Path.Combine(_paths.GetScopeDirectory(scope), $".analysis-{key}.lock"),
            TimeSpan.FromMinutes(10), cancellationToken);
    }

    /// <summary>
    /// 最新バージョン番号を取得する
    /// </summary>
    private long GetLatestVersion(
        MemoryScope scope)
    {
        return GetVersionNumbers(scope)
            .DefaultIfEmpty(0)
            .Max();
    }

    /// <summary>
    /// 保存済みバージョン番号を列挙する
    /// </summary>
    private IEnumerable<long> GetVersionNumbers(
        MemoryScope scope)
    {
        var directory =
            _paths.GetScopeDirectory(scope);

        if (!Directory.Exists(directory))
        {
            yield break;
        }

        foreach (var path in Directory.EnumerateFiles(
                     directory,
                     "version-*.json"))
        {
            var name =
                Path.GetFileNameWithoutExtension(path);

            var number = name["version-".Length..];

            if (number.Length == 20 &&
                long.TryParse(
                    number,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var version) &&
                version > 0)
            {
                yield return version;
            }
        }
    }

    /// <summary>
    /// 同時更新による競合を検証する
    /// </summary>
    private static void EnsureExpectedVersion(
        long expectedVersion,
        long actualVersion)
    {
        if (expectedVersion != actualVersion)
        {
            throw new MemoryConcurrencyException(
                expectedVersion,
                actualVersion);
        }
    }
}
