using OjtAssistant.Application.Services.Generation;
using OjtAssistant.Application.Services.Workflow;
using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.Memory;

namespace OjtAssistant.Application.Services.Memory;

public sealed class TemplateExportMemoryLearner(IMemoryStore store, IWorkflowCheckpointStore checkpoints,
    Func<AiMemoryExtractor> createExtractor)
{
    internal static string ExportId(Guid draftId) => "template-export:v1:" + draftId.ToString("N");

    public async Task<MemorySnapshot> LearnAsync(MemoryScope scope, Guid draftId, CancellationToken cancellationToken = default)
    {
        var checkpoint = await checkpoints.LoadAsync(scope, draftId, cancellationToken);
        if (checkpoint?.Draft.TemplateContext is not { } context || checkpoint.Draft.Scope != scope ||
            !checkpoint.IsCompleted || checkpoint.PublishedOutputHash is null || checkpoint.OutputFilePath is null)
            throw new InvalidOperationException("A verified published template checkpoint is required.");

        var sourceId = ExportId(draftId);
        await using var lease = store is IMemoryAnalysisLock locks
            ? await locks.AcquireAnalysisLockAsync(scope, sourceId, cancellationToken)
            : throw new InvalidOperationException("A cross-process source lock is required.");
        var snapshot = await ReadAsync();
        var prior = snapshot.Analyses.SingleOrDefault(record => record.SourceId == sourceId);
        var approved = checkpoint.ApprovedFields;
        if (prior is not null)
        {
            // Only legacy exports could have recorded completion after excluding individual facts.
            if (prior.InputHash is not null || prior.AnalyzerVersion != "template-memory-v1" ||
                prior.ContentHash != checkpoint.PublishedOutputHash || prior.DocumentId != context.DocumentId ||
                prior.TemplateSource?.TemplateId != context.RegistrationId) return snapshot;
            var omitted = context.Facts.Where(item => item.Fact.Sensitivity == MemorySensitivity.Restricted ||
                item.Fact.Sensitivity > context.MaximumSensitivity ||
                (context.ProcessingMode == MemoryProcessingMode.ExternalAi &&
                    item.Fact.Sensitivity > MemorySensitivity.Internal)).ToArray();
            var ids = omitted.Select(item => item.Fact.Id).ToHashSet(StringComparer.Ordinal);
            var missing = omitted.Select(item => item.FieldId).ToHashSet(StringComparer.Ordinal);
            var covered = snapshot.Entries.Where(entry => prior.EntryIds.Contains(entry.Id))
                .Select(entry => entry.TemplateMemory?.FieldId).ToHashSet(StringComparer.Ordinal);
            approved = approved.Where(field => !covered.Contains(field.FieldId) &&
                (missing.Contains(field.FieldId) || field.EvidenceId is { } id && ids.Contains(id))).ToArray();
            if (approved.Count == 0) return snapshot;
        }

        TemplateDraftReview.Validate(checkpoint.Draft, checkpoint.ApprovedFields, publishing: true);
        if (await DocumentWorkflowService.CalculateHashAsync(checkpoint.OutputFilePath, cancellationToken) != checkpoint.PublishedOutputHash)
            throw new InvalidDataException("The published workbook was changed before learning.");

        if (!MemoryAccessPolicy.CanProcess(context.ProcessingMode, context.AllowExternalProcessing))
            return snapshot;

        var fields = checkpoint.Draft.Template.GetAllFields().ToDictionary(field => field.Id, StringComparer.Ordinal);
        var inputs = approved
            .Select(field => new TemplateMemoryInput(field.FieldId, fields[field.FieldId].Name, field.Value)).ToArray();
        if (inputs.Length == 0)
            return snapshot;

        var results = await createExtractor().ExtractTemplateAsync(inputs, context.AllowExternalProcessing,
            cancellationToken, context.ProcessingMode);
        var compatibility = TemplateMemoryCompatibility.Fields(checkpoint.Draft.Template, context.Conditions);
        var entries = results.Select(candidate => new MemoryEntry
        {
            Scope = scope, Title = candidate.Title.Trim(), Content = candidate.Content.Trim(),
            Category = TemplateMemoryCompatibility.Category(candidate.Kind), Source = MemorySource.AiInference,
            Evidence = candidate.SourceText, SourceReference = sourceId,
            DocumentId = context.DocumentId, RecordDate = context.Period, TemplateRegistrationId = context.RegistrationId,
            TemplateMemory = new TemplateMemoryInfo(candidate.Kind, candidate.FieldId, context.Version,
                compatibility[candidate.FieldId])
        }).ToArray();
        var record = new MemoryAnalysisRecord
        {
            SourceId = sourceId, ContentHash = checkpoint.PublishedOutputHash, InputHash = checkpoint.PublishedOutputHash,
            AnalyzerVersion = AiMemoryExtractor.TemplateAnalysisVersion, DocumentId = context.DocumentId,
            RecordDate = context.Period, TemplateSource = new(context.RegistrationId, checkpoint.Draft.Template.TargetSheetName, sourceId)
        };
        var deleted = new HashSet<string>(StringComparer.Ordinal);
        for (int attempt = 0; ; attempt++)
        {
            var retained = prior is null ? [] : snapshot.Entries.Where(entry => prior.EntryIds.Contains(entry.Id)).ToArray();
            var next = SourceMemoryLearningService.ApplySources(snapshot, [(record, [.. retained, .. entries])], deleted);
            try
            {
                return await store.SaveAsync(next, snapshot.Version, "Learn from verified template export", cancellationToken);
            }
            catch (MemoryConcurrencyException) when (attempt < 4)
            {
                snapshot = await ReadAsync();
                if (snapshot.Analyses.SingleOrDefault(item => item.SourceId == sourceId)?.Revision != prior?.Revision)
                    return snapshot;
            }
        }

        async Task<MemorySnapshot> ReadAsync()
        {
            var current = await store.LoadAsync(scope, cancellationToken) ?? MemorySnapshot.CreateEmpty(scope);
            return current.Scope == scope ? current : throw new UnauthorizedAccessException("Memory ownership mismatch.");
        }
    }
}
