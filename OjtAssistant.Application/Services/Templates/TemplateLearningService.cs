using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.Documents;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Templates;

namespace OjtAssistant.Application.Services.Templates;

public sealed record TemplateLearningRequest(
    MemoryScope Scope,
    string DocumentId,
    string ContentVersion,
    TemplateAnalysisRequest Analysis,
    DateOnly? Period = null);

public sealed record TemplateProposal(
    TemplateDefinition Definition,
    IReadOnlyList<TemplateFieldEvidence> Evidence,
    bool FromCache);

public sealed record TemplateSheetMapping(
    CellRange Layout,
    IReadOnlyList<CellPosition> FixedLabels,
    IReadOnlyDictionary<string, FieldBinding> Fields);

public sealed record TemplateBindingReview(
    TemplateSheetMapping Target,
    IReadOnlyDictionary<string, TemplateSheetMapping> History,
    string ConfirmedBy,
    DateTimeOffset ConfirmedAt);

public sealed record TemplateCandidate(TemplateRegistration Registration, TemplateWorkbookBinding? ReusableBinding);

public sealed class TemplateLearningService(CachedTemplateAnalysisService analysis, ITemplateRegistry registry)
{
    private readonly TemplateAnalysisOptions _options = new();

    public async Task<TemplateProposal> AnalyzeAsync(TemplateLearningRequest request, bool refresh = false,
        CancellationToken cancellationToken = default)
    {
        ValidateIdentity(request);
        var (definition, fromCache) = await analysis.AnalyzeAsync(request.Scope, request.Analysis with
        {
            StructureOnlyReferences = true
        }, refresh, cancellationToken);

        var evidence = definition.GetAllFields().SelectMany(field => (field.Evidence ?? []).Select(reference =>
            new TemplateFieldEvidence(field.Id, reference.Kind, request.DocumentId, reference.SheetName,
                reference.Range, request.ContentVersion, reference.ShapeId))).ToArray();
        return new TemplateProposal(definition, Array.AsReadOnly(evidence), fromCache);
    }

    public async Task<TemplateRegistration?> TryReuseAsync(TemplateLearningRequest request, Guid templateId,
        CancellationToken cancellationToken = default)
    {
        var (target, history) = SelectSheets(request);
        var saved = await registry.LoadAsync(request.Scope, templateId, cancellationToken: cancellationToken);
        if (saved is null)
            return null;

        var binding = FindReusableBinding(request, target, history, saved);
        return binding is null ? null : saved with { Bindings = [binding] };
    }

    public async Task<IReadOnlyList<TemplateCandidate>> FindCandidatesAsync(TemplateLearningRequest request,
        CancellationToken cancellationToken = default, bool useSavedReferences = false)
    {
        var (target, history) = SelectSheets(request);
        var candidates = new List<TemplateCandidate>();
        await foreach (var saved in registry.ReadLatestAsync(request.Scope, cancellationToken))
        {
            var references = history;
            var prior = saved.Bindings.SingleOrDefault(binding =>
                binding.DocumentId == request.DocumentId && binding.Target.SheetName == target.Name);
            if (useSavedReferences && prior is not null)
                references = request.Analysis.Document.Sheets.Where(sheet => !sheet.IsHidden &&
                    prior.History.Any(reference => reference.SheetName == sheet.Name)).ToArray();
            var reusable = FindReusableBinding(request with { Period = request.Period ?? prior?.Period }, target, references, saved);
            if (reusable is not null || saved.Bindings.Any(binding => binding.DocumentId == request.DocumentId ||
                ConfirmedTemplateBinding.MatchesCurrentSheet(target, binding.Target with { SheetName = target.Name },
                    historical: false)))
                candidates.Add(new(saved, reusable));
        }
        return candidates.OrderByDescending(item => item.ReusableBinding is not null)
            .ThenBy(item => item.Registration.Version.Definition.Name, StringComparer.Ordinal)
            .ThenBy(item => item.Registration.Version.TemplateId).ToArray();
    }

    private static TemplateWorkbookBinding? FindReusableBinding(TemplateLearningRequest request, DocumentSheet target,
        DocumentSheet[] history, TemplateRegistration saved)
    {
        var binding = saved.Bindings.SingleOrDefault(item => item.DocumentId == request.DocumentId &&
            item.Target.SheetName == target.Name);
        if (binding is null || binding.Period != request.Period ||
            !binding.History.Select(item => item.SheetName).ToHashSet(StringComparer.Ordinal)
                .SetEquals(history.Select(sheet => sheet.Name)))
            return null;

        if (!ConfirmedTemplateBinding.MatchesCurrentSheet(target, binding.Target, historical: false) ||
            history.Any(sheet => !ConfirmedTemplateBinding.MatchesCurrentSheet(sheet,
                binding.History.Single(item => item.SheetName == sheet.Name), historical: true)))
            return null;

        return binding;
    }

