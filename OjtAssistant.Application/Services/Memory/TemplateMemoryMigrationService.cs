using OjtAssistant.Application.Services.Generation;
using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Templates;

namespace OjtAssistant.Application.Services.Memory;

public sealed record LegacyMemorySelection(string SourceId, string ContentHash, int SourceRevision,
    Guid EntryId, int EntryRevision, string FieldId, TemplateMemoryKind Kind);

public sealed record TemplateMemoryMigrationPlan(MemoryScope Scope, Guid BatchId, Guid TemplateId,
    int TemplateVersion, string DocumentId, IReadOnlyList<LegacyMemorySelection> Selections);

public sealed record TemplateMemoryMigrationPreview(int Eligible, int AlreadyMigrated, IReadOnlyList<string> Issues);

public sealed class TemplateMemoryMigrationService(IMemoryStore store, ITemplateRegistry templates)
{
    public async Task<TemplateMemoryMigrationPreview> PreviewAsync(TemplateMemoryMigrationPlan plan,
        CancellationToken cancellationToken = default)
    {
        var version = await LoadTemplateAsync(plan, cancellationToken);
        var snapshot = await LoadAsync(plan.Scope, cancellationToken);
        return Prepare(snapshot, version, plan, materialize: false).Preview;
    }

    public async Task<MemorySnapshot> ApplyAsync(TemplateMemoryMigrationPlan plan,
        CancellationToken cancellationToken = default)
    {
        for (int attempt = 0; ; attempt++)
        {
            var version = await LoadTemplateAsync(plan, cancellationToken);
            var snapshot = await LoadAsync(plan.Scope, cancellationToken);
            var (preview, entries, records) = Prepare(snapshot, version, plan, materialize: true);
            if (preview.Issues.Count != 0)
                throw new InvalidOperationException("The migration plan contains conflicts. Preview it again before applying.");
            if (entries.Length == 0)
                return snapshot;

            try
            {
                return await store.SaveAsync(snapshot with
                {
                    Entries = snapshot.Entries.Concat(entries).ToArray(),
                    Analyses = snapshot.Analyses.Concat(records).ToArray()
                }, snapshot.Version, "Copy reviewed legacy memory into template scope", cancellationToken);
            }
            catch (MemoryConcurrencyException) when (attempt < 4) { }
        }
    }

    public async Task<MemorySnapshot> RollbackAsync(MemoryScope scope, Guid templateId, Guid batchId,
        CancellationToken cancellationToken = default)
    {
        if (templateId == Guid.Empty || batchId == Guid.Empty)
            throw new ArgumentException("A template and migration batch are required.");

        for (int attempt = 0; ; attempt++)
        {
            var snapshot = await LoadAsync(scope, cancellationToken);
            var records = snapshot.Analyses.Where(record =>
                record.Migration is { } link && link.TemplateId == templateId && link.BatchId == batchId).ToArray();
            if (records.Length == 0)
                return snapshot;

            var ids = records.SelectMany(record => record.EntryIds).ToHashSet();
            var sources = records.Select(record => record.SourceId).ToHashSet(StringComparer.Ordinal);
            var now = DateTimeOffset.UtcNow;
            var edited = snapshot.Entries.Where(entry => ids.Contains(entry.Id) && entry.Revision > 1)
                .ToDictionary(entry => entry.Id, entry => sources.Contains(entry.SourceReference ?? "")
                    ? entry with { SourceReference = null, UpdatedAt = now, Revision = checked(entry.Revision + 1) } : entry);
            var next = SourceMemoryLearningService.ApplySources(snapshot, [], sources);
            var surviving = next.Entries.Select(entry => entry.Id).ToHashSet();
            var restored = next.Entries.Select(entry => edited.GetValueOrDefault(entry.Id) ?? entry)
                .Concat(edited.Values.Where(entry => !surviving.Contains(entry.Id))).ToArray();
            try
            {
                return await store.SaveAsync(next with { Entries = restored }, snapshot.Version,
                    "Undo approved template memory migration links", cancellationToken);
            }
            catch (MemoryConcurrencyException) when (attempt < 4) { }
        }
    }

