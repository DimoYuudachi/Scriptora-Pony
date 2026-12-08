using System.Text.RegularExpressions;
using OjtAssistant.Core.Models.Memory;

namespace OjtAssistant.Application.Services.Memory;

/// <summary>
/// 長期記憶候補の検証処理
/// </summary>
public sealed class MemoryCandidateValidator
{
    private const int MaximumCandidates = 30;

    private const int MaximumTitleLength = 200;

    private const int MaximumContentLength = 4000;

    private const int MaximumEvidenceLength = 4000;

    private static readonly Regex SensitivePattern = new(
        @"(?i)(?:"
        + @"\bsk-[a-z0-9_-]{12,}"
        + @"|\bgh[pousr]_[a-z0-9]{12,}"
        + @"|\bgithub_pat_[a-z0-9_]{12,}"
        + @"|\bAKIA[A-Z0-9]{16}\b"
        + @"|\bASIA[A-Z0-9]{16}\b"
        + @"|-----BEGIN [A-Z ]*PRIVATE KEY-----"
        + @"|\bBearer\s+[a-z0-9._~+/=-]{8,}"
        + @"|(?:api[\s_-]*key|password|passwd|secret"
        + @"|access[\s_-]*token|パスワード|密码)"
        + @"\s*[:=：]\s*\S+"
        + @")",
        RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(200));

    /// <summary>
    /// 抽出要求を検証する
    /// </summary>
    public void ValidateRequest(
        MemoryExtractionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        ArgumentNullException.ThrowIfNull(request.Scope);

        ArgumentNullException.ThrowIfNull(
            request.Checkpoint);

        ArgumentNullException.ThrowIfNull(
            request.Checkpoint.Draft);

        ArgumentNullException.ThrowIfNull(
            request.Checkpoint.Draft.Generation);

        ArgumentNullException.ThrowIfNull(
            request.Checkpoint.ApprovedFields);

        ArgumentNullException.ThrowIfNull(
            request.ExistingMemories);

        ArgumentNullException.ThrowIfNull(
            request.ExplicitInstructions);

        if (request.Scope !=
                request.Checkpoint.Draft.Scope ||
            request.Scope !=
                request.Checkpoint.Draft.Generation.Scope)
        {
            throw new UnauthorizedAccessException(
                "記憶の所属範囲が一致しません。");
        }

        if (!request.Checkpoint.IsCompleted)
        {
            throw new InvalidOperationException(
                "未完了のタスクから記憶を抽出できません。");
        }

        if (request.Checkpoint.ApprovedFields.Count == 0)
        {
            throw new InvalidDataException(
                "承認済みの項目がありません。");
        }

        foreach (var memory in request.ExistingMemories)
        {
            ArgumentNullException.ThrowIfNull(memory);

            if (memory.Scope != request.Scope)
            {
                throw new UnauthorizedAccessException(
                    "既存の記憶の所属範囲が一致しません。");
            }
        }
    }

    /// <summary>
    /// 抽出結果を検証し、重複を除外する
    /// </summary>
    public MemoryExtractionResult ValidateResult(
        MemoryExtractionRequest request,
        MemoryExtractionResult result)
    {
        ValidateRequest(request);

        ArgumentNullException.ThrowIfNull(result);

        ArgumentNullException.ThrowIfNull(
            result.Candidates);

        if (result.Scope != request.Scope)
        {
            throw new UnauthorizedAccessException(
                "抽出結果の所属範囲が一致しません。");
        }

        if (result.SourceDraftId !=
            request.Checkpoint.Draft.Id)
        {
            throw new InvalidDataException(
                "抽出元のタスクIDが一致しません。");
        }

        if (result.Candidates.Count > MaximumCandidates)
        {
            throw new InvalidDataException(
                "記憶候補数が上限を超えています。");
        }

        var existingContents = new HashSet<string>(
    request.ExistingMemories
        .Where(memory =>
            memory.TemplateRegistrationId is null &&
            memory.Status is MemoryStatus.Confirmed or MemoryStatus.PendingReview)
        .Select(memory => Normalize(memory.Content)),
    StringComparer.OrdinalIgnoreCase);

        var accepted = new List<MemoryCandidate>();

        foreach (var candidate in result.Candidates)
        {
            ValidateCandidate(candidate);
            ValidateEvidence(request, candidate);

            var normalizedContent =
                Normalize(candidate.Content);

            if (!existingContents.Add(
                normalizedContent))
            {
                continue;
            }

            accepted.Add(candidate with
            {
                Title = candidate.Title.Trim(),

                Content = candidate.Content.Trim(),

                Evidence = candidate.Evidence.Trim()
            });
        }

        return result with
        {
            Candidates = accepted.AsReadOnly()
        };
    }

    /// <summary>
    /// 記憶候補の内容を検証する
    /// </summary>
    private static void ValidateCandidate(
        MemoryCandidate candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);

        if (!Enum.IsDefined(candidate.Kind))
        {
            throw new InvalidDataException(
                "記憶種別が正しくありません。");
        }

        ValidateText(
            candidate.Title,
            MaximumTitleLength);

        ValidateText(
            candidate.Content,
            MaximumContentLength);

        ValidateText(
            candidate.Evidence,
            MaximumEvidenceLength);

        if (!double.IsFinite(candidate.Confidence) ||
            candidate.Confidence < 0 ||
            candidate.Confidence > 1)
        {
            throw new InvalidDataException(
                "信頼度が正しくありません。");
        }
    }

    internal static void ValidateTemplateCandidate(string title, string content, string evidence)
    {
        ValidateText(title, MaximumTitleLength);
        ValidateText(content, MaximumContentLength);
        ValidateTemplateSource(evidence);
    }

    internal static void ValidateTemplateSource(string text) => ValidateText(text, MaximumEvidenceLength);

    /// <summary>
    /// 文字列の長さと機密情報を検証する
    /// </summary>
    private static void ValidateText(
        string value,
        int maximumLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidDataException(
                "記憶内容が空です。");
        }

        if (value.Length > maximumLength)
        {
            throw new InvalidDataException(
                "記憶内容が長すぎます。");
        }

        if (SensitivePattern.IsMatch(value))
        {
            throw new InvalidDataException(
                "機密情報を記憶に保存できません。");
        }
    }

    private static string Normalize(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        return string.Join(
            " ",
            value.Split(
                (char[]?)null,
                StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>
    /// 記憶候補の根拠が承認済み内容または明示的な指示に
    /// 含まれていることを検証する
    /// </summary>
    private static void ValidateEvidence(
        MemoryExtractionRequest request,
        MemoryCandidate candidate)
    {
        var evidence = Normalize(candidate.Evidence);

        var sources = request.Checkpoint.ApprovedFields
            .Select(field => field.Value)
            .Concat(request.ExplicitInstructions);

        var exists = sources
            .Where(source => !string.IsNullOrWhiteSpace(source))
            .Any(source => Normalize(source).Contains(
                evidence,
                StringComparison.Ordinal));

        if (!exists)
        {
            throw new InvalidDataException(
                "記憶候補の根拠が抽出元に存在しません。");
        }
    }
}
