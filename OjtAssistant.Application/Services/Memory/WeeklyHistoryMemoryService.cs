using System.Security.Cryptography;
using System.Text.Json;
using OjtAssistant.Application.Services.Generation;
using OjtAssistant.Application.Services.Workflow;
using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.Documents;
using OjtAssistant.Core.Models.Generation;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Templates;
using OjtAssistant.Core.Models.Workflow;

namespace OjtAssistant.Application.Services.Memory;

/// <summary>Synchronizes changed reports only. Copy lineage is explicit, never inferred from a filename.</summary>
public sealed class WeeklyHistoryMemoryService(IMemoryStore store, SourceMemoryLearningService learning, int reportBatchSize = 1)
{
    internal static string ExportId(Guid draftId) => "export:" + draftId;

    public async Task<string> ResolveDocumentIdAsync(MemoryScope scope, string path, CancellationToken cancellationToken = default)
    {
        var id = MemoryDocumentIdentity.FromPath(path);
        var saved = await store.LoadAsync(scope, cancellationToken);
        if (saved is not null && saved.Scope != scope) throw new UnauthorizedAccessException("記憶の所属範囲が一致しません。");
        return saved?.DocumentAliases.GetValueOrDefault(id) ?? id;
    }

    public async Task RegisterCopyAsync(MemoryScope scope, string original, string copy, CancellationToken cancellationToken = default)
    {
        var originalId = await ResolveDocumentIdAsync(scope, original, cancellationToken);
        var copyId = MemoryDocumentIdentity.FromPath(copy);
        for (var attempt = 0; ; attempt++)
        {
            var snapshot = await store.LoadAsync(scope, cancellationToken) ?? MemorySnapshot.CreateEmpty(scope);
            if (snapshot.DocumentAliases.GetValueOrDefault(copyId) == originalId || copyId == originalId) return;
            var aliases = snapshot.DocumentAliases.ToDictionary(pair => pair.Key, pair => pair.Value);
            aliases[copyId] = originalId;
            try { await store.SaveAsync(snapshot with { DocumentAliases = aliases }, snapshot.Version, "出力文書の関連情報を保存", cancellationToken); return; }
            catch (MemoryConcurrencyException) when (attempt < 4) { }
        }
    }

