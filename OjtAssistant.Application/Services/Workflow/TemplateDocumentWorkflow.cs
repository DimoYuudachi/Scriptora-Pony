using System.Globalization;
using OjtAssistant.Application.Services.Generation;
using OjtAssistant.Application.Services.Memory;
using OjtAssistant.Application.Services.Templates;
using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.Generation;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Templates;
using OjtAssistant.Core.Models.Workflow;
using OjtAssistant.Core.Models.Writing;

namespace OjtAssistant.Application.Services.Workflow;

public sealed record TemplateDocumentSelection(MemoryScope Scope, Guid TemplateId, string DocumentId, string SourcePath,
    string TargetSheet, IReadOnlyList<string> ReferenceSheets, DateOnly? Period, int? ExpectedVersion = null);

public sealed record TemplateDocumentInput(IReadOnlyList<TemplateCurrentFact> Facts,
    IReadOnlyDictionary<string, string?> ConfirmedInputs, string InputCulture,
    MemoryProcessingMode ProcessingMode, MemorySensitivity MaximumSensitivity,
    bool AllowExternalProcessing = false, string Instructions = "");

public sealed class TemplateDocumentWorkflow(IDocumentWorkflowService documents, ISpreadsheetReader reader,
    TemplateLearningService templates, TemplateMemoryAccessService memories, WorkflowRecoveryService recovery,
    IWorkflowCheckpointStore checkpoints, IMemoryStore memoryStore, TemplateHistoryMemoryService? history = null,
    TemplateBatchMemoryReviewService? batchReview = null)
{
    private readonly WorkflowPublisher _publisher = new(documents, recovery);

    public Task<WorkflowDraft> GenerateAsync(TemplateDocumentSelection selection, TemplateDocumentInput input,
        CancellationToken cancellationToken = default) => GenerateAsync(selection, input, null, null, null, cancellationToken);

    internal async Task<WorkflowDraft> GenerateAsync(TemplateDocumentSelection selection, TemplateDocumentInput input,
        Action? synchronizing, Action? generating,
        Func<IReadOnlyList<TemplatePendingReview>, CancellationToken, Task<IReadOnlyList<TemplateMemoryReviewChoice>>>? reviewHistory,
        CancellationToken cancellationToken = default)
    {
        var (registration, learning) = await LoadBindingAsync(selection, cancellationToken);
        var sourceHash = learning.ContentVersion;
        var version = registration.Version;
        var binding = registration.Bindings.Single();
        var definition = Project(version.Definition, binding);
        var fields = definition.GetAllFields().ToDictionary(field => field.Id, StringComparer.Ordinal);
        var culture = CultureInfo.GetCultureInfo(input.InputCulture);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var facts = new List<TemplateCurrentFact>();
        foreach (var fact in input.Facts)
        {
            if (fact is null || fact.Fact is null || string.IsNullOrWhiteSpace(fact.Fact.Id) || !ids.Add(fact.Fact.Id) ||
                (fact.FieldId is not null && !fields.ContainsKey(fact.FieldId)))
                throw new InvalidDataException("Current facts must be unique and refer to bound fields.");
            if (string.IsNullOrWhiteSpace(fact.Fact.Content))
                continue;
            // Source notes can describe a value without already being a valid Excel cell value.
            var content = fact.Fact.Content.Trim();
            if (fact.FieldId is { } fieldId && fields[fieldId] is { DataType: not FieldDataType.Text } field)
            {
                try { content = TemplateCellValue.Normalize(content, field, culture); }
                catch (InvalidDataException) { /* Preserve the original note for the draft. */ }
            }
            facts.Add(fact with { Fact = fact.Fact with { Content = content } });
        }

        if (history is not null && MemoryAccessPolicy.CanProcess(input.ProcessingMode, input.AllowExternalProcessing))
        {
            if (binding.History.Count > 0) synchronizing?.Invoke();
            var authorized = learning with { Analysis = learning.Analysis with { AllowAiProcessing = true } };
            var snapshot = await history.SynchronizeAsync(authorized,
                selection.TemplateId, observerId: selection.DocumentId, completeWorkbook: true,
                cancellationToken: cancellationToken, expectedMode: input.ProcessingMode);
            var review = batchReview is not null && reviewHistory is not null
                ? await batchReview.PrepareAsync(authorized, registration, cancellationToken) : null;
            if (reviewHistory is not null)
            {
                var sourceSheets = snapshot.Analyses.Where(record =>
                        record.SourceId.StartsWith(TemplateHistoryMemoryService.ObservationPrefix, StringComparison.Ordinal) &&
                        record.DocumentId == selection.DocumentId && record.TemplateSource?.TemplateId == version.TemplateId &&
                        selection.ReferenceSheets.Contains(record.TemplateSource.SheetName, StringComparer.Ordinal))
                    .SelectMany(record => record.EntryIds.Select(id => (Id: id, record.TemplateSource!.SheetName)))
                    .ToLookup(item => item.Id, item => item.SheetName);
                var compatible = TemplateMemoryCompatibility.Fields(version);
                var pending = snapshot.Entries.Where(entry => entry.Status == MemoryStatus.PendingReview &&
                    entry.TemplateMemory is { } info && sourceSheets.Contains(entry.Id) && fields.ContainsKey(info.FieldId) &&
                    compatible.GetValueOrDefault(info.FieldId) == info.CompatibilityHash)
                    .Select(entry => new TemplatePendingReview(entry.Id, entry.Revision, fields[entry.TemplateMemory!.FieldId].Name,
                        sourceSheets[entry.Id].Distinct(StringComparer.Ordinal).ToArray(), entry.Content, entry.Evidence,
                        entry.TemplateMemory.Kind)).Concat(review?.Candidates ?? []).ToArray();
                if (pending.Length > 0 || review?.HasRemovals == true)
                {
                    IReadOnlyList<TemplateMemoryReviewChoice> choices = pending.Length == 0 ? [] :
                        await reviewHistory(pending, cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();
                    var idsToReview = pending.Select(item => item.Id).ToHashSet();
                    if (choices.Any(choice => !idsToReview.Contains(choice.EntryId)))
                        throw new UnauthorizedAccessException("The memory review does not match the current selection.");
                    if (choices.Count > 0 || review?.HasRemovals == true)
                    {
                        if (sourceHash != await DocumentWorkflowService.CalculateHashAsync(selection.SourcePath, cancellationToken))
                            throw new InvalidDataException("The source file changed while reviewing the memories.");
                        if (review is not null)
                            await review.ApplyAsync(choices, cancellationToken);
                        else
                            await memories.ReviewAsync(selection.Scope, version.TemplateId, choices, cancellationToken);
                    }
                }
            }
        }
        generating?.Invoke();
        var memory = await ReadMemoryAsync(version, selection.DocumentId, selection.Period, input.ProcessingMode,
            input.MaximumSensitivity, input.AllowExternalProcessing, facts, fields.Keys.ToHashSet(StringComparer.Ordinal),
            binding.History.Select(sheet => sheet.SheetName).ToHashSet(StringComparer.Ordinal), cancellationToken);
        var context = new TemplateGenerationContext(version.TemplateId, version.Number, selection.DocumentId,
            BindingHash(binding), selection.Period, culture.Name, Array.AsReadOnly(binding.History.Select(sheet => sheet.SheetName).ToArray()),
            Array.AsReadOnly(version.Definition.GetAllFields().Where(field => field.IsRequired).Select(field => field.Id).ToArray()),
            version.Conditions, new System.Collections.ObjectModel.ReadOnlyDictionary<string, string?>(
                new Dictionary<string, string?>(input.ConfirmedInputs, StringComparer.Ordinal)), facts.AsReadOnly(), memory,
            input.ProcessingMode, input.MaximumSensitivity, input.AllowExternalProcessing);
        return await documents.GenerateDraftAsync(selection.SourcePath, new ContentGenerationRequest
        {
            Scope = selection.Scope, TemplateId = version.TemplateId.ToString("N"), Template = definition,
            // Legacy generation contracts remain non-null. The template protocol sends context.Period.
            TargetDate = selection.Period.GetValueOrDefault(), ExpectedSourceHash = sourceHash,
            DocumentId = selection.DocumentId, TemplateContext = context, AdditionalInstructions = input.Instructions,
            ProcessingMode = input.ProcessingMode, MaximumSensitivity = input.MaximumSensitivity,
            AllowExternalProcessing = input.AllowExternalProcessing,
            TargetFieldIds = fields.Keys.ToArray()
        }, cancellationToken);
    }

    public async Task<WorkflowCheckpoint> ApproveAsync(MemoryScope scope, Guid draftId, long expectedRevision,
        IReadOnlyList<TemplateReviewChoice> choices, CancellationToken cancellationToken = default)
    {
        var checkpoint = await LoadAsync(scope, draftId, cancellationToken);
        if (checkpoint.IsCompleted || checkpoint.PendingOutputHash is not null)
            throw new InvalidOperationException("A published or pending export must be resolved before changing its approval.");
        return await recovery.SaveReviewAsync(scope, draftId, expectedRevision,
            TemplateDraftReview.Approve(checkpoint.Draft, choices), cancellationToken);
    }

    public async Task<WorkflowCheckpoint> PublishAsync(MemoryScope scope, Guid draftId, long expectedRevision,
        string path, CancellationToken cancellationToken = default)
    {
        await using var lease = memoryStore is IMemoryAnalysisLock locks
            ? await locks.AcquireAnalysisLockAsync(scope, "template-export:" + draftId, cancellationToken)
            : throw new InvalidOperationException("A cross-process export lock is required.");
        var checkpoint = await LoadAsync(scope, draftId, cancellationToken);
        if (checkpoint.IsCompleted || checkpoint.PendingOutputHash is not null)
        {
            if (!string.Equals(checkpoint.OutputFilePath, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The draft has another pending or published destination.");
            var published = await recovery.RecoverPublishedExportAsync(checkpoint, cancellationToken);
            if (published is not null)
                return published;
        }
        if (checkpoint.Revision != expectedRevision)
            throw new InvalidOperationException("The review was changed before export.");

        await ValidateBindingAsync(checkpoint.Draft, cancellationToken);
        return await _publisher.PublishAsync(checkpoint, path, _ => { }, cancellationToken);
    }

    public async Task<WorkflowCheckpoint> ResumeAsync(MemoryScope scope, Guid draftId, CancellationToken cancellationToken = default)
    {
        var checkpoint = await LoadAsync(scope, draftId, cancellationToken);
        var published = await recovery.RecoverPublishedExportAsync(checkpoint, cancellationToken);
        if (published is not null)
            return published;
        await ValidateBindingAsync(checkpoint.Draft, cancellationToken);
        return checkpoint;
    }

    private async Task<WorkflowCheckpoint> LoadAsync(MemoryScope scope, Guid draftId, CancellationToken token)
    {
        var checkpoint = await checkpoints.LoadAsync(scope, draftId, token) ?? throw new KeyNotFoundException("Unknown draft.");
        if (checkpoint.Draft.Scope != scope || checkpoint.Draft.Id != draftId || checkpoint.Draft.TemplateContext is null)
            throw new UnauthorizedAccessException("A template draft in the active scope is required.");
        return checkpoint;
    }

    internal async Task ValidateBindingAsync(WorkflowDraft draft, CancellationToken token)
    {
        var context = draft.TemplateContext!;
        var selection = new TemplateDocumentSelection(draft.Scope, context.RegistrationId, context.DocumentId,
            draft.SourceFilePath, draft.Template.TargetSheetName, context.ReferenceSheets, context.Period);
        var (current, learning) = await LoadBindingAsync(selection, token);
        if (draft.SourceFileHash != learning.ContentVersion || context.Version != current.Version.Number ||
            context.BindingHash != BindingHash(current.Bindings.Single()) ||
            TemplateDraftReview.Hash(draft.Template) != TemplateDraftReview.Hash(Project(current.Version.Definition, current.Bindings.Single())))
            throw new InvalidDataException("The source file, template version or confirmed mapping has changed.");

    }

    private async Task<(TemplateRegistration Registration, TemplateLearningRequest Learning)> LoadBindingAsync(
        TemplateDocumentSelection selection, CancellationToken token)
    {
        var path = Path.GetFullPath(selection.SourcePath);
        var hash = await DocumentWorkflowService.CalculateHashAsync(path, token);
        var document = await Task.Run(() => reader.Read(path), token);
        if (hash != await DocumentWorkflowService.CalculateHashAsync(path, token))
            throw new InvalidDataException("The source file changed while reading its binding.");

        var learning = new TemplateLearningRequest(selection.Scope, selection.DocumentId, hash,
            new TemplateAnalysisRequest
            {
                Document = document, TargetSheetName = selection.TargetSheet,
                ReferenceSheetNames = selection.ReferenceSheets
            }, selection.Period);
        var binding = await templates.TryReuseAsync(learning, selection.TemplateId, token);
        if (binding is null || selection.ExpectedVersion is { } expected && expected != binding.Version.Number)
            throw new InvalidDataException("The current workbook has no reusable confirmed binding for the selected version.");
        return (binding, learning);
    }

    private Task<IReadOnlyList<TemplateMemoryReference>> ReadMemoryAsync(TemplateVersion version, string document,
        DateOnly? period, MemoryProcessingMode mode, MemorySensitivity sensitivity, bool external,
        IReadOnlyList<TemplateCurrentFact> facts, IReadOnlySet<string> targetFields, IReadOnlySet<string> historySheets,
        CancellationToken token)
    {
        return facts.Count == 0 || !MemoryAccessPolicy.CanProcess(mode, external)
            ? Task.FromResult<IReadOnlyList<TemplateMemoryReference>>([]) :
            memories.ReadForGenerationAsync(new MemoryContextRequest
            {
                Scope = version.Scope, DocumentId = document, BeforeDate = period, TaskDescription = version.Definition.Name,
                ProcessingMode = mode, MaximumSensitivity = sensitivity, AllowExternalProcessing = external
            }, version, targetFields, historySheets, token);
    }

    private static string BindingHash(TemplateWorkbookBinding binding) => TemplateDraftReview.Hash(new
    {
        binding.DocumentId, binding.Period, binding.ConfirmedAt, binding.ConfirmedBy,
        Target = Describe(binding.Target),
        History = binding.History.OrderBy(sheet => sheet.SheetName, StringComparer.Ordinal).Select(Describe)
    });

    private static object Describe(TemplateSheetBinding sheet) => new
    {
        sheet.SheetName, sheet.Layout, sheet.Fingerprint, sheet.FingerprintAlgorithm,
        Fields = sheet.Fields.OrderBy(pair => pair.Key, StringComparer.Ordinal)
    };

    private static TemplateDefinition Project(TemplateDefinition definition, TemplateWorkbookBinding binding) => new()
    {
        Name = definition.Name, Description = definition.Description, DocumentType = definition.DocumentType,
        TargetSheetName = binding.Target.SheetName, ReferenceSheetNames = binding.History.Select(sheet => sheet.SheetName).ToArray(),
        GeneralInstructions = definition.GeneralInstructions,
        Sections = definition.Sections.Select(section => new TemplateSection
        {
            Id = section.Id, Name = section.Name, Description = section.Description,
            Fields = section.Fields.Where(field => binding.Target.Fields[field.Id].State == FieldBindingState.Bound)
                .Select(field => new TemplateField
                {
                    Id = field.Id, Name = field.Name, Range = binding.Target.Fields[field.Id].Range!, DataType = field.DataType,
                    Description = field.Description, Instructions = field.Instructions, IsRequired = field.IsRequired,
                    MinValue = field.MinValue, MaxValue = field.MaxValue, MaxLength = field.MaxLength
                }).ToArray()
        }).ToArray()
    };
}
