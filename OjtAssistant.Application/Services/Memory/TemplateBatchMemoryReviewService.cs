using OjtAssistant.Application.Services.Templates;
using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Templates;

namespace OjtAssistant.Application.Services.Memory;

public sealed class TemplateBatchMemoryReviewService(IMemoryStore store, ITemplateRegistry registry,
    TemplateHistoryBatchLearning learning)
{
    internal async Task<Review> PrepareAsync(TemplateLearningRequest request, TemplateRegistration registration,
        CancellationToken token)
    {
        var scope = request.Scope;
        var version = registration.Version;
        var binding = registration.Bindings.Single();
        if (scope != version.Scope || binding.DocumentId != request.DocumentId)
            throw new UnauthorizedAccessException("The learned sources do not match the confirmed workbook.");
        var prefix = TemplateHistoryMemoryService.ObservationPrefix + "batch:" +
            TemplateMemoryCompatibility.Hash(new { version.TemplateId, request.DocumentId }) + ":";
        var batches = await learning.LearnAsync(request, version.TemplateId, registration, token);
        var activeSources = batches.SelectMany(batch => batch.Sources).Select(SourceKey).ToHashSet(StringComparer.Ordinal);
        var selected = request.Analysis.ReferenceSheetNames.ToHashSet(StringComparer.Ordinal);
        var existingSheets = request.Analysis.Document.Sheets.Select(sheet => sheet.Name).ToHashSet(StringComparer.Ordinal);
        var fields = version.Definition.GetAllFields().Where(field =>
            binding.Target.Fields.GetValueOrDefault(field.Id)?.State == FieldBindingState.Bound)
            .ToDictionary(field => field.Id, field => field.Name, StringComparer.Ordinal);
        string SourceKey(TemplateLearningSource source) => prefix + source.Id + ":" + source.SourceVersion + ":";

        IReadOnlySet<string> Removed(MemorySnapshot state) => state.Analyses.Where(record =>
            record.SourceId.StartsWith(prefix, StringComparison.Ordinal) && record.TemplateSource is { } source &&
            (!existingSheets.Contains(source.SheetName) || (selected.Contains(source.SheetName) &&
                !activeSources.Contains(record.SourceId[..(record.SourceId.LastIndexOf(':') + 1)]))))
            .Select(record => record.SourceId).ToHashSet(StringComparer.Ordinal);

        if (store is not IMemoryAuthorizationStore authority)
            throw new InvalidOperationException("An authoritative authorization snapshot is required.");
        var original = await authority.LoadCurrentAsync(scope, token) ?? MemorySnapshot.CreateEmpty(scope);
        if (original.Scope != scope) throw new UnauthorizedAccessException("Memory ownership mismatch.");
        var removed = Removed(original);
        var snapshot = SourceMemoryLearningService.ApplySources(original, [], removed);
        var known = snapshot.Analyses.Select(record => record.SourceId).ToHashSet(StringComparer.Ordinal);
        var proposals = batches.SelectMany(batch =>
        {
            var sources = batch.Sources.ToDictionary(source => source.Id, StringComparer.Ordinal);
            return batch.Suggestions.Select(suggestion =>
            {
                var source = sources[suggestion.SourceId];
                string hash = TemplateMemoryCompatibility.Hash(new { suggestion.Kind, suggestion.Title, suggestion.Content, suggestion.SuggestedFieldId });
                return new Candidate(SourceKey(source) + hash, source, suggestion);
            });
        }).DistinctBy(candidate => candidate.Key).Where(candidate => !known.Contains(candidate.Key)).ToArray();
        var contracts = TemplateMemoryCompatibility.Fields(version);
        var context = new MemoryContextRequest
        {
            Scope = scope, DocumentId = request.DocumentId, TemplateRegistrationId = version.TemplateId,
            TaskDescription = version.Definition.Name, IncludeSharedMemory = false, BeforeDate = binding.Period
        };
        var applicable = TemplateMemoryAccessService.SelectHistory(snapshot, context, version, selected).Entries
            .Where(entry => entry.TemplateMemory?.Grant is { } grant &&
                MemoryAccessPolicy.CanUseTemplateEntry(entry, context, grant.Use, contracts))
            .Select(entry => (Field: entry.TemplateMemory!.FieldId, entry.TemplateMemory.Kind, entry.Content));
        // Different wording is a reason for comparison, never an automatic rejection or grant.
        var conflicts = proposals.Where(candidate => candidate.Suggestion.SuggestedFieldId is not null)
            .Select(candidate => (Field: candidate.Suggestion.SuggestedFieldId!, candidate.Suggestion.Kind,
                candidate.Suggestion.Content))
            .Concat(applicable)
            .Where(item => item.Kind is TemplateMemoryKind.FieldRule or TemplateMemoryKind.StableFact or TemplateMemoryKind.WritingStyle)
            .GroupBy(item => (item.Field, item.Kind))
            .Where(group => group.Select(item => item.Content.Trim().Normalize()).Distinct().Skip(1).Any())
            .Select(group => group.Key).ToHashSet();

        var groups = proposals.GroupBy(candidate => candidate.Suggestion.SuggestedFieldId is null ? candidate.Key :
                TemplateMemoryCompatibility.Hash(new { candidate.Suggestion.Kind, candidate.Suggestion.SuggestedFieldId,
                    candidate.Suggestion.Title, candidate.Suggestion.Content, candidate.Source.Text }))
            .ToDictionary(group => new Guid(SHA256Key(group.Key)), group => group.ToArray());
        var pending = groups.Select(pair =>
        {
            var (id, group) = pair;
            var primary = group[0];
            var suggestion = primary.Suggestion;
            return new TemplatePendingReview(id, 0, "", group.Select(item => Location(item.Source)).Distinct().ToArray(),
                suggestion.Content, primary.Source.Text, suggestion.Kind, suggestion.SuggestedFieldId, fields,
                suggestion.SuggestedFieldId is { } field && conflicts.Contains((field, suggestion.Kind)));
        }).ToArray();

        return new Review(pending, removed.Count > 0, ApplyAsync);

        async Task ApplyAsync(IReadOnlyList<TemplateMemoryReviewChoice> choices, CancellationToken ct)
        {
            var current = await registry.LoadAsync(scope, version.TemplateId, cancellationToken: ct);
            var currentBinding = current?.Bindings.SingleOrDefault(item =>
                item.DocumentId == binding.DocumentId && item.Target.SheetName == binding.Target.SheetName);
            if (current?.Version.Number != version.Number || currentBinding is null ||
                TemplateMemoryCompatibility.Hash(currentBinding) != TemplateMemoryCompatibility.Hash(binding))
                throw new InvalidOperationException("確認中にテンプレートが変更されました。");
            ct.ThrowIfCancellationRequested();
            var mapped = choices.Where(choice => !groups.ContainsKey(choice.EntryId)).ToDictionary(choice => choice.EntryId);
            var changes = choices.Where(choice => groups.ContainsKey(choice.EntryId)).SelectMany(choice =>
            {
                if (!groups.TryGetValue(choice.EntryId, out var group) || choice.ExpectedRevision != 0 ||
                    (!choice.Approved && choice.PermittedUse is not null) || choice.ExpiresAt is not null)
                    throw new InvalidDataException("学習内容の確認結果が正しくありません。");
                var records = group.Select(candidate => new MemoryAnalysisRecord
                {
                    SourceId = candidate.Key, DocumentId = request.DocumentId, ContentHash = candidate.Source.SourceVersion,
                    AnalyzerVersion = "template-history-batch-v1",
                    TemplateSource = new(version.TemplateId, candidate.Source.SheetName, request.DocumentId)
                });
                if (!choice.Approved) return records.Select(record => (Record: record, Entries: Array.Empty<MemoryEntry>()));
                if (choice.FieldId is not { } field || !fields.ContainsKey(field))
                    throw new InvalidDataException("学習内容に対応する記入項目を選択してください。");
                var candidate = group[0];
                var info = new TemplateMemoryInfo(candidate.Suggestion.Kind, field, version.Number, contracts[field]);
                if (choice.PermittedUse is { } use)
                {
                    if (!info.Supports(use)) throw new InvalidDataException("学習内容の用途が正しくありません。");
                    info = info with { Grant = new(use, DateTimeOffset.UtcNow) };
                }
                MemoryEntry[] entries =
                [
                    new()
                    {
                        Scope = scope, TemplateRegistrationId = version.TemplateId, DocumentId = request.DocumentId,
                        SourceReference = candidate.Key, Source = MemorySource.AiInference, Status = MemoryStatus.Confirmed,
                        Title = candidate.Suggestion.Title.Trim(), Content = candidate.Suggestion.Content.Trim(),
                        Category = TemplateMemoryCompatibility.Category(info.Kind), Evidence = candidate.Source.Text, TemplateMemory = info
                    }
                ];
                return records.Select(record => (Record: record, Entries: entries));
            }).ToArray();
            if (changes.Select(change => change.Record.SourceId).Distinct(StringComparer.Ordinal).Count() != changes.Length)
                throw new InvalidDataException("学習内容の確認結果が重複しています。");

            var next = SourceMemoryLearningService.ApplySources(original, changes, removed);
            if (mapped.Count > 0)
                next = TemplateMemoryAccessService.ApplyReviews(next, version.TemplateId, mapped, contracts);
            if (ReferenceEquals(next, original)) return;
            ct.ThrowIfCancellationRequested();
            await store.SaveAsync(next, original.Version, "Review template source batches", ct);
        }
    }

    private static string Location(TemplateLearningSource source)
    {
        var coordinate = source.ShapeId is { } shape ? $"図形 {shape}" :
            $"R{source.Range!.Start.Row}C{source.Range.Start.Column}";
        return $"{source.SheetName} · {coordinate}（{source.Offset + 1}–{source.Offset + source.Text.Length}文字目）";
    }

    private static byte[] SHA256Key(string value) =>
        Convert.FromHexString(TemplateMemoryCompatibility.Hash(value))[..16];

    private sealed record Candidate(string Key, TemplateLearningSource Source, TemplateLearningSuggestion Suggestion);
    internal sealed record Review(IReadOnlyList<TemplatePendingReview> Candidates, bool HasRemovals,
        Func<IReadOnlyList<TemplateMemoryReviewChoice>, CancellationToken, Task> ApplyAsync);
}