    public async Task SynchronizeAsync(SpreadsheetDocument document, string path, DateOnly cutoff, MemoryScope scope,
        CancellationToken cancellationToken = default)
    {
        var documentId = await ResolveDocumentIdAsync(scope, path, cancellationToken);
        await using var lease = await learning.AcquireAsync(scope, "document:" + documentId, cancellationToken);
        var prefix = $"report:{documentId}:";
        var filePrefix = MemoryDocumentIdentity.FromPath(path) + ":";
        var state = await store.LoadAsync(scope, cancellationToken) ?? MemorySnapshot.CreateEmpty(scope);
        var reports = document.Sheets.Where(sheet => WeeklyReportLearner.IsWeeklySheet(sheet.Name)).OrderBy(sheet => sheet.Name, StringComparer.Ordinal).ToArray();
        var names = reports.Select(sheet => sheet.Name).ToHashSet(StringComparer.Ordinal);
        var deleted = state.SourceObservations.Keys.Where(key => key.StartsWith(filePrefix, StringComparison.Ordinal))
            .Select(key => key[filePrefix.Length..]).Where(name => !names.Contains(name)).ToHashSet(StringComparer.Ordinal);
        await learning.RemoveMissingAsync(scope, prefix, state.Analyses.Where(record => record.SourceId.StartsWith(prefix, StringComparison.Ordinal) &&
            !deleted.Contains(record.SourceId[prefix.Length..])).Select(record => record.SourceId).Concat(reports.Select(sheet => prefix + sheet.Name)).ToHashSet(StringComparer.Ordinal), cancellationToken);
        var observed = new Dictionary<string, string>(StringComparer.Ordinal);
        var analyzed = new Dictionary<string, string>(StringComparer.Ordinal);
        var pendingReports = new List<SourceMemoryLearningService.ReportInput>();
        foreach (var sheet in reports)
        {
            cancellationToken.ThrowIfCancellationRequested();
            WeeklyReportLearner.TryGetReportDate(sheet.Name, out var date);
            var structuralHash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new {
                sheet.Name, sheet.IsHidden,
                Merged = sheet.MergedRanges.OrderBy(range => range.Start.Row).ThenBy(range => range.Start.Column),
                Cells = sheet.Cells.OrderBy(cell => cell.Position.Row).ThenBy(cell => cell.Position.Column)
                    .Select(cell => new { cell.Position, cell.DisplayText, cell.Formula })
            })));
            var observationKey = filePrefix + sheet.Name;
            observed[observationKey] = structuralHash;
            if (date >= cutoff) continue;
            // An untouched old copy must not undo learning from a newer export of the same workbook.
            var previous = state.Analyses.FirstOrDefault(record => record.SourceId == prefix + sheet.Name &&
                record.AnalyzerVersion == AiMemoryExtractor.AnalysisVersion);
            var hit = previous is not null && (previous.InputHash == structuralHash ||
                state.AnalyzedSourceObservations.GetValueOrDefault(observationKey) == structuralHash);
            OjtAssistant.Core.Models.AI.AiMetrics.CacheLookups.Add(1, new KeyValuePair<string, object?>("cache", "report"),
                new KeyValuePair<string, object?>("hit", hit));
            if (hit)
            {
                analyzed[observationKey] = structuralHash;
                continue;
            }
            var fields = WeeklyReportLearner.GetMemoryFields(sheet);
            // A blank sheet in a copy that never supplied this report cannot replace learned content.
            if (fields.Count == 0 && !state.AnalyzedSourceObservations.ContainsKey(observationKey) &&
                state.Analyses.Any(record => record.SourceId == prefix + sheet.Name && record.EntryIds.Count > 0))
                continue;
            var checkpoint = new WorkflowCheckpoint {
                Draft = new WorkflowDraft {
                    Scope = scope, SourceFilePath = path, SourceFileHash = structuralHash, TemplateId = "weekly-history",
                    Template = new TemplateDefinition { Name = sheet.Name, TargetSheetName = sheet.Name, DocumentType = "OJT週報" },
                    Generation = new ContentGenerationResult { Scope = scope, TemplateId = "weekly-history", TargetDate = date }
                }, IsCompleted = true, OutputFilePath = path, ApprovedFields = fields
            };
            if (fields.Count == 0)
                await learning.LearnAsync(checkpoint, [], prefix + sheet.Name, documentId, date, structuralHash,
                    confirm: true, cancellationToken: cancellationToken);
            else
                pendingReports.Add(new(checkpoint, prefix + sheet.Name, documentId, date, structuralHash));
            analyzed[observationKey] = structuralHash;
        }
        foreach (var batch in pendingReports.Chunk(Math.Clamp(reportBatchSize, 1, 4)))
            await learning.LearnReportsAsync(batch, cancellationToken);

        for (var attempt = 0; ; attempt++)
        {
            var snapshot = await store.LoadAsync(scope, cancellationToken) ?? MemorySnapshot.CreateEmpty(scope);
            var observations = snapshot.SourceObservations.Where(pair => !pair.Key.StartsWith(filePrefix, StringComparison.Ordinal))
                .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
            foreach (var pair in observed) observations[pair.Key] = pair.Value;
            var analyzedObservations = snapshot.AnalyzedSourceObservations
                .Where(pair => !pair.Key.StartsWith(filePrefix, StringComparison.Ordinal) || names.Contains(pair.Key[filePrefix.Length..]))
                .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
            foreach (var pair in analyzed) analyzedObservations[pair.Key] = pair.Value;
            if (analyzedObservations.Count == snapshot.AnalyzedSourceObservations.Count &&
                analyzedObservations.All(pair => snapshot.AnalyzedSourceObservations.GetValueOrDefault(pair.Key) == pair.Value) && observations.Count == snapshot.SourceObservations.Count && observations.All(pair => snapshot.SourceObservations.GetValueOrDefault(pair.Key) == pair.Value)) break;
            try { await store.SaveAsync(snapshot with { SourceObservations = observations, AnalyzedSourceObservations = analyzedObservations }, snapshot.Version, "文書の変更履歴を保存", cancellationToken); break; }
            catch (MemoryConcurrencyException) when (attempt < 4) { }
        }
    }

    public async Task LearnExportAsync(WorkflowCheckpoint checkpoint, IReadOnlyList<string> instructions,
        ISpreadsheetReader reader, CancellationToken cancellationToken = default)
    {
        if (checkpoint.Draft.TemplateContext is not null || !checkpoint.IsCompleted || string.IsNullOrWhiteSpace(checkpoint.OutputFilePath))
            throw new InvalidOperationException("出力が完了していません。");
        var scope = checkpoint.Draft.Scope;
        var jobId = ExportId(checkpoint.Draft.Id);
        if ((await store.LoadAsync(scope, cancellationToken))?.Analyses.Any(record => record.SourceId == jobId) == true) return;
        if (checkpoint.Publication is not null &&
            await DocumentWorkflowService.CalculateHashAsync(checkpoint.OutputFilePath, cancellationToken) != checkpoint.PublishedOutputHash)
            throw new InvalidDataException("Published workbook changed.");
        await RegisterCopyAsync(scope, checkpoint.Draft.SourceFilePath, checkpoint.OutputFilePath, cancellationToken);
        var document = await Task.Run(() => reader.Read(checkpoint.OutputFilePath), cancellationToken);
        await SynchronizeAsync(document, checkpoint.OutputFilePath, checkpoint.Draft.Generation.TargetDate.AddDays(1), scope, cancellationToken);
        var docId = await ResolveDocumentIdAsync(scope, checkpoint.OutputFilePath, cancellationToken);
        if (instructions.Count > 0)
        {
            var key = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(instructions)));
            await learning.LearnAsync(checkpoint, instructions, $"instructions:{docId}:{key}", docId,
                checkpoint.Draft.Generation.TargetDate, confirm: true, cancellationToken: cancellationToken);
        }
        for (var attempt = 0; ; attempt++)
        {
            var snapshot = await store.LoadAsync(scope, cancellationToken) ?? MemorySnapshot.CreateEmpty(scope);
            if (snapshot.Analyses.Any(record => record.SourceId == jobId)) return;
            var next = snapshot with { Analyses = snapshot.Analyses.Append(new MemoryAnalysisRecord {
                SourceId = jobId, ContentHash = Convert.ToHexString(SHA256.HashData(checkpoint.Draft.Id.ToByteArray())),
                AnalyzerVersion = AiMemoryExtractor.AnalysisVersion, DocumentId = docId
            }).ToArray() };
            try { await store.SaveAsync(next, snapshot.Version, "出力後の学習完了を保存", cancellationToken); return; }
            catch (MemoryConcurrencyException) when (attempt < 4) { }
        }
    }

    public async Task RecoverExportsAsync(MemoryScope scope, string path, DateOnly cutoff, IWorkflowCheckpointStore checkpoints,
        ISpreadsheetReader reader, CancellationToken cancellationToken = default)
    {
        var docId = await ResolveDocumentIdAsync(scope, path, cancellationToken);
        var jobs = await checkpoints.ListAsync(scope, cancellationToken);
        var recovery = new WorkflowRecoveryService(checkpoints);
        foreach (var job in jobs.Where(job => job.Publication is null && job.Draft.TemplateContext is null && (job.Draft.Generation.TargetDate < cutoff ||
                     (job.Draft.Generation.TargetDate == cutoff && job.PendingOutputHash is not null)))
                 .OrderBy(job => job.UpdatedAt))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (job.Draft.Scope != scope) throw new UnauthorizedAccessException("記憶の所属範囲が一致しません。");
            if (await ResolveDocumentIdAsync(scope, job.Draft.SourceFilePath, cancellationToken) != docId) continue;
            var checkpoint = await recovery.RecoverPublishedExportAsync(job, cancellationToken);
            if (checkpoint is null || !File.Exists(checkpoint.OutputFilePath)) continue;
            await LearnExportAsync(checkpoint, checkpoint.Draft.MemoryInstructions, reader, cancellationToken);
        }
    }
}
