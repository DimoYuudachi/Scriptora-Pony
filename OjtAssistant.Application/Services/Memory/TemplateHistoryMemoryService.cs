using OjtAssistant.Core.Models.AI;
using OjtAssistant.Application.Services.Templates;
using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.Documents;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Templates;

namespace OjtAssistant.Application.Services.Memory;

public sealed class TemplateHistoryMemoryService(IMemoryStore store, TemplateLearningService templates,
    Func<AiMemoryExtractor> createExtractor, ITemplateLearningBatchStore? batchStore = null)
{
    internal const string ObservationPrefix = "template-memory:";

    public async Task<MemorySnapshot> SynchronizeAsync(TemplateLearningRequest request, Guid templateId,
        string observerId, bool completeWorkbook = false, IReadOnlyDictionary<string, DateOnly>? historicalDates = null,
        CancellationToken cancellationToken = default, MemoryProcessingMode? expectedMode = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(observerId);
        var approved = await templates.TryReuseAsync(request, templateId, cancellationToken)
            ?? throw new InvalidOperationException("A current confirmed workbook binding is required.");
        var version = approved.Version;
        var fields = TemplateMemoryCompatibility.Fields(version);
        var names = version.Definition.GetAllFields().ToDictionary(field => field.Id, field => field.Name, StringComparer.Ordinal);
        var workbook = approved.Bindings.Single();
        var bindings = workbook.History.ToDictionary(binding => binding.SheetName, StringComparer.Ordinal);
        var sheets = request.Analysis.Document.Sheets.ToDictionary(sheet => sheet.Name, StringComparer.Ordinal);
        var prefix = ObservationPrefix + TemplateMemoryCompatibility.Hash(new { templateId, request.DocumentId }) + ":";
        var observerPrefix = prefix + TemplateMemoryCompatibility.Hash(observerId) + ":";
        var targetContext = TemplateLearningInventory.Context(sheets[workbook.Target.SheetName], workbook.Target, approved, false);
        var sourceStates = workbook.History.Select(binding => Observe(binding, sheets[binding.SheetName],
            historicalDates?.GetValueOrDefault(binding.SheetName) is { } date && date != default ? date : null)).ToArray();

        var scope = request.Scope;
        await using var lease = store is IMemoryAnalysisLock analysisLocks
            ? await analysisLocks.AcquireAnalysisLockAsync(scope, prefix, cancellationToken) : null;
        var snapshot = await LoadAsync(cancellationToken);
        var current = GetSources(snapshot);
        var observed = new Dictionary<string, string>(StringComparer.Ordinal);
        var analyzed = new Dictionary<string, string>(StringComparer.Ordinal);
        AiMemoryExtractor? extractor = null;

        foreach (var source in sourceStates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            current.TryGetValue(source.SourceId, out var previous);
            observed[source.ObservationKey] = source.Hash;
            if (previous?.InputHash == source.Hash)
            {
                analyzed[source.ObservationKey] = source.Hash;
                continue;
            }
            // Upgrade an exact v1 observation only when the confirmed workbook is still available.
            if (previous is { DependencyHash: null, AnalyzerVersion: AiMemoryExtractor.TemplateAnalysisVersion } &&
                previous.InputHash == source.LegacyHash && workbook.ContentVersion == request.ContentVersion &&
                previous.TemplateSource?.ObserverId == observerId)
            {
                var entriesById = snapshot.Entries.ToDictionary(entry => entry.Id);
                analyzed[source.ObservationKey] = source.Hash;
                await CommitAsync((previous with
                {
                    ContentHash = source.Hash, InputHash = source.Hash, DependencyHash = source.DependencyHash
                }, previous.EntryIds.Select(id => entriesById[id]).ToArray()), deleteMissing: false);
                continue;
            }
            // An unchanged, previously analyzed copy may not override a newer copy.
            var lastObservation = snapshot.AnalyzedSourceObservations.GetValueOrDefault(source.ObservationKey);
            if (previous is not null && (lastObservation == source.Hash ||
                (lastObservation == source.LegacyHash && previous.TemplateSource?.ObserverId != observerId)))
                continue;
            if (source.Inputs.Count == 0 && previous?.EntryIds.Count > 0 &&
                previous.TemplateSource?.ObserverId != observerId &&
                !snapshot.AnalyzedSourceObservations.ContainsKey(source.ObservationKey))
                continue;

            IReadOnlyList<TemplateMemoryCandidate> result = [];
            if (source.Inputs.Count > 0)
            {
                if (!request.Analysis.AllowAiProcessing)
                    throw new UnauthorizedAccessException("AI processing was not approved.");
                extractor ??= createExtractor();
                result = await extractor.ExtractTemplateAsync(source.Inputs, request.Analysis.AllowAiProcessing,
                    cancellationToken, expectedMode, batchStore is null ? null :
                        (input, fetch) => CompleteBatchAsync(source, input, fetch));
            }
            var entries = result.Select(candidate => new MemoryEntry
            {
                Scope = scope, Title = candidate.Title.Trim(), Content = candidate.Content.Trim(),
                Category = TemplateMemoryCompatibility.Category(candidate.Kind), Source = MemorySource.AiInference,
                Evidence = candidate.SourceText, SourceReference = source.SourceId,
                DocumentId = request.DocumentId, RecordDate = source.Date, TemplateRegistrationId = templateId,
                TemplateMemory = new TemplateMemoryInfo(candidate.Kind, candidate.FieldId, version.Number, fields[candidate.FieldId])
            }).ToArray();
            var record = new MemoryAnalysisRecord
            {
                SourceId = source.SourceId, ContentHash = source.Hash, InputHash = source.Hash, DependencyHash = source.DependencyHash,
                AnalyzerVersion = AiMemoryExtractor.TemplateAnalysisVersion, DocumentId = request.DocumentId,
                RecordDate = source.Date, TemplateSource = new(templateId, source.SheetName, observerId)
            };
            analyzed[source.ObservationKey] = source.Hash;
            await CommitAsync((record, entries), deleteMissing: false);
        }

        await CommitAsync(null, completeWorkbook);
        return snapshot;

        async Task<TemplateMemoryExtractionBatch> CompleteBatchAsync(Observation observation,
            IReadOnlyList<TemplateMemoryInput> inputs, Func<Task<TemplateMemoryExtractionBatch>> fetch)
        {
            var mapping = bindings[observation.SheetName].Fields;
            var fragments = inputs.ToDictionary(input => input.FieldId, input => new TemplateLearningSource(
                TemplateMemoryCompatibility.Hash(new { observation.SourceId, input.FieldId, input.Offset }),
                observation.SheetName, true, TemplateLearningSourceKind.Cell, mapping[input.FieldId].Range,
                null, input.Offset, input.Text,
                TemplateMemoryCompatibility.Hash(new { input.Text, Contract = fields[input.FieldId], observation.Date, observation.DependencyHash }),
                Label: input.Name), StringComparer.Ordinal);
            var sources = fragments.Values.ToArray();
            var key = TemplateMemoryCompatibility.Hash(new { AiMemoryExtractor.TemplateAnalysisVersion,
                observation.SourceId, expectedMode, Sources = sources });
            var cached = await batchStore!.LoadAsync(scope, key, cancellationToken);
            if (cached is not null && cached.Sources.SequenceEqual(sources))
            {
                if (cached.SplitRequired) throw new AiCapacityException("保存された分割位置から再開します。");
                var restored = cached.Suggestions.Select(suggestion =>
                {
                    if (suggestion.SuggestedFieldId is not { } field || !fragments.TryGetValue(field, out var fragment) ||
                        fragment.Id != suggestion.SourceId || !Enum.IsDefined(suggestion.Kind))
                        throw new InvalidDataException("記憶候補の参照先が正しくありません。");
                    MemoryCandidateValidator.ValidateTemplateCandidate(suggestion.Title, suggestion.Content, fragment.Text);
                    return new TemplateMemoryCandidate(field, suggestion.Kind, suggestion.Title, suggestion.Content)
                        { SourceText = fragment.Text };
                }).ToArray();
                return new(restored, cached.Model, cached.InputTokens, cached.OutputTokens, cached.ElapsedMilliseconds);
            }

            TemplateMemoryExtractionBatch result;
            try { result = await fetch(); }
            catch (Exception error) when ((inputs.Count > 1 || TemplateHistoryBatchLearning.SplitOffset(inputs[0].Text) > 0) &&
                (error is AiCapacityException || error.InnerException is AiCapacityException))
            {
                await batchStore.SaveAsync(scope, key, new(sources, [], "", null, null, 0, SplitRequired: true), cancellationToken);
                throw;
            }
            var suggestions = result.Candidates.Select(candidate => new TemplateLearningSuggestion(
                fragments[candidate.FieldId].Id, candidate.Kind, candidate.Title, candidate.Content, candidate.FieldId)).ToArray();
            await batchStore.SaveAsync(scope, key, new(sources, suggestions, result.Model, result.InputTokens,
                result.OutputTokens, result.ElapsedMilliseconds), cancellationToken);
            return result;
        }

        async Task CommitAsync((MemoryAnalysisRecord Record, MemoryEntry[] Entries)? change, bool deleteMissing)
        {
            for (int attempt = 0; ; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var deleted = deleteMissing ? current.Values.Where(record =>
                    record.TemplateSource!.ObserverId == observerId && !sheets.ContainsKey(record.TemplateSource.SheetName))
                    .Select(record => record.SourceId).ToHashSet(StringComparer.Ordinal) : new HashSet<string>(StringComparer.Ordinal);
                (MemoryAnalysisRecord Record, MemoryEntry[] Entries)[] pending =
                    change is { } update && (!current.TryGetValue(update.Record.SourceId, out var latest) ||
                        latest.ContentHash != update.Record.ContentHash) ? [update] : [];
                var next = SourceMemoryLearningService.ApplySources(snapshot, pending, deleted);
                var deletedKeys = deleted.Select(id => observerPrefix + id[prefix.Length..]).ToHashSet(StringComparer.Ordinal);
                var nextObserved = UpdateObservations(snapshot.SourceObservations, observed, deletedKeys);
                var nextAnalyzed = UpdateObservations(snapshot.AnalyzedSourceObservations, analyzed, deletedKeys);
                if (ReferenceEquals(snapshot, next) && ReferenceEquals(snapshot.SourceObservations, nextObserved) &&
                    ReferenceEquals(snapshot.AnalyzedSourceObservations, nextAnalyzed))
                    return;

                try
                {
                    snapshot = await store.SaveAsync(next with
                    {
                        SourceObservations = nextObserved, AnalyzedSourceObservations = nextAnalyzed
                    }, snapshot.Version, "Synchronize confirmed template history", cancellationToken);
                    current = GetSources(snapshot);
                    observed.Clear();
                    analyzed.Clear();
                    return;
                }
                catch (MemoryConcurrencyException) when (attempt < 4)
                {
                    snapshot = await LoadAsync(cancellationToken);
                    current = GetSources(snapshot);
                }
            }
        }

        async Task<MemorySnapshot> LoadAsync(CancellationToken token)
        {
            var state = await store.LoadAsync(scope, token) ?? MemorySnapshot.CreateEmpty(scope);
            if (state.Scope != scope)
                throw new UnauthorizedAccessException("Memory ownership mismatch.");
            return state;
        }

        Dictionary<string, MemoryAnalysisRecord> GetSources(MemorySnapshot state) => state.Analyses
            .Where(record => record.TemplateSource?.TemplateId == templateId && record.DocumentId == request.DocumentId &&
                record.SourceId.StartsWith(prefix, StringComparison.Ordinal))
            .ToDictionary(record => record.SourceId, StringComparer.Ordinal);

        Observation Observe(TemplateSheetBinding binding, DocumentSheet sheet, DateOnly? date)
        {
            var positions = binding.Fields.Where(pair => pair.Value.Range is not null)
                .ToDictionary(pair => pair.Value.Range!.Start, pair => pair.Key);
            var context = targetContext.Concat(TemplateLearningInventory.Context(sheet, binding, approved, true)).ToArray();
            var rules = version.Definition.GeneralInstructions;
            var contextText = string.Join("\n", context.Select(item => item.Text).Append(rules)
                .Where(text => !string.IsNullOrWhiteSpace(text)).Distinct(StringComparer.Ordinal));
            var dependency = TemplateMemoryCompatibility.Hash(new { context, rules,
                Fields = binding.Fields.Keys.Order(StringComparer.Ordinal).Select(id => new { Id = id, Name = names[id], Contract = fields[id] }) });
            var inputs = sheet.Cells.Where(cell => !cell.IsEmpty && !cell.HasFormula &&
                    !string.IsNullOrWhiteSpace(cell.DisplayText) && positions.ContainsKey(cell.Position))
                .Select(cell =>
                {
                    var id = positions[cell.Position];
                    return new TemplateMemoryInput(id, names[id], cell.DisplayText)
                    {
                        Context = contextText.Length == 0 ? null : contextText
                    };
                }).OrderBy(input => input.FieldId, StringComparer.Ordinal).ToArray();
            // Sort the confirmed mapping, including empty slots, so clearing or moving a field is observable.
            var legacyHash = TemplateMemoryCompatibility.Hash(new
            {
                Analyzer = AiMemoryExtractor.TemplateAnalysisVersion, Date = date,
                Mapping = binding.Fields.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                    .Select(pair => new { pair.Key, pair.Value, Field = fields[pair.Key] }),
                Inputs = inputs.Select(input => input with { Context = null })
            });
            var hash = TemplateMemoryCompatibility.Hash(new { legacyHash, dependency });
            var sheetKey = TemplateMemoryCompatibility.Hash(binding.SheetName);
            return new Observation(binding.SheetName, prefix + sheetKey, observerPrefix + sheetKey, hash, legacyHash, dependency, date, inputs);
        }
    }

    private static IReadOnlyDictionary<string, string> UpdateObservations(IReadOnlyDictionary<string, string> current,
        IReadOnlyDictionary<string, string> changes, IReadOnlySet<string> removed)
    {
        if (!removed.Any(current.ContainsKey) && changes.All(pair => current.GetValueOrDefault(pair.Key) == pair.Value))
            return current;
        var updated = new Dictionary<string, string>(current, StringComparer.Ordinal);
        foreach (var key in removed)
            updated.Remove(key);
        foreach (var (key, hash) in changes)
            updated[key] = hash;
        return updated;
    }

    private sealed record Observation(string SheetName, string SourceId, string ObservationKey,
        string Hash, string LegacyHash, string DependencyHash, DateOnly? Date, IReadOnlyList<TemplateMemoryInput> Inputs);
}
