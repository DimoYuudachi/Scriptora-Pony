using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation.Peers;
using OjtAssistant.Desktop.Controls;
using OjtAssistant.Desktop.ViewModels;

namespace OjtAssistant.Desktop.Views;

public partial class DocumentCreationWindow : Window
{
    private readonly DocumentCreationViewModel model;
    public DocumentCreationWindow(DocumentCreationViewModel model)
    {
        this.model = model;
        InitializeComponent();
        MaxHeight = SystemParameters.WorkArea.Height * 0.95;
        MinHeight = Math.Min(MinHeight, MaxHeight);
        Height = Math.Min(Height, MaxHeight);
        DataContext = model;
        Loaded += async (_, _) => await model.RefreshMemorySaveAsync();
        SizeChanged += (_, _) => UpdateInputLimits();
        model.Activity.PropertyChanged += OnActivityChanged;
        Closed += (_, _) => { model.Activity.PropertyChanged -= OnActivityChanged; model.Activity.Dispose(); };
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
    private async void OnGenerate(object sender, RoutedEventArgs args)
    {
        if (!model.CanStartGeneration) return;
        var generation = model.GenerateCommand.ExecuteAsync(null);
        if (await Task.WhenAny(generation, Task.Delay(1000)) == generation && !model.Activity.IsFailed)
        {
            await generation;
            return;
        }
        using var backdrop = new ModalBackdrop(this);
        new GenerationProgressWindow(model, generation) { Owner = this }.ShowDialog();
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
        if (model.IsBusy) args.Cancel = true;
        base.OnClosing(args);
    }
}

