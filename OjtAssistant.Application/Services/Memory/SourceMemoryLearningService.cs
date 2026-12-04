using System.Security.Cryptography;
using System.Text.Json;
using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Workflow;

namespace OjtAssistant.Application.Services.Memory;

/// <summary>Commits source fingerprints and learned entries in the same version. Failed work is never marked complete.</summary>
public sealed class SourceMemoryLearningService(IMemoryStore store, IMemoryExtractor extractor, MemoryCandidateValidator validator)
{
    public async Task<MemorySnapshot> LearnAsync(WorkflowCheckpoint checkpoint, IReadOnlyList<string> instructions,
        string sourceId, string? documentId = null, DateOnly? recordDate = null, string? structuralHash = null,
        bool confirm = false, CancellationToken cancellationToken = default)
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
            : await extractor.ExtractAsync(request, cancellationToken);
        if (checkpoint.ApprovedFields.Count > 0) result = validator.ValidateResult(request, result);
        if (result.Scope != scope || result.SourceDraftId != checkpoint.Draft.Id)
            throw new UnauthorizedAccessException("記憶の抽出元が一致しません。");
        var now = DateTimeOffset.UtcNow;
        var entries = result.Candidates.Select(candidate => new MemoryEntry {
            Scope = scope, Title = candidate.Title, Content = candidate.Content, Evidence = candidate.Evidence,
            Source = MemorySource.AiInference, SourceReference = sourceId, DocumentId = documentId, RecordDate = recordDate,
            Status = confirm ? MemoryStatus.Confirmed : MemoryStatus.PendingReview,
            Category = candidate.Kind switch {
                MemoryCandidateKind.UserPreference => MemoryCategory.Preference,
                MemoryCandidateKind.WritingRule => MemoryCategory.TemplateRule,
                MemoryCandidateKind.CorrectionExperience => MemoryCategory.Feedback,
                MemoryCandidateKind.TaskBackground => MemoryCategory.Task, _ => MemoryCategory.BusinessKnowledge
            }, CreatedAt = now, UpdatedAt = now
        }).ToArray();
        for (var attempt = 0; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            snapshot = await store.LoadAsync(scope, cancellationToken) ?? MemorySnapshot.CreateEmpty(scope);
            var previous = snapshot.Analyses.SingleOrDefault(record => record.SourceId == sourceId);
            if (previous?.ContentHash == fingerprint) return snapshot;
            var next = RemoveOwnedEntries(snapshot, previous?.EntryIds ?? []);
            next = next with {
                Entries = next.Entries.Concat(entries).ToArray(),
                Analyses = snapshot.Analyses.Where(record => record.SourceId != sourceId).Append(new MemoryAnalysisRecord {
                    SourceId = sourceId, ContentHash = fingerprint, AnalyzerVersion = AiMemoryExtractor.AnalysisVersion,
                    DocumentId = documentId, RecordDate = recordDate, Revision = (previous?.Revision ?? 0) + 1,
                    InputHash = structuralHash,
                    EntryIds = entries.Select(entry => entry.Id).ToArray(), UpdatedAt = now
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
            var next = RemoveOwnedEntries(snapshot, removed.SelectMany(record => record.EntryIds));
            next = next with { Analyses = snapshot.Analyses.Except(removed).ToArray() };
            try { await store.SaveAsync(next, snapshot.Version, "削除された文書の記憶を更新", cancellationToken); return; }
            catch (MemoryConcurrencyException) when (attempt < 4) { }
        }
    }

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
