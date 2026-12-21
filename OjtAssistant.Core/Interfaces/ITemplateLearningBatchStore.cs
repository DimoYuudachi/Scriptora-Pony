using OjtAssistant.Core.Models.Memory;

namespace OjtAssistant.Core.Interfaces;

public interface ITemplateLearningBatchStore
{
    Task<TemplateLearningBatch?> LoadAsync(MemoryScope scope, string key, CancellationToken token);
    Task SaveAsync(MemoryScope scope, string key, TemplateLearningBatch batch, CancellationToken token);
}
