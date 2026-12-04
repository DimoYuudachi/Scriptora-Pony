using System.ComponentModel;
using System.Windows;
using System.Windows.Automation.Peers;
using CommunityToolkit.Mvvm.Input;
using OjtAssistant.Desktop.Configuration;
using OjtAssistant.Desktop.Resources;
using OjtAssistant.Desktop.ViewModels;

namespace OjtAssistant.Desktop.Views;

public partial class GenerationProgressWindow : Window
{
    private readonly DocumentCreationViewModel model;
    private bool canClose;
    private bool running;
    private bool closed;
    private Task? initialGeneration;
    public IRelayCommand StopCommand { get; }

    public GenerationProgressWindow(DocumentCreationViewModel model, Task? initialGeneration = null)
    {
        this.model = model;
        this.initialGeneration = initialGeneration;
        StopCommand = new RelayCommand(Stop);
        InitializeComponent();
        DataContext = model;
        InputBindings.Clear();
        InputBindings.Add(new System.Windows.Input.KeyBinding(StopCommand, System.Windows.Input.Key.Escape, System.Windows.Input.ModifierKeys.None));
        Loaded += async (_, _) => await RunAsync();
        model.Activity.PropertyChanged += OnActivityChanged;
        Closed += (_, _) => { closed = true; model.Activity.PropertyChanged -= OnActivityChanged; };
    }

    private async Task RunAsync()
    {
        if (running || (initialGeneration is null && !model.GenerateCommand.CanExecute(null))) return;
        running = true;
        try
        {
            var generation = initialGeneration ?? model.GenerateCommand.ExecuteAsync(null);
            initialGeneration = null;
            await generation;
            if (closed || model.Activity.IsFailed) return;
            if (model.Activity.State is GenerationState.Succeeded or GenerationState.PartiallySucceeded && model.Activity.MotionAllowed)
                await Task.Delay(600);
            if (closed) return;
            canClose = true;
            Close();
        }
        finally { running = false; }
    }

    private void Stop()
    {
        if (model.Activity.IsActive) model.CancelGenerationCommand.Execute(null);
        else { canClose = true; Close(); }
    }
    private void OnStop(object sender, RoutedEventArgs args) => Stop();
    private async void OnRetry(object sender, RoutedEventArgs args) => await RunAsync();
    protected override void OnClosing(CancelEventArgs args)
    {
        if (!canClose && model.Activity.IsActive) { args.Cancel = true; Stop(); }
        base.OnClosing(args);
    }
    private void OnActivityChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(model.Activity.Message)) return;
        Dispatcher.BeginInvoke(() => {
            if (!IsLoaded) return;
            Title = UiText.Format(model.Activity.IsFailed ? "Generate.FailedTitle" : "Generate.Progress", AppBrand.ProductName);
            Height = model.Activity.IsFailed ? 380 : 310;
            if (Owner is not null)
            {
                Left = Owner.Left + (Owner.ActualWidth - Width) / 2;
                Top = Owner.Top + (Owner.ActualHeight - Height) / 2;
            }
            UIElementAutomationPeer.CreatePeerForElement(ProgressMessage)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        });
    }
}


