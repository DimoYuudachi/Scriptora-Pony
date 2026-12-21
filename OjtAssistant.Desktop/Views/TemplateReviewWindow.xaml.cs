using System.Windows;
using System.Windows.Controls;
using System.Collections.ObjectModel;
using ClosedXML.Excel;
using OjtAssistant.Application.Services.Templates;
using OjtAssistant.Core.Models.Documents;
using OjtAssistant.Core.Models.Templates;

namespace OjtAssistant.Desktop.Views;

public partial class TemplateReviewWindow : Window
{
    private readonly TemplateLearningRequest request;
    private readonly TemplateDefinition definition;
    private readonly TemplateRegistration? previous;
    private readonly TemplateLearningService service;
    private readonly ObservableCollection<Row> rows = [];
    private readonly ObservableCollection<Row> history = [];
    public TemplateRegistration? Approved { get; private set; }

    public sealed class Row(TemplateField field, string sheet, string address)
    {
        public TemplateField Field { get; } = field;
        public string Name { get; set; } = field.Name;
        public string Sheet { get; } = sheet;
        public string Address { get; set; } = address;
        public FieldDataType Type { get; set; } = field.DataType;
        public bool Required { get; set; } = field.IsRequired;
    }

    private void AddField(object sender, RoutedEventArgs args)
    {
        var field = new TemplateField { Id = Guid.NewGuid().ToString("N"), Name = "",
            Range = new(new(1, 1), new(1, 1)), DataType = FieldDataType.Text };
        var row = new Row(field, request.Analysis.TargetSheetName, "");
        rows.Add(row);
        foreach (var sheet in request.Analysis.ReferenceSheetNames) history.Add(new(field, sheet, ""));
        HistoryExpander.IsExpanded = history.Count > 0;
        Fields.SelectedItem = row;
        Fields.ScrollIntoView(row);
    }

    private void RemoveField(object sender, RoutedEventArgs args)
    {
        if (Fields.SelectedItem is not Row row) return;
        if (previous?.Version.Conditions.Values.Any(item => item.FromField && item.InputId == row.Field.Id) == true)
        {
            ErrorText.Text = OjtAssistant.Desktop.Resources.UiText.Get("Template.ConditionSource");
            return;
        }
        rows.Remove(row);
        foreach (var item in history.Where(item => item.Field.Id == row.Field.Id).ToArray()) history.Remove(item);
    }

