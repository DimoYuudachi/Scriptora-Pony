using OjtAssistant.Core.Models.Memory;

namespace OjtAssistant.Infrastructure.Storage.Memory;

/// <summary>
/// メモリ保存先のパスを管理する
/// </summary>
internal sealed class MemoryPathResolver
{
    private readonly string _rootDirectory;

    public MemoryPathResolver(
        MemoryStorageOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        ArgumentException.ThrowIfNullOrWhiteSpace(
            options.RootDirectory);

        _rootDirectory =
            Path.GetFullPath(options.RootDirectory);
    }

    public string GetScopeDirectory(
        MemoryScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);

        // Windowsの予約名を回避するため接頭辞を付与する
        var path = Path.GetFullPath(
            Path.Combine(
                _rootDirectory,
                $"user-{scope.UserId}",
                $"workspace-{scope.WorkspaceId}"));

        var relative = Path.GetRelativePath(
            _rootDirectory, path);

        if (Path.IsPathRooted(relative) ||
            relative == ".." ||
            relative.StartsWith(
                $"..{Path.DirectorySeparatorChar}",
                StringComparison.Ordinal))
        {
            throw new UnauthorizedAccessException(
                "許可されていない保存先です。");
        }

        return path;
    }

    public string GetVersionPath(
        MemoryScope scope,
        long version)
    {
        if (version <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(version));
        }

        return Path.Combine(
            GetScopeDirectory(scope),
            $"version-{version:D20}.json");
    }

    public string GetLockPath(MemoryScope scope)
    {
        return Path.Combine(
            GetScopeDirectory(scope),
            ".memory.lock");
    }
}
