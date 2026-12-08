using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.AI;
using OjtAssistant.Core.Models.Generation;
using OjtAssistant.Core.Models.Memory;

namespace OjtAssistant.Application.Services.Generation;

/// <summary>
/// AIによるコンテンツ生成サービス
/// </summary>
public sealed class AiContentGenerator
    : IContentGenerator
{
    private readonly IAiProvider _provider;

    private readonly GenerationPromptBuilder
        _promptBuilder;

    private readonly GenerationResponseParser
        _responseParser;

    private readonly MemoryProcessingMode
        _providerProcessingMode;

    public AiContentGenerator(
        IAiProvider provider,
        GenerationPromptBuilder promptBuilder,
        GenerationResponseParser responseParser,
        MemoryProcessingMode providerProcessingMode)
    {
        _provider = provider
            ?? throw new ArgumentNullException(
                nameof(provider));

        _promptBuilder = promptBuilder
            ?? throw new ArgumentNullException(
                nameof(promptBuilder));

        _responseParser = responseParser
            ?? throw new ArgumentNullException(
                nameof(responseParser));

        if (!Enum.IsDefined(providerProcessingMode))
        {
            throw new ArgumentOutOfRangeException(
                nameof(providerProcessingMode));
        }

        _providerProcessingMode =
            providerProcessingMode;
    }

    public async Task<ContentGenerationResult>
        GenerateAsync(
            ContentGenerationRequest request,
            CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        cancellationToken.ThrowIfCancellationRequested();

        // AI接続先と処理方式の不一致を防止する
        if (request.ProcessingMode !=
            _providerProcessingMode)
        {
            throw new UnauthorizedAccessException(
                "AIの処理方式が一致しません。");
        }

        if (request.TemplateContext is not null)
            return await TemplateGenerationPrompt.GenerateAsync(request, _provider, _responseParser, cancellationToken);

        var userPrompt =
            _promptBuilder.BuildUserPrompt(request);

        var targetFields =
            _promptBuilder.GetTargetFields(request);

        var allowedFieldIds = targetFields
            .Select(field => field.Id)
            .ToHashSet(StringComparer.Ordinal);

        var allowedEvidenceIds =
            _promptBuilder.GetAllowedEvidenceIds(request);

        // 根拠がない場合はAIを呼び出さない
        if (allowedEvidenceIds.Count == 0)
        {
            return new ContentGenerationResult
            {
                Scope = request.Scope,

                TemplateId = request.TemplateId,

                TargetDate = request.TargetDate,

                SkippedFieldIds = targetFields
                    .Select(field => field.Id)
                    .ToList()
                    .AsReadOnly()
            };
        }

        bool weekly = request.Template.DocumentType == "OJT週報";
        var scores = targetFields.Where(f => f.DataType == OjtAssistant.Core.Models.Templates.FieldDataType.Percentage)
            .Select(f => f.Id).ToHashSet();

        var routineFields = targetFields.Where(f => weekly && f.AllowHistoricalDraft && !scores.Contains(f.Id))
            .Select(f => f.Id).ToHashSet();

        async Task<(AiResponse Response, IReadOnlyList<GeneratedFieldValue> Fields)> GeneratePass(string prompt)
        {
            var answer = await _provider.GenerateAsync(new AiRequest
            {
                Messages = [new(AiRole.System, _promptBuilder.SystemPrompt),
                            new(AiRole.User, prompt)],
                RequireJson = true,
                Temperature = 0.2,
                MaxOutputTokens = request.MaximumOutputTokens
            }, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            var parsed = _responseParser.Parse(answer.Content, allowedFieldIds, allowedEvidenceIds, routineFields);
            if (weekly)
                parsed = parsed.Where(f => !scores.Contains(f.FieldId) ||
                    (!string.IsNullOrWhiteSpace(f.Reason) &&
                     System.Text.RegularExpressions.Regex.IsMatch(f.Value, @"\A(?:100|[1-9]?[0-9])[%％]\z"))).ToArray();
            return (answer, parsed);
        }

        HashSet<string> WrittenFacts(IReadOnlyList<GeneratedFieldValue> items) =>
            items.Where(f => !scores.Contains(f.FieldId)).SelectMany(f => f.EvidenceIds).ToHashSet();

        var (response, fields) = await GeneratePass(userPrompt);
        var inputTokens = response.InputTokens;
        var outputTokens = response.OutputTokens;
        var covered = WrittenFacts(fields);
        var firstPassIds = fields.Select(field => field.FieldId).ToHashSet();
        var omittedRoutine = routineFields.Except(firstPassIds).ToArray();
        var missingScores = scores.Except(firstPassIds).ToArray();
        if (weekly && (!allowedEvidenceIds.SetEquals(covered) || omittedRoutine.Length > 0 || missingScores.Length > 0))
        {
            var missing = allowedEvidenceIds.Except(covered).ToArray();
            var revisionFields = missing.Length == 0 ? omittedRoutine.Concat(missingScores).ToArray() : request.TargetFieldIds;
            var revision = request with
            {
                TargetFieldIds = revisionFields,
                AdditionalInstructions = request.AdditionalInstructions + Environment.NewLine +
                    $"前回の本文で扱っていない事実ID：{string.Join(", ", missing)}。通常記入される未作成欄：{string.Join(", ", omittedRoutine)}。未記入の習得度：{string.Join(", ", missingScores)}。今週の事実に照らして各項目を再評価する。定型草案が自然な欄を補い、無理な記載は省略する。全事実を再確認し、適切な既存欄に具体的な作業を含む完全な下書きを返す。事実同士の因果関係は推測しない。"
            };
            try
            {
                AiMetrics.Retries.Add(1);
                var revised = await GeneratePass(_promptBuilder.BuildUserPrompt(revision));
                inputTokens += revised.Response.InputTokens;
                outputTokens += revised.Response.OutputTokens;
                var combined = fields.ToDictionary(f => f.FieldId);
                foreach (var candidate in revised.Fields)
                {
                    if (!combined.TryGetValue(candidate.FieldId, out var previous) ||
                        !previous.EvidenceIds.Except(candidate.EvidenceIds).Any())
                        combined[candidate.FieldId] = candidate;
                }
                fields = targetFields.Where(f => combined.ContainsKey(f.Id)).Select(f => combined[f.Id]).ToArray();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The first validated draft remains available for review with its outstanding facts.
                System.Diagnostics.Trace.TraceWarning("Weekly coverage review failed: {0}", ex.GetType().Name);
            }
        }

        if (weekly)
        {
            var definitions = targetFields.ToDictionary(field => field.Id);
            fields = fields.Select(field => field with
            {
                Value = FormatWeeklyValue(definitions[field.FieldId], System.Text.RegularExpressions.Regex.Replace(field.Value,
                    @"\A\s*(・\s*)?【確認用草案】\s*", "$1"))
            }).ToArray();
        }

        var generatedIds = fields
            .Select(field => field.FieldId)
            .ToHashSet(StringComparer.Ordinal);

        var skippedIds = targetFields
            .Where(field =>
                !generatedIds.Contains(field.Id))
            .Select(field => field.Id)
            .ToList()
            .AsReadOnly();

        return new ContentGenerationResult
        {
            Scope = request.Scope,

            TemplateId = request.TemplateId,

            TargetDate = request.TargetDate,

            Fields = fields,

            SkippedFieldIds = skippedIds,

            ModelName = response.ModelName,

            InputTokens = inputTokens,

            OutputTokens = outputTokens
        };
    }
    private static string FormatWeeklyValue(OjtAssistant.Core.Models.Templates.TemplateField field, string value)
    {
        if (!field.UseMiddleDotBullets && !field.OmitFinalPeriod) return value;
        var lines = value.ReplaceLineEndings("\n").Split('\n');
        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index].Trim();
            if (line.Length == 0) continue;
            if (field.OmitFinalPeriod) line = line.TrimEnd('。', '.');
            if (field.UseMiddleDotBullets)
                line = "・" + System.Text.RegularExpressions.Regex.Replace(line, @"^(?:[・•]\s*|[-*]\s+)+", "");
            lines[index] = line;
        }
        return string.Join('\n', lines);
    }
}




