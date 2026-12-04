using OjtAssistant.Core.Models.Memory;

namespace OjtAssistant.Infrastructure.Storage.Memory;

/// <summary>
/// 保存用のメモリバージョン
/// </summary>
internal sealed record StoredMemoryVersion
{
    public string? SnapshotHash { get; init; }
    public required MemorySnapshot Snapshot
    {
        get;
        init;
    }

    public required MemoryVersionInfo VersionInfo
    {
        get;
        init;
    }
}
