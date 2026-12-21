using System.IO;
using System.Security.Cryptography;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using OjtAssistant.Application.Services.Generation;
using OjtAssistant.Application.Services.Memory;
using OjtAssistant.Application.Services.Templates;
using OjtAssistant.Application.Services.Workflow;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Templates;
using OjtAssistant.Desktop.Resources;
using OjtAssistant.Desktop.Views;

namespace OjtAssistant.Desktop.ViewModels;

public sealed partial class ReferenceChoice(string name) : ObservableObject
{
    public string Name { get; } = name;
    [ObservableProperty] private bool selected;
}

public sealed record CandidateChoice(string Name, TemplateCandidate? Candidate, bool EditDefinition = false);

public sealed partial class MainWindowViewModel
{
    [ObservableProperty] private IReadOnlyList<ReferenceChoice> additionalSheets = [];
    [ObservableProperty] private bool isTemplateMode;
    [ObservableProperty] private bool isMatching;
    [ObservableProperty] private IReadOnlyList<ReferenceChoice> references = [];
    [ObservableProperty] private IReadOnlyList<CandidateChoice> candidates = [];
    [ObservableProperty] private CandidateChoice? selectedCandidate;
    private CancellationTokenSource? candidateQuery;
    private bool restoringReferences;
    private bool referencesEdited;
    public bool IsWeeklyMode => !IsTemplateMode;

    partial void OnIsTemplateModeChanged(bool value)
    {
        OnPropertyChanged(nameof(IsWeeklyMode));
        RefreshSheetChoices();
    }

    private void RefreshSheetChoices()
    {
        Sheets = Document?.Sheets.Where(sheet => !sheet.IsHidden &&
            (IsTemplateMode || WeeklyReportLearner.IsWeeklySheet(sheet.Name))).ToArray() ?? [];
        SelectedSheet = IsTemplateMode ? Sheets.Count == 1 ? Sheets[0] : null :
            Sheets.OrderBy(sheet => sheet.Name, StringComparer.Ordinal).LastOrDefault();
        if (IsTemplateMode && SelectedSheet is null) GenerationMessage = UiText.Get("Template.SelectTarget");
    }

    partial void OnSelectedCandidateChanged(CandidateChoice? value)
    {
        if (value is not null) GenerationMessage = "";
        if (!referencesEdited && value?.Candidate?.ReusableBinding is { } binding)
        {
            restoringReferences = true;
            try { foreach (var item in References) item.Selected = binding.History.Any(sheet => sheet.SheetName == item.Name); }
            finally { restoringReferences = false; }
        }
        RefreshRequirements();
    }

    private TemplateLearningRequest SelectionRequest(string contentVersion) => new(
        new MemoryScope(_aiSettings.MemoryUserId, "default"), Path.GetFullPath(FilePath).ToUpperInvariant(), contentVersion,
        new TemplateAnalysisRequest { Document = Document!, TargetSheetName = SelectedSheet!.Name,
            ReferenceSheetNames = References.Where(item => item.Selected).Select(item => item.Name).ToArray(),
            AllowAiProcessing = true });

    private async void RefreshCandidates(bool restoreReferences)
    {
        if (restoringReferences) return;
        referencesEdited = !restoreReferences;
        candidateQuery?.Cancel();
        candidateQuery = null;
        SelectedCandidate = null;
        Candidates = [];
        IsMatching = false;
        if (!IsTemplateMode || SelectedSheet is null || Document is null) return;
        using var query = new CancellationTokenSource();
        candidateQuery = query;
        IsMatching = true;
        GenerationMessage = "";
        try
        {
            var request = SelectionRequest("selection");
            var service = _serviceProvider.GetRequiredService<TemplateLearningService>();
            var found = await Task.Run(() => service.FindCandidatesAsync(request, query.Token, restoreReferences), query.Token);
            query.Token.ThrowIfCancellationRequested();
            var choices = found.Select(item => new CandidateChoice(item.Registration.Version.Definition.Name, item)).ToList();
            var reusable = choices.Where(choice => choice.Candidate?.ReusableBinding is not null).ToArray();
            choices.AddRange(reusable.Select(choice => choice with { EditDefinition = true,
                Name = UiText.Format("Template.Edit", choice.Name) }));
            choices.Add(new(UiText.Get("Template.New"), null));
            Candidates = choices;
            SelectedCandidate = reusable.Length == 1 ? reusable[0] : choices.Count == 1 ? choices[0] : null;
            if (SelectedCandidate is null) GenerationMessage = UiText.Get("Template.Select");
        }
        catch (OperationCanceledException) when (query.IsCancellationRequested) { }
        catch (Exception error) { if (!query.IsCancellationRequested) GenerationMessage = UiError.Message(error, "Error.OpenDocument"); }
        finally
        {
            if (candidateQuery == query) { candidateQuery = null; IsMatching = false; RefreshRequirements(); }
        }
    }