    public TemplateReviewWindow(TemplateLearningRequest request, TemplateDefinition definition,
        TemplateRegistration? previous, TemplateLearningService service)
    {
        InitializeComponent();
        Title += " — " + request.Analysis.TargetSheetName;
        (this.request, this.definition, this.previous, this.service) = (request, definition, previous, service);
        var prior = previous?.Bindings.FirstOrDefault(binding => binding.DocumentId == request.DocumentId &&
            binding.Target.SheetName == request.Analysis.TargetSheetName);
        foreach (var field in definition.GetAllFields())
        {
            rows.Add(new(field, request.Analysis.TargetSheetName, Format(prior?.Target.Fields[field.Id].Range ?? field.Range)));
            foreach (var sheet in request.Analysis.ReferenceSheetNames)
            {
                var mapping = prior?.History.FirstOrDefault(binding => binding.SheetName == sheet)?.Fields[field.Id];
                var evidence = field.Evidence?.Where(item => item.ShapeId is null && item.Kind == TemplateEvidenceKind.HistoricalLayout &&
                    item.SheetName == sheet).Select(item => item.Range).Distinct().ToArray();
                var range = mapping is not null ? mapping.Range : previous is null && evidence?.Length == 1 ? evidence[0] : null;
                history.Add(new(field, sheet, range is null ? "" : Format(range)));
                if (mapping is null && range is null) HistoryExpander.IsExpanded = true;
            }
        }
        Types.ItemsSource = Enum.GetValues<FieldDataType>();
        Fields.ItemsSource = rows;
        History.ItemsSource = history;
        HistoryExpander.Visibility = history.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    // Local review only. Read the current mapping on hover, including edits made after analysis.
    private void ShowFieldContext(object sender, ToolTipEventArgs args)
    {
        if (sender is not DataGridRow { Item: Row row } container)
        {
            args.Handled = true;
            return;
        }
        var lines = new List<string>();
        if (!string.IsNullOrWhiteSpace(row.Field.Description)) lines.Add(row.Field.Description);
        foreach (var link in history.Where(h => h.Field.Id == row.Field.Id && !string.IsNullOrWhiteSpace(h.Address)))
        {
            var sheet = request.Analysis.Document.Sheets.FirstOrDefault(s => !s.IsHidden && s.Name == link.Sheet);
            if (sheet is null) continue;
            CellPosition anchor;
            try { anchor = Parse(link.Address).Start; }
            catch (Exception error) when (error is FormatException or ArgumentException or OverflowException) { continue; }
            var cell = sheet.Cells.FirstOrDefault(c => c.Position == anchor);
            if (cell is null || cell.HasFormula || string.IsNullOrWhiteSpace(cell.DisplayText)) continue;
            var text = cell.DisplayText;
            lines.Add($"{sheet.Name}!{link.Address}  {(text.Length > 120 ? text[..120] + "…" : text)}");
            if (lines.Count == 4) break;
        }
        container.ToolTip = string.Join(Environment.NewLine, lines);
        args.Handled = lines.Count == 0;
    }

    private async void Approve(object sender, RoutedEventArgs args)
    {
        try
        {
            Fields.CommitEdit(DataGridEditingUnit.Row, true);
            History.CommitEdit(DataGridEditingUnit.Row, true);
            IsEnabled = false;
            var target = Mapping(request.Analysis.TargetSheetName, rows, true);
            var review = new TemplateBindingReview(target, history.GroupBy(row => row.Sheet)
                .ToDictionary(group => group.Key, group => Mapping(group.Key, group, false)),
                request.Scope.UserId, DateTimeOffset.UtcNow);
            var originalIds = definition.GetAllFields().Select(field => field.Id).ToHashSet();
            var changed = rows.Count != originalIds.Count || rows.Any(row => !originalIds.Contains(row.Field.Id) || row.Type != row.Field.DataType ||
                row.Name != row.Field.Name || row.Required != row.Field.IsRequired);
            if (previous is not null && !changed)
                Approved = await service.RebindAsync(request, previous.Version.TemplateId, previous.Version.Number, review);
            else
            {
                var ids = rows.ToDictionary(row => row.Field.Id, row => previous is not null && row.Type != row.Field.DataType
                    ? Guid.NewGuid().ToString("N") : row.Field.Id);
                var fields = rows.ToDictionary(row => row.Field.Id, row => Copy(row, ids[row.Field.Id], target.Fields[row.Field.Id].Range!));
                IReadOnlyList<TemplateSection> sections = definition.Sections.Count > 0 ? definition.Sections :
                    [new TemplateSection { Id = "fields", Name = definition.Name }];
                var reviewed = new TemplateDefinition
                {
                    Name = definition.Name, DocumentType = definition.DocumentType, Description = definition.Description,
                    GeneralInstructions = definition.GeneralInstructions, TargetSheetName = request.Analysis.TargetSheetName,
                    ReferenceSheetNames = request.Analysis.ReferenceSheetNames,
                    Sections = sections.Select(section => new TemplateSection { Id = section.Id,
                        Name = section.Name, Description = section.Description,
                        Fields = section.Fields.Where(field => fields.ContainsKey(field.Id)).Select(field => fields[field.Id]).Concat(section == sections[^1]
                            ? rows.Where(row => !originalIds.Contains(row.Field.Id)).Select(row => fields[row.Field.Id]) : []).ToArray() }).ToArray()
                };
                TemplateSheetMapping Remap(TemplateSheetMapping mapping) => mapping with
                    { Fields = mapping.Fields.ToDictionary(pair => ids[pair.Key], pair => pair.Value) };
                var conditions = previous?.Version.Conditions.Where(pair => ids.ContainsKey(pair.Key)).ToDictionary(pair => ids[pair.Key], pair =>
                    pair.Value.FromField ? pair.Value with { InputId = ids[pair.Value.InputId] } : pair.Value) ?? [];
                Approved = await service.ApproveAsync(request, reviewed, conditions,
                    review with { Target = Remap(review.Target), History = review.History.ToDictionary(pair => pair.Key, pair => Remap(pair.Value)) },
                    previous?.Version.TemplateId, previous?.Version.Number ?? 0);
            }
            DialogResult = true;
        }
        catch (Exception error) { ErrorText.Text = error.Message; }
        finally { IsEnabled = true; }
    }

    private TemplateSheetMapping Mapping(string name, IEnumerable<Row> items, bool target)
    {
        var sheet = request.Analysis.Document.Sheets.Single(sheet => sheet.Name == name);
        var fields = items.ToDictionary(row => row.Field.Id, row => !target && string.IsNullOrWhiteSpace(row.Address)
            ? new FieldBinding(FieldBindingState.Absent) : new FieldBinding(FieldBindingState.Bound, Parse(row.Address)));
        var labels = sheet.Cells.Where(cell => !cell.IsEmpty && !cell.HasFormula &&
            fields.Values.All(field => field.Range?.Contains(cell.Position) != true)).Select(cell => cell.Position).ToArray();
        return new(sheet.UsedRange ?? throw new InvalidOperationException(), labels, fields);
    }

    private TemplateField Copy(Row row, string id, CellRange range) => new()
    {
        Id = id, Name = row.Name, DataType = row.Type, Range = range,
        Description = row.Field.Description, Instructions = row.Field.Instructions, IsRequired = row.Required,
        MinValue = row.Field.MinValue, MaxValue = row.Field.MaxValue, MaxLength = row.Field.MaxLength,
        AllowHistoricalDraft = row.Field.AllowHistoricalDraft, UseMiddleDotBullets = row.Field.UseMiddleDotBullets,
        OmitFinalPeriod = row.Field.OmitFinalPeriod, Evidence = previous is null ? row.Field.Evidence : null
    };

    private static string Format(CellRange range)
    {
        static string Address(CellPosition p) => XLHelper.GetColumnLetterFromNumber(p.Column) + p.Row;
        return range.Start == range.End ? Address(range.Start) : Address(range.Start) + ":" + Address(range.End);
    }

    private static CellRange Parse(string value)
    {
        var parts = value.Trim().Split(':');
        if (parts.Length > 2 || parts.Any(part => !XLHelper.IsValidA1Address(part))) throw new FormatException(value);
        static CellPosition Position(string address)
        {
            var column = new string(address.TakeWhile(char.IsAsciiLetter).ToArray());
            return new(int.Parse(address.AsSpan(column.Length)), XLHelper.GetColumnNumberFromLetter(column));
        }
        return new(Position(parts[0]), Position(parts[^1]));
    }
}
