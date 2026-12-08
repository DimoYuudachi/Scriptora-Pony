using OjtAssistant.Application.Services.Templates;
using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.Documents;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Templates;

namespace OjtAssistant.Application.Services.Memory;

public sealed class TemplateHistoryMemoryService(IMemoryStore store, TemplateLearningService templates,
    Func<AiMemoryExtractor> createExtractor)
{
    internal const string ObservationPrefix = "template-memory:";

    public async Task<MemorySnapshot> SynchronizeAsync(TemplateLearningRequest request, Guid templateId,
        string observerId, bool completeWorkbook = false, IReadOnlyDictionary<string, DateOnly>? historicalDates = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(observerId);
        var approved = await templates.TryReuseAsync(request, templateId, cancellationToken)
            ?? throw new InvalidOperationException("A current confirmed workbook binding is required.");
        var version = approved.Version;
        var fields = TemplateMemoryCompatibility.Fields(version);
        var names = version.Definition.GetAllFields().ToDictionary(field => field.Id, field => field.Name, StringComparer.Ordinal);
        var workbook = approved.Bindings.Single();
        var sheets = request.Analysis.Document.Sheets.ToDictionary(sheet => sheet.Name, StringComparer.Ordinal);
        var prefix = ObservationPrefix + TemplateMemoryCompatibility.Hash(new { templateId, request.DocumentId }) + ":";
        var observerPrefix = prefix + TemplateMemoryCompatibility.Hash(observerId) + ":";
        var sourceStates = workbook.History.Select(binding => Observe(binding, sheets[binding.SheetName],
            historicalDates?.GetValueOrDefault(binding.SheetName) is { } date && date != default ? date : null)).ToArray();

        var scope = request.Scope;
        await using var lease = store is IMemoryAnalysisLock analysisLocks
            ? await analysisLocks.AcquireAnalysisLockAsync(scope, prefix, cancellationToken) : null;
        var snapshot = await LoadAsync(cancellationToken);
        var current = GetSources(snapshot);
        var changes = new List<(MemoryAnalysisRecord, MemoryEntry[])>();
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
            // An unchanged, previously analyzed copy may not override a newer copy.
            if (previous is not null && snapshot.AnalyzedSourceObservations.GetValueOrDefault(source.ObservationKey) == source.Hash)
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
                result = await extractor.ExtractTemplateAsync(source.Inputs, request.Analysis.AllowAiProcessing, cancellationToken);
            }
            var inputById = source.Inputs.ToDictionary(input => input.FieldId, StringComparer.Ordinal);
            var entries = result.Select(candidate => new MemoryEntry
            {
                Scope = scope, Title = candidate.Title.Trim(), Content = candidate.Content.Trim(),
                Category = TemplateMemoryCompatibility.Category(candidate.Kind), Source = MemorySource.AiInference,
                Evidence = inputById[candidate.FieldId].Text, SourceReference = source.SourceId,
                DocumentId = request.DocumentId, RecordDate = source.Date, TemplateRegistrationId = templateId,
                TemplateMemory = new TemplateMemoryInfo(candidate.Kind, candidate.FieldId, version.Number, fields[candidate.FieldId])
            }).ToArray();
            changes.Add((new MemoryAnalysisRecord
            {
                SourceId = source.SourceId, ContentHash = source.Hash, InputHash = source.Hash,
                AnalyzerVersion = AiMemoryExtractor.TemplateAnalysisVersion, DocumentId = request.DocumentId,
                RecordDate = source.Date, TemplateSource = new(templateId, source.SheetName, observerId)
            }, entries));
            analyzed[source.ObservationKey] = source.Hash;
        }

        for (int attempt = 0; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var deleted = completeWorkbook ? current.Values.Where(record =>
                record.TemplateSource!.ObserverId == observerId && !sheets.ContainsKey(record.TemplateSource.SheetName))
                .Select(record => record.SourceId).ToHashSet(StringComparer.Ordinal) : new HashSet<string>(StringComparer.Ordinal);
            var pending = changes.Where(change => !current.TryGetValue(change.Item1.SourceId, out var latest) ||
                latest.ContentHash != change.Item1.ContentHash).ToArray();
            var next = SourceMemoryLearningService.ApplySources(snapshot, pending, deleted);
            var deletedKeys = deleted.Select(id => observerPrefix + id[prefix.Length..]).ToHashSet(StringComparer.Ordinal);
            var nextObserved = UpdateObservations(snapshot.SourceObservations, observed, deletedKeys);
            var nextAnalyzed = UpdateObservations(snapshot.AnalyzedSourceObservations, analyzed, deletedKeys);
            if (ReferenceEquals(snapshot, next) && ReferenceEquals(snapshot.SourceObservations, nextObserved) &&
                ReferenceEquals(snapshot.AnalyzedSourceObservations, nextAnalyzed))
                return snapshot;

            try
            {
                return await store.SaveAsync(next with
                {
                    SourceObservations = nextObserved, AnalyzedSourceObservations = nextAnalyzed
                }, snapshot.Version, "Synchronize confirmed template history", cancellationToken);
            }
            catch (MemoryConcurrencyException) when (attempt < 4)
            {
                snapshot = await LoadAsync(cancellationToken);
                current = GetSources(snapshot);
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
            var inputs = sheet.Cells.Where(cell => !cell.IsEmpty && !cell.HasFormula &&
                    !string.IsNullOrWhiteSpace(cell.DisplayText) && positions.ContainsKey(cell.Position))
                .Select(cell =>
                {
                    var id = positions[cell.Position];
                    return new TemplateMemoryInput(id, names[id], cell.DisplayText);
                }).OrderBy(input => input.FieldId, StringComparer.Ordinal).ToArray();
            // Sort the confirmed mapping, including empty slots, so clearing or moving a field is observable.
            var hash = TemplateMemoryCompatibility.Hash(new
            {
                Analyzer = AiMemoryExtractor.TemplateAnalysisVersion, Date = date,
                Mapping = binding.Fields.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                    .Select(pair => new { pair.Key, pair.Value, Field = fields[pair.Key] }),
                Inputs = inputs
            });
            var sheetKey = TemplateMemoryCompatibility.Hash(binding.SheetName);
            return new Observation(binding.SheetName, prefix + sheetKey, observerPrefix + sheetKey, hash, date, inputs);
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
        string Hash, DateOnly? Date, IReadOnlyList<TemplateMemoryInput> Inputs);
}
