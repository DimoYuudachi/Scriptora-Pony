using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.Generation;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Templates;

namespace OjtAssistant.Application.Services.Memory;

public sealed record TemplateReusableMemory(Guid Id, string FieldId, string Content, DateTimeOffset? ExpiresAt);

public sealed class TemplateMemoryAccessService(IMemoryStore store, ITemplateRegistry templates, MemoryRetriever retriever)
{
    public async Task<IReadOnlyList<TemplateReusableMemory>> ReadAsync(MemoryContextRequest request, Guid templateId,
        TemplateMemoryUse use, CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(use))
            throw new ArgumentOutOfRangeException(nameof(use));
        var version = await GetVersionAsync(request.Scope, templateId, cancellationToken);
        if (store is not IMemoryAuthorizationStore authority)
            return [];
        MemorySnapshot? current;
        try { current = await authority.LoadCurrentAsync(request.Scope, cancellationToken); }
        catch (Exception exception) when (exception is IOException or InvalidDataException or
            UnauthorizedAccessException or NotSupportedException)
        {
            return [];
        }
        if (current is null)
            return [];
        var entries = await retriever.RetrieveTemplateAsync(request with
        {
            TemplateRegistrationId = templateId,
            IncludeCheckpoint = false, IncludeSharedMemory = false
        }, use, TemplateMemoryCompatibility.Fields(version), current, cancellationToken);
        return entries.Select(entry => new TemplateReusableMemory(entry.Id, entry.TemplateMemory!.FieldId,
            entry.Content, entry.TemplateMemory.Grant!.ExpiresAt)).ToArray();
    }

    internal async Task<IReadOnlyList<TemplateMemoryReference>> ReadForGenerationAsync(MemoryContextRequest request,
        TemplateVersion version, IReadOnlySet<string> targetFields, CancellationToken token)
    {
        if (store is not IMemoryAuthorizationStore authority)
            return [];
        MemorySnapshot? current;
        try { current = await authority.LoadCurrentAsync(request.Scope, token); }
        catch (Exception exception) when (exception is IOException or InvalidDataException or
            UnauthorizedAccessException or NotSupportedException)
        {
            return [];
        }
        if (current is null)
            return [];
        if (version.Scope != request.Scope || current.Scope != request.Scope)
            throw new UnauthorizedAccessException("Memory ownership mismatch.");
        request = request with { TemplateRegistrationId = version.TemplateId, IncludeSharedMemory = false,
            IncludeCheckpoint = false };
        var fields = TemplateMemoryCompatibility.Fields(version).Where(pair => targetFields.Contains(pair.Key)).ToDictionary();
        var references = new List<TemplateMemoryReference>();
        foreach (var use in Enum.GetValues<TemplateMemoryUse>())
        {
            var entries = await retriever.RetrieveTemplateAsync(request, use, fields, current, token);
            references.AddRange(entries.Select(entry => new TemplateMemoryReference(entry.Id, entry.TemplateMemory!.FieldId,
                use, entry.Content, entry.TemplateMemory.Grant!.ApprovedAt, entry.TemplateMemory.Grant.ExpiresAt, entry.Revision)));
        }
        return references.OrderBy(reference => reference.Id).ThenBy(reference => reference.Use).ToArray();
    }

    public async Task<MemorySnapshot> ReviewAsync(MemoryScope scope, Guid templateId, Guid entryId, int expectedRevision,
        bool approved, TemplateMemoryUse? permittedUse = null, DateTimeOffset? expiresAt = null,
        CancellationToken cancellationToken = default)
    {
        var version = await GetVersionAsync(scope, templateId, cancellationToken);
        var compatible = TemplateMemoryCompatibility.Fields(version);
        if ((!approved && permittedUse is not null) || (expiresAt is not null && permittedUse is null))
            throw new ArgumentException("A reuse grant requires an approved entry and explicit permission.");

        for (int attempt = 0; ; attempt++)
        {
            if (store is not IMemoryAuthorizationStore authority)
                throw new InvalidOperationException("An authoritative authorization snapshot is required.");
            var snapshot = await authority.LoadCurrentAsync(scope, cancellationToken) ?? throw new KeyNotFoundException();
            if (snapshot.Scope != scope)
                throw new UnauthorizedAccessException("Memory ownership mismatch.");
            var entry = snapshot.Entries.SingleOrDefault(item => item.Id == entryId && item.TemplateRegistrationId == templateId)
                ?? throw new KeyNotFoundException("Template memory was not found.");
            var info = entry.TemplateMemory ?? throw new InvalidOperationException("Missing template memory classification.");
            if (entry.Revision != expectedRevision || entry.Status == MemoryStatus.Archived)
                throw new InvalidOperationException("The reviewed memory has changed.");
            if (permittedUse is { } use && (!info.Supports(use) ||
                compatible.GetValueOrDefault(info.FieldId) != info.CompatibilityHash))
                throw new InvalidOperationException("The memory is not compatible with this requested use.");

            var now = DateTimeOffset.UtcNow;
            if (expiresAt <= now)
                throw new ArgumentOutOfRangeException(nameof(expiresAt));
            var status = approved ? MemoryStatus.Confirmed : MemoryStatus.Rejected;
            if (entry.Status == status && info.Grant?.Use == permittedUse && info.Grant?.ExpiresAt == expiresAt)
                return snapshot;
            var updated = entry with
            {
                Status = status, UpdatedAt = now, Revision = checked(entry.Revision + 1),
                TemplateMemory = info with { Grant = permittedUse is { } purpose ? new(purpose, now, expiresAt) : null }
            };
            try
            {
                return await store.SaveAsync(snapshot with
                {
                    Entries = snapshot.Entries.Select(item => item.Id == entryId ? updated : item).ToArray()
                }, snapshot.Version, "Review template memory and its reuse permission", cancellationToken);
            }
            catch (MemoryConcurrencyException) when (attempt < 4) { }
        }
    }

    private async Task<TemplateVersion> GetVersionAsync(MemoryScope scope, Guid templateId, CancellationToken token) =>
        (await templates.LoadAsync(scope, templateId, cancellationToken: token))?.Version
        ?? throw new KeyNotFoundException("The approved template was not found.");
}
