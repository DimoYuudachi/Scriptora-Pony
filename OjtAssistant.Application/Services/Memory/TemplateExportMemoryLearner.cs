using OjtAssistant.Application.Services.Generation;
using OjtAssistant.Application.Services.Workflow;
using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.Memory;

namespace OjtAssistant.Application.Services.Memory;

public sealed class TemplateExportMemoryLearner(IMemoryStore store, IWorkflowCheckpointStore checkpoints,
    Func<AiMemoryExtractor> createExtractor)
{
    public async Task<MemorySnapshot> LearnAsync(MemoryScope scope, Guid draftId, CancellationToken cancellationToken = default)
    {
        var checkpoint = await checkpoints.LoadAsync(scope, draftId, cancellationToken);
        if (checkpoint?.Draft.TemplateContext is not { } context || checkpoint.Draft.Scope != scope ||
            !checkpoint.IsCompleted || checkpoint.PublishedOutputHash is null || checkpoint.OutputFilePath is null)
            throw new InvalidOperationException("A verified published template checkpoint is required.");

        var sourceId = "template-export:v1:" + draftId.ToString("N");
        await using var lease = store is IMemoryAnalysisLock locks
            ? await locks.AcquireAnalysisLockAsync(scope, sourceId, cancellationToken)
            : throw new InvalidOperationException("A cross-process source lock is required.");
        var snapshot = await ReadAsync();
        if (snapshot.Analyses.Any(record => record.SourceId == sourceId))
            return snapshot;

        TemplateDraftReview.Validate(checkpoint.Draft, checkpoint.ApprovedFields, publishing: true);
        if (await DocumentWorkflowService.CalculateHashAsync(checkpoint.OutputFilePath, cancellationToken) != checkpoint.PublishedOutputHash)
            throw new InvalidDataException("The published workbook was changed before learning.");

        if (!MemoryAccessPolicy.CanProcess(MemorySensitivity.Internal,
            context.MaximumSensitivity, context.ProcessingMode, context.AllowExternalProcessing))
            return snapshot;

        var fields = checkpoint.Draft.Template.GetAllFields().ToDictionary(field => field.Id, StringComparer.Ordinal);
        var excludedFacts = context.Facts.Where(fact => !MemoryAccessPolicy.CanProcess(fact.Fact.Sensitivity,
            context.MaximumSensitivity, context.ProcessingMode, context.AllowExternalProcessing)).ToArray();
        var excludedIds = excludedFacts.Select(item => item.Fact.Id).ToHashSet(StringComparer.Ordinal);
        if (excludedFacts.Any(item => item.FieldId is null))
            return snapshot;
        var excludedFields = excludedFacts.Select(item => item.FieldId).ToHashSet(StringComparer.Ordinal);
        var inputs = checkpoint.ApprovedFields.Where(field => !excludedFields.Contains(field.FieldId) &&
                (field.EvidenceId is null || !excludedIds.Contains(field.EvidenceId)))
            .Select(field => new TemplateMemoryInput(field.FieldId, fields[field.FieldId].Name, field.Value)).ToArray();
        if (inputs.Length == 0)
            return snapshot;

        var results = await createExtractor().ExtractTemplateAsync(inputs, context.AllowExternalProcessing,
            cancellationToken, context.ProcessingMode);
        var evidence = inputs.ToDictionary(input => input.FieldId, StringComparer.Ordinal);
        var compatibility = TemplateMemoryCompatibility.Fields(checkpoint.Draft.Template, context.Conditions);
        var entries = results.Select(candidate => new MemoryEntry
        {
            Scope = scope, Title = candidate.Title.Trim(), Content = candidate.Content.Trim(),
            Category = TemplateMemoryCompatibility.Category(candidate.Kind), Source = MemorySource.AiInference,
            Evidence = evidence[candidate.FieldId].Text, SourceReference = sourceId,
            DocumentId = context.DocumentId, RecordDate = context.Period, TemplateRegistrationId = context.RegistrationId,
            TemplateMemory = new TemplateMemoryInfo(candidate.Kind, candidate.FieldId, context.Version,
                compatibility[candidate.FieldId])
        }).ToArray();
        var record = new MemoryAnalysisRecord
        {
            SourceId = sourceId, ContentHash = checkpoint.PublishedOutputHash,
            AnalyzerVersion = AiMemoryExtractor.TemplateAnalysisVersion, DocumentId = context.DocumentId,
            RecordDate = context.Period, TemplateSource = new(context.RegistrationId, checkpoint.Draft.Template.TargetSheetName, sourceId)
        };
        var deleted = new HashSet<string>(StringComparer.Ordinal);
        for (int attempt = 0; ; attempt++)
        {
            var next = SourceMemoryLearningService.ApplySources(snapshot, [(record, entries)], deleted);
            try
            {
                return await store.SaveAsync(next, snapshot.Version, "Learn from verified template export", cancellationToken);
            }
            catch (MemoryConcurrencyException) when (attempt < 4)
            {
                snapshot = await ReadAsync();
                if (snapshot.Analyses.Any(item => item.SourceId == sourceId))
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
