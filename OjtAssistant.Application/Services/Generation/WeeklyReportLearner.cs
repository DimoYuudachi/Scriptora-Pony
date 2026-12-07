using System.Security.Cryptography;
using System.Text.Json;
using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.Memory;
using System.Globalization;
using OjtAssistant.Core.Models.Documents;
using OjtAssistant.Core.Models.Templates;

namespace OjtAssistant.Application.Services.Generation;

/// <summary>Estimates which weekly fields are used from dated personal reports.</summary>
public static class WeeklyReportLearner
{
    private const string Score = "習得度";
    private static readonly string[] Columns = [Score, "やれるようになったこと", "課題"];
    private sealed record Entry(string Item, string Column, CellPosition Position, string Value, string Goal);
    private sealed record Week(string Name, DateOnly Date, Dictionary<(string, string), Entry> Entries);

    public static async Task<TemplateDefinition> LearnCachedAsync(SpreadsheetDocument document, string target,
        MemoryScope scope, ITemplateAnalysisCache cache, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var sheets = document.Sheets.Where(s => TryDate(s.Name, out var date) &&
                TryDate(target, out var cutoff) && date <= cutoff).OrderBy(s => s.Name, StringComparer.Ordinal)
            .Select(s => new { s.Name, s.IsHidden, s.MergedRanges,
                Cells = s.Cells.OrderBy(c => c.Position.Row).ThenBy(c => c.Position.Column)
                    .Select(c => new { c.Position, c.DisplayText, c.Formula }) });
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(new { Version = "weekly-history-v5", target }));
        foreach (var sheet in sheets)
            hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(sheet));
        var key = Convert.ToHexString(hash.GetHashAndReset());
        var saved = await cache.LoadAsync(scope, key, cancellationToken);
        OjtAssistant.Core.Models.AI.AiMetrics.CacheLookups.Add(1, new KeyValuePair<string, object?>("cache", "template"),
            new KeyValuePair<string, object?>("hit", saved is not null));
        if (saved is not null) return saved;
        var learned = Learn(document, target);
        await cache.SaveAsync(scope, key, learned, cancellationToken);
        return learned;
    }

    public static TemplateDefinition Learn(SpreadsheetDocument document, string target)
    {
        if (!TryDate(target, out var date))
            throw new InvalidDataException("対象の週を確認してください。");

        var history = new List<Week>();
        foreach (var sheet in document.Sheets)
        {
            if (!TryDate(sheet.Name, out var week) || week >= date) continue;
            var entries = ReadRows(sheet);
            if (entries.Values.Any(entry => entry.Value.Length > 0))
                history.Add(new Week(sheet.Name, week, entries));
        }
        var selected = history.MaxBy(week => week.Date)
            ?? throw new InvalidDataException("過去の記入済みの週報が必要です。以前の週報が含まれるファイルを選択してください。");
        var fields = new List<TemplateField>();
        foreach (var (key, entry) in ReadRows(document.Sheets.Single(sheet => sheet.Name == target)))
        {
            if (entry.Value.Length > 0) continue;
            double filled = 0, observed = 0;
            foreach (var week in history)
            {
                if (!week.Entries.TryGetValue(key, out var sample)) continue;
                // Observations lose half their weight every four weeks.
                var weight = Math.Pow(0.5, (date.DayNumber - week.Date.DayNumber) / 28.0);
                observed += weight;
                if (sample.Value.Length > 0) filled += weight;
            }
            selected.Entries.TryGetValue(key, out var example);
            if (filled == 0 || (filled / observed < 0.35 && string.IsNullOrEmpty(example?.Value))) continue;
            var routine = entry.Column != Score && filled / observed >= 0.60;
            var examples = history.OrderByDescending(week => week.Date)
                .Select(week => week.Entries.GetValueOrDefault(key)?.Value)
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Where(value => !string.Equals(value, example?.Value, StringComparison.Ordinal))
                .Distinct().Take(2);
            var lines = history.SelectMany(week => week.Entries.GetValueOrDefault(key)?.Value
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? []).ToArray();
            var scoreHistory = entry.Column == Score ? history.OrderByDescending(week => week.Date)
                .Where(week => !string.IsNullOrEmpty(week.Entries.GetValueOrDefault(key)?.Value)).Take(3)
                .Select(week => $"{week.Date:yyyy/MM/dd} {week.Entries[key].Value}（成果：{week.Entries.GetValueOrDefault((entry.Item, Columns[1]))?.Value}、課題：{week.Entries.GetValueOrDefault((entry.Item, Columns[2]))?.Value}）") : [];
            var position = entry.Position;
            fields.Add(new TemplateField
            {
                Id = $"weekly-{position.Row}-{position.Column}",
                Name = $"{entry.Item}／{entry.Column}",
                Description = $"目標：{entry.Goal}。{(entry.Column == Score ? "" : $"参考週の同じ欄：{example?.Value}。過去の記入例：{string.Join(" ／ ", examples)}")}",
                UseMiddleDotBullets = entry.Column != Score && lines.Count(line => line.StartsWith('・')) > lines.Length / 2,
                OmitFinalPeriod = entry.Column != Score && lines.Count(line => !line.EndsWith('。') && !line.EndsWith('.')) > lines.Length / 2,
                AllowHistoricalDraft = routine,
                Instructions = entry.Column == Score
                    ? $"過去の同じ項目の評価と記述：{string.Join(" ／ ", scoreHistory)}。今週の成果・課題から自立度や到達度を判断できる項目は必ず評価する。過去の点数は尺度の参考とし、据え置き・下降も可。整数0～100に%を付け、今週の根拠IDと評価理由を示す。根拠がなければ省略する。"
                    : entry.Column == "課題"
                        ? "今週できなかったこと、難しかった点、まだ自力でできない点を書く。例：原因の切り分けに支援が必要だった。改善策・次週の予定は書かない。今週の具体的な失敗を創作しない。"
                    : routine
                        ? "通常記入する欄。今週の情報が薄い場合も、過去の文体とこの項目に沿った一般的な下書きを提案する。成果欄では今週の事実から自然に言える範囲を優先し、具体的な出来事や達成を創作しない。"
                        : "今週の作業からこの評価項目との関連が自然に説明できる場合に記入する。",
                DataType = entry.Column == Score ? FieldDataType.Percentage : FieldDataType.Text,
                Range = new CellRange(position, position)
            });
        }
        return new TemplateDefinition { Name = target, DocumentType = "OJT週報", TargetSheetName = target,
            ReferenceSheetNames = history.OrderBy(week => week.Date).Select(week => week.Name).ToArray(), Sections = [new TemplateSection { Id = "week", Name = "週次評価", Fields = fields }] };
    }

    public static bool IsWeeklySheet(string name) => TryDate(name, out _);
    public static bool TryGetReportDate(string name, out DateOnly date) => TryDate(name, out date);

    public static IReadOnlyList<OjtAssistant.Core.Models.Writing.ApprovedFieldValue> GetMemoryFields(DocumentSheet sheet) =>
        ReadRows(sheet).Values.Where(entry => entry.Value.Length > 0)
            .Select(entry => new OjtAssistant.Core.Models.Writing.ApprovedFieldValue {
                FieldId = $"{entry.Item}／{entry.Column}", Position = entry.Position, Value = entry.Value
            }).ToArray();

    private static bool TryDate(string name, out DateOnly date) =>
        DateOnly.TryParseExact(name, "'OJT_'yyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    private static Dictionary<(string, string), Entry> ReadRows(DocumentSheet sheet)
    {
        var result = new Dictionary<(string, string), Entry>();
        var header = sheet.Cells.FirstOrDefault(c => c.DisplayText.Trim() == Score);
        if (header is null) return result;
        var cells = sheet.Cells.ToDictionary(c => c.Position);
        string At(int row, int col) => cells.GetValueOrDefault(new CellPosition(row, col))?.DisplayText.Trim() ?? "";
        var headers = sheet.Cells.Where(c => c.Position.Row == header.Position.Row).ToArray();
        var goal = headers.FirstOrDefault(c => c.DisplayText.Trim() == "目標");
        if (goal is null || goal.Position.Column < 3) return result;
        var columns = headers.Where(c => Columns.Contains(c.DisplayText.Trim())).ToArray();
        var group = "";
        foreach (var row in sheet.Cells.Select(c => c.Position.Row).Distinct().Where(r => r > header.Position.Row).Order())
        {
            var category = At(row, goal.Position.Column - 2);
            if (category.Length > 0) group = category;
            var topic = At(row, goal.Position.Column - 1);
            if (topic.Length == 0) continue;
            var item = $"{group}・{topic}";
            foreach (var column in columns)
            {
                var position = new CellPosition(row, column.Position.Column);
                var cell = cells.GetValueOrDefault(position);
                if (cell?.HasFormula == true) continue;
                var label = column.DisplayText.Trim();
                result[(item, label)] = new Entry(item, label, position, At(row, position.Column), At(row, goal.Position.Column));
            }
        }
        return result;
    }
}





