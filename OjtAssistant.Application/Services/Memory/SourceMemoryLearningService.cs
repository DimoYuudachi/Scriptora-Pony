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
            var retained = snapshot.Analyses.Where(record => record.SourceId != sourceId).ToArray();
            var shared = retained.SelectMany(record => record.EntryIds).ToHashSet();
            var next = RemoveOwnedEntries(snapshot, (previous?.EntryIds ?? []).Where(id => !shared.Contains(id)));
            var indexed = next.Entries.Where(entry => shared.Contains(entry.Id)).Concat(entries).ToLookup(MemoryKey);
            var linked = entries.Select(entry => indexed[MemoryKey(entry)].First()).DistinctBy(entry => entry.Id).ToArray();
            var existing = next.Entries.Select(entry => entry.Id).ToHashSet();
            next = next with {
                Entries = next.Entries.Concat(linked.Where(entry => !existing.Contains(entry.Id))).ToArray(),
                Analyses = snapshot.Analyses.Where(record => record.SourceId != sourceId).Append(new MemoryAnalysisRecord {
                    SourceId = sourceId, ContentHash = fingerprint, AnalyzerVersion = AiMemoryExtractor.AnalysisVersion,
                    DocumentId = documentId, RecordDate = recordDate, Revision = (previous?.Revision ?? 0) + 1,
                    InputHash = structuralHash,
                    EntryIds = linked.Select(entry => entry.Id).ToArray(), UpdatedAt = now
                }).ToArray()
            };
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
            var shared = snapshot.Analyses.Except(removed).SelectMany(record => record.EntryIds).ToHashSet();
            var next = RemoveOwnedEntries(snapshot, removed.SelectMany(record => record.EntryIds).Where(id => !shared.Contains(id)));
            next = next with { Analyses = snapshot.Analyses.Except(removed).ToArray() };
            try { await store.SaveAsync(next, snapshot.Version, "削除された文書の記憶を更新", cancellationToken); return; }
            catch (MemoryConcurrencyException) when (attempt < 4) { }
        }
    }

    private static (string?, DateOnly?, MemoryCategory, MemoryStatus, string, string?) MemoryKey(MemoryEntry entry) =>
        (entry.DocumentId, entry.RecordDate, entry.Category, entry.Status, entry.Content.Trim().Normalize(), entry.Evidence?.Trim().Normalize());

    private static MemorySnapshot RemoveOwnedEntries(MemorySnapshot snapshot, IEnumerable<Guid> ids)
    {
        var removed = ids.ToHashSet();
        var referenced = snapshot.Checkpoints.SelectMany(checkpoint => checkpoint.RelatedMemoryIds).ToHashSet();
        return snapshot with { Entries = snapshot.Entries.Where(entry => !removed.Contains(entry.Id) || referenced.Contains(entry.Id))
            .Select(entry => removed.Contains(entry.Id) ? entry with { Status = MemoryStatus.Archived } : entry).ToArray() };
    }

    public async Task<IAsyncDisposable?> AcquireAsync(MemoryScope scope, string sourceId, CancellationToken cancellationToken) =>
        store is IMemoryAnalysisLock locking ? await locking.AcquireAnalysisLockAsync(scope, sourceId, cancellationToken) : null;
}