    private static (TemplateMemoryMigrationPreview Preview, MemoryEntry[] Entries, MemoryAnalysisRecord[] Records)
        Prepare(MemorySnapshot snapshot, TemplateRegistration approved, TemplateMemoryMigrationPlan plan, bool materialize)
    {
        var version = approved.Version;
        var fields = TemplateMemoryCompatibility.Fields(version);
        var bound = approved.Bindings.Where(binding => binding.DocumentId == plan.DocumentId)
            .SelectMany(binding => binding.Target.Fields.Where(field => field.Value.State == FieldBindingState.Bound)
                .Select(field => field.Key)).ToHashSet(StringComparer.Ordinal);
        var entriesById = snapshot.Entries.ToDictionary(entry => entry.Id);
        var analyses = snapshot.Analyses.ToDictionary(record => record.SourceId, StringComparer.Ordinal);
        var entries = new List<MemoryEntry>();
        var records = new List<MemoryAnalysisRecord>();
        var issues = new List<string>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        int existing = 0, eligible = 0;
        string prefix = $"report:{plan.DocumentId}:";

        foreach (var selection in plan.Selections)
        {
            string key = "migration:v1:" + TemplateMemoryCompatibility.Hash(new
            {
                plan.TemplateId, plan.DocumentId, selection.SourceId, selection.EntryId, selection.FieldId
            });
            if (!keys.Add(key))
            {
                issues.Add($"Duplicate selection for entry {selection.EntryId:D}.");
                continue;
            }
            if (!Enum.IsDefined(selection.Kind) || !bound.Contains(selection.FieldId) ||
                !fields.TryGetValue(selection.FieldId, out var compatibility) ||
                !selection.SourceId.StartsWith(prefix, StringComparison.Ordinal) ||
                !WeeklyReportLearner.IsWeeklySheet(selection.SourceId[prefix.Length..]) ||
                !analyses.TryGetValue(selection.SourceId, out var prior) || prior.DocumentId != plan.DocumentId ||
                prior.TemplateSource is not null || prior.Migration is not null ||
                prior.ContentHash != selection.ContentHash || prior.Revision != selection.SourceRevision ||
                !prior.EntryIds.Contains(selection.EntryId) || !entriesById.TryGetValue(selection.EntryId, out var legacy) ||
                legacy.TemplateRegistrationId is not null || legacy.DocumentId != plan.DocumentId ||
                legacy.Revision != selection.EntryRevision || legacy.Status != MemoryStatus.Confirmed)
            {
                issues.Add($"Missing, changed, unconfirmed or unbound legacy entry {selection.EntryId:D}.");
                continue;
            }

            if (analyses.TryGetValue(key, out var migrated))
            {
                if (migrated.Migration is { } link && link.LegacyContentHash == prior.ContentHash &&
                    link.LegacySourceRevision == prior.Revision && link.LegacyEntryRevision == legacy.Revision &&
                    migrated.EntryIds.Count == 1 && entriesById[migrated.EntryIds[0]].TemplateMemory is { } info &&
                    info.Kind == selection.Kind && info.CompatibilityHash == compatibility)
                    existing++;
                else
                    issues.Add($"Migration for entry {selection.EntryId:D} conflicts with a previous reviewed mapping.");
                continue;
            }

            eligible++;
            if (!materialize)
                continue;
            var now = DateTimeOffset.UtcNow;
            var copy = legacy with
            {
                Id = Guid.NewGuid(), Category = TemplateMemoryCompatibility.Category(selection.Kind),
                Status = MemoryStatus.PendingReview, SourceReference = key, TemplateRegistrationId = plan.TemplateId,
                TemplateMemory = new TemplateMemoryInfo(selection.Kind, selection.FieldId, version.Number, compatibility),
                Revision = 1, CreatedAt = now, UpdatedAt = now
            };
            entries.Add(copy);
            records.Add(new MemoryAnalysisRecord
            {
                SourceId = key, ContentHash = TemplateMemoryCompatibility.Hash(new { prior.ContentHash,
                    SourceRevision = prior.Revision, legacy.Id, EntryRevision = legacy.Revision, selection.Kind, compatibility }),
                AnalyzerVersion = "migration-v1", DocumentId = plan.DocumentId, RecordDate = legacy.RecordDate,
                EntryIds = [copy.Id], UpdatedAt = now,
                Migration = new MemoryMigrationLink(plan.BatchId, plan.TemplateId, legacy.Id, prior.SourceId,
                    prior.ContentHash, prior.Revision, legacy.Revision)
            });
        }
        return (new TemplateMemoryMigrationPreview(eligible, existing, issues.AsReadOnly()),
            entries.ToArray(), records.ToArray());
    }

    private async Task<TemplateRegistration> LoadTemplateAsync(TemplateMemoryMigrationPlan plan, CancellationToken token)
    {
        if (plan.BatchId == Guid.Empty || plan.TemplateId == Guid.Empty || plan.TemplateVersion < 1)
            throw new ArgumentException("A migration batch and approved template version are required.");
        ArgumentException.ThrowIfNullOrWhiteSpace(plan.DocumentId);
        var approved = await templates.LoadAsync(plan.Scope, plan.TemplateId, cancellationToken: token);
        if (approved is null || approved.Version.Number != plan.TemplateVersion ||
            !approved.Bindings.Any(binding => binding.DocumentId == plan.DocumentId))
            throw new InvalidOperationException("The destination template and document must be explicitly bound.");
        return approved;
    }

    private async Task<MemorySnapshot> LoadAsync(MemoryScope scope, CancellationToken token)
    {
        var snapshot = await store.LoadAsync(scope, token) ?? MemorySnapshot.CreateEmpty(scope);
        return snapshot.Scope == scope ? snapshot : throw new UnauthorizedAccessException("Memory ownership mismatch.");
    }
}
