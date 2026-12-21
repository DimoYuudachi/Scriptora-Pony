using System.Security.Cryptography;
using System.Text.Json;
using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Workflow;

namespace OjtAssistant.Application.Services.Memory;

/// <summary>Commits source fingerprints and learned entries in the same version. Failed work is never marked complete.</summary>
public sealed class SourceMemoryLearningService(IMemoryStore store, IMemoryExtractor extractor, MemoryCandidateValidator validator)
{
    public Task<MemorySnapshot> LearnAsync(WorkflowCheckpoint checkpoint, IReadOnlyList<string> instructions,
        string sourceId, string? documentId = null, DateOnly? recordDate = null, string? structuralHash = null,
        bool confirm = false, CancellationToken cancellationToken = default) =>
        LearnCoreAsync(checkpoint, instructions, sourceId, documentId, recordDate, structuralHash, confirm, null, cancellationToken);

    internal sealed record ReportInput(WorkflowCheckpoint Checkpoint, string SourceId, string DocumentId,
        DateOnly Date, string Fingerprint);

    internal async Task LearnReportsAsync(IReadOnlyList<ReportInput> reports, CancellationToken cancellationToken)
    {
        MemoryExtractionResult[]? results = null;
        if (reports.Count > 1 && extractor is AiMemoryExtractor batchExtractor)
        {
            try
            {
                results = (await batchExtractor.ExtractReportsAsync(reports.Select(report => new MemoryExtractionRequest
                {
                    Scope = report.Checkpoint.Draft.Scope, Checkpoint = report.Checkpoint
                }).ToArray(), cancellationToken))?.ToArray();
            }
            catch (Exception exception) when (exception is InvalidDataException or JsonException)
            {
                // A malformed batch can be retried source by source without committing partial AI output.
                OjtAssistant.Core.Models.AI.AiMetrics.Retries.Add(1);
            }
        }

        for (var index = 0; index < reports.Count; index++)
        {
            var report = reports[index];
            await LearnCoreAsync(report.Checkpoint, [], report.SourceId, report.DocumentId, report.Date,
                report.Fingerprint, true, results?[index], cancellationToken);
        }
    }

