using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Templates;

namespace OjtAssistant.Core.Interfaces;

public interface ITemplateRegistry
{
    IAsyncEnumerable<TemplateRegistration> ReadLatestAsync(MemoryScope scope,
        CancellationToken cancellationToken = default);

    Task<TemplateRegistration?> LoadAsync(MemoryScope scope, Guid templateId, int? version = null,
        CancellationToken cancellationToken = default);

    Task PublishAsync(TemplateVersion version, TemplateWorkbookBinding binding,
        CancellationToken cancellationToken = default);

    Task SaveBindingAsync(MemoryScope scope, Guid templateId, int expectedVersion, TemplateWorkbookBinding binding,
        CancellationToken cancellationToken = default);
}
