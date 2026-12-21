using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using OjtAssistant.Core.Models.Documents;
using OjtAssistant.Core.Models.Generation;
using OjtAssistant.Core.Models.Templates;
using OjtAssistant.Core.Models.Workflow;
using OjtAssistant.Core.Models.Writing;

namespace OjtAssistant.Application.Services.Generation;

public sealed record TemplateReviewChoice(string FieldId, string? FactId, string Value)
{
    public TemplateReviewChoice(string fieldId, string value) : this(fieldId, null, value) { }
}

internal static class TemplateDraftReview
{
    internal static bool? Applies(TemplateGenerationContext context, string field,
        IReadOnlyDictionary<string, string?> confirmedFields) =>
        context.Conditions.TryGetValue(field, out var condition)
            ? condition.Evaluate(context.ConfirmedInputs, confirmedFields) : true;

    internal static IReadOnlyList<ApprovedFieldValue> Approve(WorkflowDraft draft, IReadOnlyList<TemplateReviewChoice> choices)
    {
        var context = draft.TemplateContext ?? throw new InvalidOperationException("A template draft is required.");
        var fields = draft.Template.GetAllFields().ToDictionary(field => field.Id, StringComparer.Ordinal);
        var facts = context.Facts.ToDictionary(item => item.Fact.Id, StringComparer.Ordinal);
        var suggestions = draft.Generation.Fields.ToDictionary(item => item.FieldId, StringComparer.Ordinal);
        var culture = CultureInfo.GetCultureInfo(context.InputCulture);
        var stamp = DraftStamp(draft);
        var approved = new List<ApprovedFieldValue>();
        foreach (var choice in choices)
        {
            if (!fields.TryGetValue(choice.FieldId, out var field))
                throw new InvalidDataException("The approved field is not bound.");
            if (string.IsNullOrWhiteSpace(choice.Value))
                continue;

            var fact = choice.FactId is null ? null : facts.GetValueOrDefault(choice.FactId);
            // AI proposals and matching typed facts already use invariant Excel values.
            var inputCulture = suggestions.GetValueOrDefault(field.Id)?.Value == choice.Value ||
                (fact?.FieldId == field.Id && fact.Fact.Content == choice.Value &&
                    IsCanonicalTypedValue(choice.Value, field))
                ? CultureInfo.InvariantCulture : culture;
            var value = TemplateCellValue.Normalize(choice.Value, field, inputCulture);
            approved.Add(new ApprovedFieldValue
            {
                FieldId = field.Id, Position = field.Range.Start, Value = value, EvidenceId = fact?.Fact.Id,
                ApprovalFingerprint = Fingerprint(stamp, field, value, fact?.Fact.Id)
            });
        }
        return approved;
    }

    internal static void Validate(WorkflowDraft draft, IReadOnlyList<ApprovedFieldValue> approved, bool publishing)
    {
        var context = draft.TemplateContext ?? throw new InvalidOperationException("A template draft is required.");
        var fields = draft.Template.GetAllFields().ToDictionary(field => field.Id, StringComparer.Ordinal);
        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        var positions = new HashSet<CellPosition>();
        var stamp = DraftStamp(draft);
        foreach (var item in approved)
        {
            if (item is null || !fields.TryGetValue(item.FieldId, out var field) ||
                item.Position != field.Range.Start || !positions.Add(item.Position) ||
                string.IsNullOrWhiteSpace(item.Value) ||
                item.ApprovalFingerprint != Fingerprint(stamp, field, item.Value, item.EvidenceId) ||
                !values.TryAdd(item.FieldId, item.Value))
                throw new InvalidDataException("The field value or approval has changed.");
        }

        if (!publishing)
            return;
        if (approved.Any(item => Applies(context, item.FieldId, values) != true) ||
            context.RequiredFields.Any(field => Applies(context, field, values) != false &&
                (Applies(context, field, values) is null || !values.ContainsKey(field))))
            throw new InvalidDataException("A required field or condition is not confirmed.");
    }

    internal static string Hash<T>(T value) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    private static string DraftStamp(WorkflowDraft draft)
    {
        // Keep the Phase 5 byte representation for approvals persisted without a format marker.
        if (draft.TemplateApprovalVersion is null)
            return Hash(new { draft.Id, draft.Scope, draft.SourceFileHash, Context = draft.TemplateContext, draft.Template });
        if (draft.TemplateApprovalVersion != WorkflowDraft.CurrentTemplateApprovalVersion)
            throw new InvalidDataException("The template approval format is unsupported.");
        var context = draft.TemplateContext!;
        return Hash(new
        {
            draft.TemplateApprovalVersion, draft.Id, draft.Scope, draft.SourceFileHash,
            Context = new
            {
                context.RegistrationId, context.Version, context.DocumentId, context.BindingHash, context.Period,
                context.InputCulture, context.ReferenceSheets, context.RequiredFields, context.Conditions, context.ConfirmedInputs,
                Facts = context.Facts.Select(item => new
                {
                    item.FieldId, Fact = new { item.Fact.Id, item.Fact.Content }
                }),
                context.Memory, context.ProcessingMode, context.AllowExternalProcessing
            },
            draft.Template
        });
    }

    private static string Fingerprint(string stamp, TemplateField field, string value, string? evidenceId) =>
        Hash(new { Stamp = stamp, field.Id, Evidence = evidenceId, Value = value });

    private static bool IsCanonicalTypedValue(string value, TemplateField field)
    {
        try { return TemplateCellValue.Normalize(value, field, CultureInfo.InvariantCulture) == value; }
        catch (InvalidDataException) { return false; }
    }
}
