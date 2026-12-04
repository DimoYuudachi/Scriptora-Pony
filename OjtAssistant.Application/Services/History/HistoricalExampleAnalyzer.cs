using System.Text;
using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.History;
using OjtAssistant.Core.Models.Memory;

namespace OjtAssistant.Application.Services.History;

/// <summary>
/// 過去事例を分析し、関連性の高い事例を抽出する
/// </summary>
public sealed class HistoricalExampleAnalyzer
    : IHistoricalExampleAnalyzer
{
    public HistoricalAnalysisResult Analyze(
        HistoricalAnalysisRequest request,
        CancellationToken cancellationToken = default)
    {
        ValidateRequest(request);

        cancellationToken.ThrowIfCancellationRequested();

        var targetFields = request.TargetFieldIds
            .ToHashSet(StringComparer.Ordinal);

        var keywords = request.Keywords
            .Where(keyword =>
                !string.IsNullOrWhiteSpace(keyword))
            .Select(Normalize)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var eligible = new List<HistoricalExample>();

        foreach (var example in request.Examples)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!CanUse(example, request))
            {
                continue;
            }

            ValidateExample(example);

            var fields = example.Fields
                .Where(field =>
                    targetFields.Count == 0 ||
                    targetFields.Contains(field.FieldId))
                .ToArray();

            if (fields.Length == 0)
            {
                continue;
            }

            eligible.Add(example with
            {
                Fields = Array.AsReadOnly(fields)
            });
        }

        // 同じ事例を重複して分析しない
        var uniqueExamples = eligible
            .GroupBy(example => example.Id)
            .Select(group => group.First())
            .ToArray();

        var statistics = BuildStatistics(
            uniqueExamples,
            cancellationToken);

        var selected = uniqueExamples
            .Select(example => new
            {
                Example = example,

                Score = CalculateRelevance(
                    example,
                    keywords)
            })
            .OrderByDescending(item => item.Score)
            .ThenByDescending(item =>
                item.Example.RecordDate)
            .ThenBy(item => item.Example.Id)
            .Take(request.MaximumExamples)
            .Select(item => item.Example)
            .ToArray();

        cancellationToken.ThrowIfCancellationRequested();

        return new HistoricalAnalysisResult
        {
            Scope = request.Scope,

            TemplateId = request.TemplateId,

            AnalyzedExampleCount =
                uniqueExamples.Length,

            Examples = Array.AsReadOnly(selected),

            FieldStatistics = statistics,

            IsTruncated =
                uniqueExamples.Length > selected.Length
        };
    }

    /// <summary>
    /// 分析要求を検証する
    /// </summary>
    private static void ValidateRequest(
        HistoricalAnalysisRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        ArgumentNullException.ThrowIfNull(request.Scope);

        ArgumentException.ThrowIfNullOrWhiteSpace(
            request.TemplateId);

        ArgumentNullException.ThrowIfNull(
            request.Examples);

        ArgumentNullException.ThrowIfNull(
            request.TargetFieldIds);

        ArgumentNullException.ThrowIfNull(
            request.Keywords);

        if (request.TargetFieldIds.Any(
            string.IsNullOrWhiteSpace))
        {
            throw new ArgumentException(
                "対象項目IDが正しくありません。");
        }

        if (request.TargetDate == default)
        {
            throw new ArgumentException(
                "対象日が指定されていません。");
        }

        if (request.MaximumExamples <= 0 ||
            request.MaximumExamples > 1000)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request.MaximumExamples));
        }

        if (!Enum.IsDefined(request.ProcessingMode) ||
            !Enum.IsDefined(request.MaximumSensitivity))
        {
            throw new ArgumentException(
                "分析設定が正しくありません。");
        }

        if (request.ProcessingMode ==
                MemoryProcessingMode.ExternalAi &&
            !request.AllowExternalProcessing)
        {
            throw new UnauthorizedAccessException(
                "外部AIによる処理が許可されていません。");
        }
    }

    /// <summary>
    /// 事例の利用可否を判定する
    /// </summary>
    private static bool CanUse(
        HistoricalExample example,
        HistoricalAnalysisRequest request)
    {
        ArgumentNullException.ThrowIfNull(example);

        if (example.Scope != request.Scope)
        {
            return false;
        }

        if (!string.Equals(
            example.TemplateId,
            request.TemplateId,
            StringComparison.Ordinal))
        {
            return false;
        }

        // 対象日以降のデータは過去事例として使用しない
        if (example.RecordDate >= request.TargetDate)
        {
            return false;
        }

        if (!Enum.IsDefined(example.Sensitivity))
        {
            return false;
        }

        if (example.Sensitivity ==
                MemorySensitivity.Restricted ||
            example.Sensitivity >
                request.MaximumSensitivity)
        {
            return false;
        }

        if (request.ProcessingMode ==
                MemoryProcessingMode.ExternalAi &&
            example.Sensitivity >
                MemorySensitivity.Internal)
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// 過去事例の構造を検証する
    /// </summary>
    private static void ValidateExample(
        HistoricalExample example)
    {
        if (example.Id == Guid.Empty)
        {
            throw new InvalidDataException(
                "事例IDが正しくありません。");
        }

        if (example.RecordDate == default)
        {
            throw new InvalidDataException(
                "記録日が正しくありません。");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(
            example.DocumentId);

        ArgumentNullException.ThrowIfNull(
            example.Fields);

        var fieldIds = new HashSet<string>(
            StringComparer.Ordinal);

        foreach (var field in example.Fields)
        {
            ArgumentNullException.ThrowIfNull(field);

            ArgumentException.ThrowIfNullOrWhiteSpace(
                field.FieldId);

            ArgumentException.ThrowIfNullOrWhiteSpace(
                field.FieldName);

            ArgumentNullException.ThrowIfNull(
                field.Value);

            if (!fieldIds.Add(field.FieldId))
            {
                throw new InvalidDataException(
                    "同じ項目IDが重複しています。");
            }
        }
    }

    /// <summary>
    /// キーワードとの関連度を計算する
    /// </summary>
    private static int CalculateRelevance(
        HistoricalExample example,
        IReadOnlyList<string> keywords)
    {
        var score = 0;

        foreach (var keyword in keywords)
        {
            var matched = example.Fields.Any(field =>
                Normalize(field.Value).Contains(
                    keyword,
                    StringComparison.OrdinalIgnoreCase));

            if (matched)
            {
                score++;
            }
        }

        return score;
    }

    /// <summary>
    /// 項目ごとの統計情報を生成する
    /// </summary>
    private static IReadOnlyList<HistoricalFieldStatistics>
        BuildStatistics(
            IReadOnlyList<HistoricalExample> examples,
            CancellationToken cancellationToken)
    {
        var results =
            new List<HistoricalFieldStatistics>();

        var groups = examples
            .SelectMany(example => example.Fields)
            .GroupBy(field => field.FieldId)
            .OrderBy(group => group.Key);

        foreach (var group in groups)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var lengths = group
                .Where(field =>
                    !string.IsNullOrWhiteSpace(field.Value))
                .Select(field => field.Value.Trim().Length)
                .ToArray();

            results.Add(
                new HistoricalFieldStatistics
                {
                    FieldId = group.Key,

                    FieldName = group.First().FieldName,

                    TotalExampleCount = examples.Count,

                    FilledExampleCount = lengths.Length,

                    AverageLength = lengths.Length == 0
                        ? 0
                        : lengths.Average(),

                    MinimumLength = lengths.Length == 0
                        ? 0
                        : lengths.Min(),

                    MaximumLength = lengths.Length == 0
                        ? 0
                        : lengths.Max()
                });
        }

        return results.AsReadOnly();
    }

    private static string Normalize(string value)
    {
        return value
            .Normalize(NormalizationForm.FormKC)
            .Trim();
    }
}
