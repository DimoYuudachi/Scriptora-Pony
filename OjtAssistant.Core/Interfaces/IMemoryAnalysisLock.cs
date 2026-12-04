using OjtAssistant.Core.Models.Memory;

namespace OjtAssistant.Core.Interfaces;

public interface IMemoryAnalysisLock
{
    Task<IAsyncDisposable> AcquireAnalysisLockAsync(MemoryScope scope, string sourceId, CancellationToken cancellationToken = default);
}
