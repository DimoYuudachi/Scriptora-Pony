using OjtAssistant.Core.Models.Memory;

namespace OjtAssistant.Core.Interfaces;

/// <summary>Reads the latest committed authorization state without falling back to an earlier snapshot.</summary>
public interface IMemoryAuthorizationStore
{
    Task<MemorySnapshot?> LoadCurrentAsync(MemoryScope scope, CancellationToken cancellationToken = default);
}