    public async Task<IReadOnlyDictionary<string, FieldFillFrequency>?> ReadHistoricalFrequencyAsync(
        TemplateLearningRequest request, Guid templateId,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string?>>? confirmedInputsBySheet = null,
        CancellationToken cancellationToken = default)
    {
        var saved = await TryReuseAsync(request, templateId, cancellationToken);
        if (saved is null)
            return null;

        var workbook = saved.Bindings.Single();
        var history = workbook.History.Select(mapping =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var sheet = request.Analysis.Document.Sheets.Single(sheet => sheet.Name == mapping.SheetName);
            var cells = sheet.Cells.ToDictionary(cell => cell.Position);
            var values = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (var (id, field) in mapping.Fields)
            {
                if (field.Range is not { } range)
                    continue;
                var cell = cells.GetValueOrDefault(range.Start);
                values[id] = cell is null || cell.IsEmpty ? null :
                    string.IsNullOrEmpty(cell.RawValue) ? cell.DisplayText : cell.RawValue;
            }
            return (mapping.SheetName, Values: values);
        }).ToArray();

        var emptyInputs = new Dictionary<string, string?>();
        return saved.Version.Definition.GetAllFields().ToDictionary(field => field.Id, field =>
            FieldFillFrequency.FromObservations(history.Select(sample =>
            {
                if (!sample.Values.TryGetValue(field.Id, out var value))
                    return (null, null);
                var inputs = confirmedInputsBySheet?.GetValueOrDefault(sample.SheetName) ?? emptyInputs;
                bool? applies = saved.Version.Conditions.TryGetValue(field.Id, out var condition)
                    ? condition.Evaluate(inputs, sample.Values) : true;
                return (applies, value);
            })), StringComparer.Ordinal);
    }

    public async Task<TemplateRegistration> ApproveAsync(TemplateLearningRequest request, TemplateDefinition reviewedDefinition,
        IReadOnlyDictionary<string, FieldCondition> conditions, TemplateBindingReview review,
        Guid? templateId = null, int expectedVersion = 0, CancellationToken cancellationToken = default)
    {
        var (target, history) = SelectSheets(request);
        // Reviewed definitions are explicit input, independent of cached AI proposals.
        new TemplateDefinitionValidator().Validate(reviewedDefinition, request.Analysis);
        var canonicalRanges = reviewedDefinition.GetAllFields().Select(field => field.Range);
        var fingerprint = TemplateStructureFingerprint.Compute(target, review.Target.Layout,
            review.Target.FixedLabels, canonicalRanges);
        TemplateVersion? current = null;
        if (templateId is { } id)
        {
            current = (await LoadExpectedAsync(request.Scope, id, expectedVersion, cancellationToken)).Version;
        }
        else if (expectedVersion != 0)
            throw new ArgumentOutOfRangeException(nameof(expectedVersion));

        foreach (var field in reviewedDefinition.GetAllFields())
        {
            if (!review.Target.Fields.TryGetValue(field.Id, out var mapping) || mapping is null ||
                (mapping.State == FieldBindingState.Bound && mapping.Range != field.Range))
                throw new TemplateAnalysisException("Approved target mappings must agree with the reviewed coordinates.");
        }

        (reviewedDefinition, conditions, review) = AssignFieldIds(current, reviewedDefinition, conditions, review);
        var version = current is null
            ? TemplateVersion.Register(request.Scope, reviewedDefinition, fingerprint, conditions,
                review.ConfirmedBy, review.ConfirmedAt)
            : current.PublishNext(reviewedDefinition, fingerprint, conditions, review.ConfirmedBy, review.ConfirmedAt);
        var binding = CreateBinding(request, version, review, target, history);
        await registry.PublishAsync(version, binding, cancellationToken);
        return new TemplateRegistration(version, [binding], binding.DocumentId, binding.ContentVersion);
    }

    private static (TemplateDefinition, IReadOnlyDictionary<string, FieldCondition>, TemplateBindingReview) AssignFieldIds(
        TemplateVersion? current, TemplateDefinition definition, IReadOnlyDictionary<string, FieldCondition> conditions,
        TemplateBindingReview review)
    {
        var newIds = definition.GetAllFields().Where(field => current?.PublishedTypes.ContainsKey(field.Id) != true)
            .ToDictionary(field => field.Id, _ => Guid.NewGuid().ToString("N"), StringComparer.Ordinal);
        if (newIds.Count == 0)
            return (definition, conditions, review);

        string StableId(string id) => newIds.GetValueOrDefault(id, id);
        var approved = new TemplateDefinition
        {
            Name = definition.Name, DocumentType = definition.DocumentType, Description = definition.Description,
            TargetSheetName = definition.TargetSheetName, ReferenceSheetNames = definition.ReferenceSheetNames,
            GeneralInstructions = definition.GeneralInstructions,
            Sections = definition.Sections.Select(section => new TemplateSection
            {
                Id = section.Id, Name = section.Name, Description = section.Description,
                Fields = section.Fields.Select(field => newIds.ContainsKey(field.Id) ? new TemplateField
                {
                    Id = StableId(field.Id), Name = field.Name, Description = field.Description, Range = field.Range,
                    DataType = field.DataType, IsRequired = field.IsRequired, MinValue = field.MinValue,
                    MaxValue = field.MaxValue, MaxLength = field.MaxLength, Instructions = field.Instructions,
                    Evidence = field.Evidence, AllowHistoricalDraft = field.AllowHistoricalDraft,
                    UseMiddleDotBullets = field.UseMiddleDotBullets, OmitFinalPeriod = field.OmitFinalPeriod
                } : field).ToArray()
            }).ToArray()
        };
        TemplateSheetMapping Remap(TemplateSheetMapping sheet) => sheet with
        {
            Fields = sheet.Fields.ToDictionary(pair => StableId(pair.Key), pair => pair.Value, StringComparer.Ordinal)
        };
        return (approved, conditions.ToDictionary(pair => StableId(pair.Key), pair => pair.Value.FromField
            ? pair.Value with { InputId = StableId(pair.Value.InputId) } : pair.Value, StringComparer.Ordinal),
            review with
            {
                Target = Remap(review.Target),
                History = review.History.ToDictionary(pair => pair.Key, pair => Remap(pair.Value), StringComparer.Ordinal)
            });
    }

    public async Task<TemplateRegistration> RebindAsync(TemplateLearningRequest request, Guid templateId,
        int expectedVersion, TemplateBindingReview review, CancellationToken cancellationToken = default)
    {
        var (target, history) = SelectSheets(request);
        var saved = await LoadExpectedAsync(request.Scope, templateId, expectedVersion, cancellationToken);
        var binding = CreateBinding(request, saved.Version, review, target, history);
        await registry.SaveBindingAsync(request.Scope, templateId, expectedVersion, binding, cancellationToken);
        return saved with { Bindings = [binding] };
    }

    private async Task<TemplateRegistration> LoadExpectedAsync(MemoryScope scope, Guid templateId, int expectedVersion,
        CancellationToken cancellationToken)
    {
        var saved = await registry.LoadAsync(scope, templateId, cancellationToken: cancellationToken);
        if (saved is null || saved.Version.Number != expectedVersion)
            throw new TemplateVersionConflictException(expectedVersion, saved?.Version.Number ?? 0);
        return saved;
    }

    private (DocumentSheet Target, DocumentSheet[] History) SelectSheets(TemplateLearningRequest request)
    {
        ValidateIdentity(request);
        return new SpreadsheetContextBuilder(_options).SelectSheets(request.Analysis);
    }

    private static void ValidateIdentity(TemplateLearningRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Scope);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.DocumentId);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.ContentVersion);
    }

    private static TemplateWorkbookBinding CreateBinding(TemplateLearningRequest request, TemplateVersion version,
        TemplateBindingReview review, DocumentSheet target, DocumentSheet[] history)
    {
        if (!review.History.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(history.Select(sheet => sheet.Name)))
            throw new TemplateAnalysisException("Historical mappings must match the selected sheets.");

        var targetBinding = Confirm(target, review.Target, false);
        var references = history.Select(sheet => Confirm(sheet, review.History[sheet.Name], true)).ToArray();
        return new TemplateWorkbookBinding(request.DocumentId, request.ContentVersion, request.Period,
            review.ConfirmedBy, review.ConfirmedAt, targetBinding, Array.AsReadOnly(references));

        TemplateSheetBinding Confirm(DocumentSheet sheet, TemplateSheetMapping mapping, bool historical)
        {
            var binding = new ConfirmedTemplateBinding(version, request.DocumentId, sheet, mapping.Layout,
                mapping.FixedLabels, mapping.Fields, review.ConfirmedBy, review.ConfirmedAt, request.Period, historical);
            return new TemplateSheetBinding(binding.SheetName, binding.Layout, binding.FixedLabels, binding.Fields,
                TemplateStructureFingerprint.AlgorithmVersion, binding.Fingerprint.Hash);
        }
    }

}