    private async Task<IDocumentCreationWorkflow?> PrepareTemplateAsync(string target, CancellationToken token)
    {
        var choice = SelectedCandidate!;
        var learning = _serviceProvider.GetRequiredService<TemplateLearningService>();
        var selection = SelectionRequest("selection");
        var primary = target == SelectedSheet!.Name;
        if (!primary)
        {
            selection = selection with { Analysis = selection.Analysis with { TargetSheetName = target } };
            var matches = (await learning.FindCandidatesAsync(selection, token))
                .Where(item => item.ReusableBinding is not null).ToArray();
            choice = matches.Length == 1 ? new(matches[0].Registration.Version.Definition.Name, matches[0])
                : new(UiText.Get("Template.New"), null);
        }
        var saved = choice.Candidate?.Registration;
        if (!choice.EditDefinition && choice.Candidate?.ReusableBinding is { } reusable &&
            reusable.History.Select(sheet => sheet.SheetName).ToHashSet(StringComparer.Ordinal)
                .SetEquals(References.Where(item => item.Selected).Select(item => item.Name)))
            return CreateWorkflow(selection with { ContentVersion = reusable.ContentVersion, Period = reusable.Period }, saved!.Version);
        using var source = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(source, token));
        var request = selection with { ContentVersion = hash };
        var document = await Task.Run(() => _reader.Read(FilePath), token);
        var prior = saved?.Bindings.FirstOrDefault(binding => binding.DocumentId == request.DocumentId &&
            binding.Target.SheetName == request.Analysis.TargetSheetName);
        request = request with { Analysis = request.Analysis with { Document = document }, Period = prior?.Period };
        if (choice.EditDefinition || saved is null || await learning.TryReuseAsync(request, saved.Version.TemplateId, token) is null)
        {
            var definition = saved?.Version.Definition ?? (await learning.AnalyzeAsync(request, cancellationToken: token)).Definition;
            token.ThrowIfCancellationRequested();
            var review = new TemplateReviewWindow(request, definition, saved, learning)
                { Owner = System.Windows.Application.Current.MainWindow };
            if (review.ShowDialog() != true) return null;
            saved = review.Approved!;
            if (!primary) return CreateWorkflow(request, saved.Version);
            var approvedChoice = new CandidateChoice(saved.Version.Definition.Name, new(saved, saved.Bindings.Single()));
            Candidates = Candidates.Where(item => item.Candidate?.Registration.Version.TemplateId != saved.Version.TemplateId)
                .Prepend(approvedChoice with { Name = UiText.Format("Template.Edit", approvedChoice.Name), EditDefinition = true })
                .Prepend(approvedChoice).ToArray();
            SelectedCandidate = approvedChoice;
        }
        return CreateWorkflow(request, saved!.Version);
    }

    private TemplateCreationWorkflow CreateWorkflow(TemplateLearningRequest request, TemplateVersion version)
    {
        var selection = new TemplateDocumentSelection(request.Scope, version.TemplateId, request.DocumentId,
            FilePath, request.Analysis.TargetSheetName, request.Analysis.ReferenceSheetNames, request.Period, version.Number);
        return new TemplateCreationWorkflow(selection, version, _serviceProvider.GetRequiredService<TemplateDocumentWorkflow>(),
            _serviceProvider.GetRequiredService<TemplateExportMemoryLearner>());
    }
}
