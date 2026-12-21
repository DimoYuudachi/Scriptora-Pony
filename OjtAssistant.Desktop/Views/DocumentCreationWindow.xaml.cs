using OjtAssistant.Application.Services.Workflow;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation.Peers;
using OjtAssistant.Desktop.Controls;
using OjtAssistant.Desktop.ViewModels;
using OjtAssistant.Application.Services.Memory;

namespace OjtAssistant.Desktop.Views;

public partial class DocumentCreationWindow : Window
{
    private DocumentCreationViewModel model;
    private TemplateMemoryReviewWindow? historyReview;
    public DocumentCreationWindow(DocumentCreationViewModel model) : this([model], null) { }

    public DocumentCreationWindow(IReadOnlyList<DocumentCreationViewModel> pages, WorkbookPublisher? publisher)
    {
        model = pages[0];
        InitializeComponent();
        MaxHeight = SystemParameters.WorkArea.Height * 0.95;
        MinHeight = Math.Min(MinHeight, MaxHeight);
        Height = Math.Min(Height, MaxHeight);
        DataContext = model;
        foreach (var page in pages)
        {
            page.SetHistoryReview(ReviewHistoryAsync);
            if (publisher is not null) page.AttachWorkbook(pages, publisher);
            else if (pages.Count > 1) throw new ArgumentNullException(nameof(publisher));
        }
        if (pages.Count > 1)
        {
            SheetBar.Visibility = Visibility.Visible;
            TargetSelector.ItemsSource = pages;
            TargetSelector.SelectedIndex = 0;
        }
        var recovery = new CancellationTokenSource();
        Loaded += async (_, _) =>
        {
            var initial = pages[0];
            await initial.RecoverWorkbookAsync(recovery.Token);
            if (!recovery.IsCancellationRequested) await initial.RefreshMemorySaveAsync();
        };
        SizeChanged += (_, _) => UpdateInputLimits();
        model.Activity.PropertyChanged += OnActivityChanged;
        Closed += (_, _) =>
        {
            model.CancelWorkbookLearning();
            recovery.Cancel();
            recovery.Dispose();
            model.Activity.PropertyChanged -= OnActivityChanged;
            foreach (var page in pages) page.Activity.Dispose();
        };
    }

    private void OnSheetChanged(object sender, SelectionChangedEventArgs args)
    {
        if (TargetSelector.SelectedItem is not DocumentCreationViewModel page || page == model) return;
        if (model.IsBusy || !ResultsTable.CommitEdit(DataGridEditingUnit.Cell, true) ||
            !ResultsTable.CommitEdit(DataGridEditingUnit.Row, true))
        {
            TargetSelector.SelectedItem = model;
            return;
        }
        model.Activity.PropertyChanged -= OnActivityChanged;
        model = page;
        DataContext = page;
        model.Activity.PropertyChanged += OnActivityChanged;
        _ = model.RefreshMemorySaveAsync();
    }

    private async void OnGenerateRemaining(object sender, RoutedEventArgs args)
    {
        foreach (DocumentCreationViewModel page in TargetSelector.Items)
        {
            if (page.HasDraft) continue;
            TargetSelector.SelectedItem = page;
            if (model != page || !page.CanStartGeneration) return;
            await GenerateCurrentAsync();
            if (!page.HasDraft || !IsVisible) return;
        }
    }

    private async Task<IReadOnlyList<TemplateMemoryReviewChoice>> ReviewHistoryAsync(
        IReadOnlyList<TemplatePendingReview> pending, CancellationToken token)
    {
        return await Dispatcher.InvokeAsync(() =>
        {
            token.ThrowIfCancellationRequested();
            var owner = System.Windows.Application.Current.Windows.OfType<GenerationProgressWindow>()
                .FirstOrDefault(window => window.Owner == this && window.IsVisible) ?? (Window)this;
            var review = historyReview = new TemplateMemoryReviewWindow(pending) { Owner = owner };
            try { return review.ShowDialog() == true ? review.Choices : Array.Empty<TemplateMemoryReviewChoice>(); }
            finally { historyReview = null; }
        }, System.Windows.Threading.DispatcherPriority.Normal, token);
    }

    private void UpdateInputLimits()
    {
        if (AdditionalInput is null) return;
        var fields = AdditionalExpander.IsExpanded ? 2 : 1;
        var available = Math.Max(80, (ActualHeight - 510) / fields);
        var lines = Math.Clamp((int)((available - 22) / 22), 3, 6);
        WorkInput.MaxLines = lines;
        AdditionalInput.MaxLines = lines;
    }
    private void OnInputChanged(object sender, TextChangedEventArgs args) => UpdateInputLimits();
    private void OnAdditionalChanged(object sender, RoutedEventArgs args) => UpdateInputLimits();
    private async void OnGenerate(object sender, RoutedEventArgs args) => await GenerateCurrentAsync();

    private async Task GenerateCurrentAsync()
    {
        if (!model.CanStartGeneration) return;
        var generation = model.GenerateCommand.ExecuteAsync(null);
        await Task.WhenAny(generation, Task.Delay(1000));
        if (historyReview is { IsVisible: true } review)
        {
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            review.Closed += (_, _) => closed.TrySetResult();
            await closed.Task;
        }
        if (generation.IsCompleted && !model.Activity.IsFailed)
        {
            await generation;
            return;
        }
        using var backdrop = new ModalBackdrop(this);
        new GenerationProgressWindow(model, generation) { Owner = this }.ShowDialog();
        await generation;
    }
    private void OnInsertPrompt(object sender, RoutedEventArgs args)
    {
        if (model.IsBusy) return;
        model.AddPromptCommand.Execute(((Button)sender).Tag);
        WorkInput.Focus();
        WorkInput.CaretIndex = WorkInput.Text.Length;
        WorkInput.ScrollToEnd();
    }
    private void OnActivityChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(model.Activity.Message)) return;
        Dispatcher.BeginInvoke(() => {
            if (!IsLoaded) return;
            UpdateInputLimits();
            UIElementAutomationPeer.CreatePeerForElement(ResultSummaryMessage)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        });
    }
    protected override void OnClosing(CancelEventArgs args)
    {
        if (!model.CanClose) args.Cancel = true;
        base.OnClosing(args);
    }
}