    private async Task<MemorySnapshot> LearnCoreAsync(WorkflowCheckpoint checkpoint, IReadOnlyList<string> instructions,
        string sourceId, string? documentId, DateOnly? recordDate, string? structuralHash,
        bool confirm, MemoryExtractionResult? precomputed, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);
        var scope = checkpoint.Draft.Scope;
        await using var lease = await AcquireAsync(scope, sourceId, cancellationToken);
        var fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new {
            Version = AiMemoryExtractor.AnalysisVersion, structuralHash, documentId, recordDate, confirm,
            Fields = checkpoint.ApprovedFields.OrderBy(field => field.FieldId, StringComparer.Ordinal)
                .ThenBy(field => field.Position.Row).ThenBy(field => field.Position.Column)
                .Select(field => new { field.FieldId, field.Value, field.Position }), Instructions = instructions
        })));
        var snapshot = await store.LoadAsync(scope, cancellationToken) ?? MemorySnapshot.CreateEmpty(scope);
        if (snapshot.Scope != scope) throw new UnauthorizedAccessException("記憶の所属範囲が一致しません。");
        if (snapshot.Analyses.Any(record => record.SourceId == sourceId && record.ContentHash == fingerprint)) return snapshot;
        var request = new MemoryExtractionRequest { Scope = scope, Checkpoint = checkpoint, ExplicitInstructions = instructions };
        if (!checkpoint.IsCompleted) throw new InvalidOperationException("未完了のタスクから記憶を抽出できません。");
        var result = checkpoint.ApprovedFields.Count == 0 && instructions.Count == 0
            ? new MemoryExtractionResult { Scope = scope, SourceDraftId = checkpoint.Draft.Id }
            : precomputed ?? await extractor.ExtractAsync(request, cancellationToken);
        if (checkpoint.ApprovedFields.Count > 0) result = validator.ValidateResult(request, result);
        if (result.Scope != scope || result.SourceDraftId != checkpoint.Draft.Id)
            throw new UnauthorizedAccessException("記憶の抽出元が一致しません。");
        var now = DateTimeOffset.UtcNow;
        var entries = result.Candidates.Select(candidate => MemoryEntryFactory.FromCandidate(scope, candidate) with
        {
            Evidence = candidate.Evidence,
            SourceReference = sourceId,
            DocumentId = documentId,
            RecordDate = recordDate,
            Status = confirm && candidate.IsExplicitlyStated &&
                candidate.Evidence.Contains(candidate.Content, StringComparison.Ordinal) ? MemoryStatus.Confirmed : MemoryStatus.PendingReview,
            CreatedAt = now,
            UpdatedAt = now
        }).ToArray();
        for (var attempt = 0; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            snapshot = await store.LoadAsync(scope, cancellationToken) ?? MemorySnapshot.CreateEmpty(scope);
            var previous = snapshot.Analyses.SingleOrDefault(record => record.SourceId == sourceId);
            if (previous?.ContentHash == fingerprint) return snapshot;
            var next = ApplySources(snapshot, [(new MemoryAnalysisRecord {
                    SourceId = sourceId, ContentHash = fingerprint, AnalyzerVersion = AiMemoryExtractor.AnalysisVersion,
                    DocumentId = documentId, RecordDate = recordDate, InputHash = structuralHash, UpdatedAt = now
                }, entries)], new HashSet<string>(StringComparer.Ordinal));
            try { return await store.SaveAsync(next, snapshot.Version, "分析した記憶を更新", cancellationToken); }
            catch (MemoryConcurrencyException) when (attempt < 4) { }
        }
    }

    public async Task RemoveMissingAsync(MemoryScope scope, string prefix, IReadOnlySet<string> present,
        CancellationToken cancellationToken = default)
    {
        for (var attempt = 0; ; attempt++)
        {
            var snapshot = await store.LoadAsync(scope, cancellationToken);
            if (snapshot is null) return;
            var removed = snapshot.Analyses.Where(record => record.SourceId.StartsWith(prefix, StringComparison.Ordinal) && !present.Contains(record.SourceId)).ToArray();
            if (removed.Length == 0) return;
            var next = ApplySources(snapshot, [], removed.Select(record => record.SourceId).ToHashSet(StringComparer.Ordinal));
            try { await store.SaveAsync(next, snapshot.Version, "削除された文書の記憶を更新", cancellationToken); return; }
            catch (MemoryConcurrencyException) when (attempt < 4) { }
        }
    }

    internal static MemorySnapshot ApplySources(MemorySnapshot snapshot,
        IReadOnlyList<(MemoryAnalysisRecord Record, MemoryEntry[] Entries)> updates, IReadOnlySet<string> deleted)
    {
        if (updates.Count == 0 && deleted.Count == 0)
            return snapshot;

        var replacing = updates.Select(update => update.Record.SourceId).ToHashSet(StringComparer.Ordinal);
        var removed = snapshot.Analyses.Where(record => replacing.Contains(record.SourceId) || deleted.Contains(record.SourceId))
            .ToDictionary(record => record.SourceId, StringComparer.Ordinal);
        var retained = snapshot.Analyses.Where(record => !removed.ContainsKey(record.SourceId)).ToList();
        var shared = retained.SelectMany(record => record.EntryIds).ToHashSet();
        var retainedTemplateSources = retained.Where(record => record.TemplateSource is not null)
            .SelectMany(record => record.EntryIds.Select(id => (Id: id, record.SourceId)))
            .ToLookup(item => item.Id, item => item.SourceId);
        Dictionary<Guid, MemoryEntry>? byId = null;
        var preserved = new HashSet<Guid>();
        var reconciled = updates.Select(update =>
        {
            var (record, candidates) = update;
            if (record.TemplateSource is null || !removed.TryGetValue(record.SourceId, out var previous) ||
                (previous.DependencyHash is not null && previous.DependencyHash != record.DependencyHash))
                return update;

            // Only an exact match from this source can retain a prior review or authorization.
            byId ??= snapshot.Entries.ToDictionary(entry => entry.Id);
            var reviewed = previous.EntryIds.Select(id => byId[id])
                .Where(entry => entry.TemplateMemory is not null && entry.Status != MemoryStatus.Archived)
                .GroupBy(TemplateSourceCandidateKey)
                .Where(group => group.Count() == 1)
                .ToDictionary(group => group.Key, group => group.Single());
            return (record, candidates.Select(candidate =>
            {
                if (candidate.TemplateMemory is null || !reviewed.TryGetValue(TemplateSourceCandidateKey(candidate), out var old))
                    return candidate;
                preserved.Add(old.Id);
                return old;
            }).ToArray());
        }).ToArray();
        shared.UnionWith(preserved);
        var discarded = removed.Values.SelectMany(record => record.EntryIds).Where(id => !shared.Contains(id)).ToHashSet();
        var referenced = snapshot.Checkpoints.SelectMany(checkpoint => checkpoint.RelatedMemoryIds).ToHashSet();
        var entries = snapshot.Entries.Where(entry => !discarded.Contains(entry.Id) || referenced.Contains(entry.Id))
            .Select(entry => discarded.Contains(entry.Id) ? entry with
            {
                Status = MemoryStatus.Archived,
                TemplateMemory = entry.TemplateMemory is { } info ? info with { Grant = null } : null
            } : entry.TemplateMemory is not null && entry.SourceReference is { } source &&
                removed.ContainsKey(source) && !preserved.Contains(entry.Id) &&
                retainedTemplateSources[entry.Id].FirstOrDefault() is { } replacement
                ? entry with { SourceReference = replacement } : entry).ToList();
        var indexed = entries.Where(entry => shared.Contains(entry.Id)).GroupBy(MemoryKey)
            .ToDictionary(group => group.Key, group => group.First());
        foreach (var (record, candidates) in reconciled)
        {
            var ids = new HashSet<Guid>();
            foreach (var candidate in candidates)
            {
                if (preserved.Contains(candidate.Id))
                {
                    ids.Add(candidate.Id);
                    continue;
                }
                var key = MemoryKey(candidate);
                if (!indexed.TryGetValue(key, out var known))
                {
                    known = candidate;
                    indexed.Add(key, known);
                    entries.Add(known);
                }
                ids.Add(known.Id);
            }
            retained.Add(record with
            {
                EntryIds = ids.ToArray(),
                Revision = (removed.GetValueOrDefault(record.SourceId)?.Revision ?? 0) + 1
            });
        }
        return snapshot with { Entries = entries.ToArray(), Analyses = retained.ToArray() };
    }

    private static (TemplateMemoryKind, string, string, DateOnly?, string, string?) TemplateSourceCandidateKey(MemoryEntry entry) =>
        (entry.TemplateMemory!.Kind, entry.TemplateMemory.FieldId, entry.TemplateMemory.CompatibilityHash,
            entry.RecordDate, entry.Content, entry.Evidence);

    private static (Guid?, TemplateMemoryInfo?, string?, DateOnly?, MemoryCategory, MemoryStatus, string, string?) MemoryKey(MemoryEntry entry) =>
        (entry.TemplateRegistrationId, entry.TemplateMemory,
            entry.DocumentId, entry.RecordDate, entry.Category, entry.Status, entry.Content.Trim().Normalize(), entry.Evidence?.Trim().Normalize());

    public async Task<IAsyncDisposable?> AcquireAsync(MemoryScope scope, string sourceId, CancellationToken cancellationToken) =>
        store is IMemoryAnalysisLock locking ? await locking.AcquireAnalysisLockAsync(scope, sourceId, cancellationToken) : null;
}
