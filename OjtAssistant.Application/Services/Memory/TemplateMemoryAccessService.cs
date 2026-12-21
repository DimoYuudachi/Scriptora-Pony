using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.Generation;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Templates;

namespace OjtAssistant.Application.Services.Memory;

public sealed record TemplateReusableMemory(Guid Id, string FieldId, string Content, DateTimeOffset? ExpiresAt);

public sealed record TemplateMemoryReviewChoice(Guid EntryId, int ExpectedRevision, bool Approved,
    TemplateMemoryUse? PermittedUse = null, DateTimeOffset? ExpiresAt = null, string? FieldId = null);

public sealed record TemplatePendingReview(Guid Id, int Revision, string FieldName, IReadOnlyList<string> SheetNames,
    string Content, string? Evidence, TemplateMemoryKind Kind, string? SuggestedFieldId = null,
    IReadOnlyDictionary<string, string>? FieldChoices = null, bool NeedsComparison = false);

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
        TemplateVersion version, IReadOnlySet<string> targetFields, IReadOnlySet<string> historySheets,
        CancellationToken token)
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
        current = SelectHistory(current, request, version, historySheets);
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

    internal static MemorySnapshot SelectHistory(MemorySnapshot current, MemoryContextRequest request,
        TemplateVersion version, IReadOnlySet<string> historySheets)
    {
        var history = current.Analyses.Where(record => record.SourceId.StartsWith(
            TemplateHistoryMemoryService.ObservationPrefix, StringComparison.Ordinal) &&
            record.TemplateSource?.TemplateId == version.TemplateId && record.DocumentId == request.DocumentId).ToArray();
        var historyEntries = history.SelectMany(record => record.EntryIds).ToHashSet();
        var selectedEntries = current.Analyses.Where(record =>
            !record.SourceId.StartsWith(TemplateHistoryMemoryService.ObservationPrefix, StringComparison.Ordinal) ||
            (record.TemplateSource?.TemplateId == version.TemplateId && record.DocumentId == request.DocumentId &&
                historySheets.Contains(record.TemplateSource.SheetName)))
            .SelectMany(record => record.EntryIds).ToHashSet();
        return current with
        {
            Entries = current.Entries.Where(entry => !historyEntries.Contains(entry.Id) ||
                selectedEntries.Contains(entry.Id)).ToArray()
        };
    }

    public Task<MemorySnapshot> ReviewAsync(MemoryScope scope, Guid templateId, Guid entryId, int expectedRevision,
        bool approved, TemplateMemoryUse? permittedUse = null, DateTimeOffset? expiresAt = null,
        CancellationToken cancellationToken = default) =>
        ReviewAsync(scope, templateId, [new(entryId, expectedRevision, approved, permittedUse, expiresAt)], cancellationToken);

    public async Task<MemorySnapshot> ReviewAsync(MemoryScope scope, Guid templateId,
        IReadOnlyList<TemplateMemoryReviewChoice> choices, CancellationToken cancellationToken = default)
    {
        var byId = choices.ToDictionary(choice => choice.EntryId);
        var version = await GetVersionAsync(scope, templateId, cancellationToken);
        var compatible = TemplateMemoryCompatibility.Fields(version);

        for (int attempt = 0; ; attempt++)
        {
            if (store is not IMemoryAuthorizationStore authority)
                throw new InvalidOperationException("An authoritative authorization snapshot is required.");
            var snapshot = await authority.LoadCurrentAsync(scope, cancellationToken) ?? throw new KeyNotFoundException();
            if (snapshot.Scope != scope)
                throw new UnauthorizedAccessException("Memory ownership mismatch.");
            var next = ApplyReviews(snapshot, templateId, byId, compatible);
            if (ReferenceEquals(next, snapshot)) return snapshot;
            try
            {
                return await store.SaveAsync(next, snapshot.Version, "Review template memory and its reuse permission", cancellationToken);
            }
            catch (MemoryConcurrencyException) when (attempt < 4) { }
        }
    }

    internal static MemorySnapshot ApplyReviews(MemorySnapshot snapshot, Guid templateId,
        IReadOnlyDictionary<Guid, TemplateMemoryReviewChoice> byId, IReadOnlyDictionary<string, string> compatible)
    {
        var entries = snapshot.Entries.Where(item => item.TemplateRegistrationId == templateId && byId.ContainsKey(item.Id))
            .ToDictionary(item => item.Id);
        if (entries.Count != byId.Count) throw new KeyNotFoundException("Template memory was not found.");
        var now = DateTimeOffset.UtcNow;
        var updates = new Dictionary<Guid, MemoryEntry>();
        foreach (var (id, choice) in byId)
        {
            var entry = entries[id];
            var updated = ApplyReview(entry, choice, compatible, now);
            if (!ReferenceEquals(entry, updated)) updates.Add(id, updated);
        }
        return updates.Count == 0 ? snapshot : snapshot with
        {
            Entries = snapshot.Entries.Select(item => updates.GetValueOrDefault(item.Id, item)).ToArray()
        };
    }

    private static MemoryEntry ApplyReview(MemoryEntry entry, TemplateMemoryReviewChoice choice,
        IReadOnlyDictionary<string, string> compatible, DateTimeOffset now)
    {
        var (_, expectedRevision, approved, permittedUse, expiresAt, fieldId) = choice;
        if ((!approved && permittedUse is not null) || (expiresAt is not null && permittedUse is null))
            throw new ArgumentException("A reuse grant requires an approved entry and explicit permission.");
        var info = entry.TemplateMemory ?? throw new InvalidOperationException("Missing template memory classification.");
        if (fieldId is not null && fieldId != info.FieldId)
            throw new InvalidOperationException("The reviewed template field has changed.");
        if (entry.Revision != expectedRevision || entry.Status == MemoryStatus.Archived)
            throw new InvalidOperationException("The reviewed memory has changed.");
        if (permittedUse is { } use && (!info.Supports(use) ||
            compatible.GetValueOrDefault(info.FieldId) != info.CompatibilityHash))
            throw new InvalidOperationException("The memory is not compatible with this requested use.");
        if (expiresAt <= now)
            throw new ArgumentOutOfRangeException(nameof(choice));
        var status = approved ? MemoryStatus.Confirmed : MemoryStatus.Rejected;
        if (entry.Status == status && info.Grant?.Use == permittedUse && info.Grant?.ExpiresAt == expiresAt)
            return entry;
        return entry with
        {
            Status = status, UpdatedAt = now, Revision = checked(entry.Revision + 1),
            TemplateMemory = info with { Grant = permittedUse is { } purpose ? new(purpose, now, expiresAt) : null }
        };
    }

    private async Task<TemplateVersion> GetVersionAsync(MemoryScope scope, Guid templateId, CancellationToken token) =>
        (await templates.LoadAsync(scope, templateId, cancellationToken: token))?.Version
        ?? throw new KeyNotFoundException("The approved template was not found.");
}
