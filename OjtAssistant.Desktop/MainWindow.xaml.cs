using System.ComponentModel;
using OjtAssistant.Desktop.Controls;
using OjtAssistant.Desktop.Configuration;
using System.Windows;
using OjtAssistant.Desktop.ViewModels;
using OjtAssistant.Desktop.Views;

namespace OjtAssistant.Desktop;

public partial class MainWindow : Window
{
    private readonly AiSettingsViewModel aiSettings;
    private readonly UiPreferences preferences;

    public MainWindow(MainWindowViewModel model, AiSettingsViewModel aiSettings, UiPreferences? preferences = null)
    {
        this.aiSettings = aiSettings;
        this.preferences = preferences ?? new UiPreferences();
        InitializeComponent();
        MaxHeight = SystemParameters.WorkArea.Height * 0.95;
        DataContext = model;
        Loaded += (_, _) => FileSelectButton.Focus();
        model.PropertyChanged += OnModelChanged;
        Closed += (_, _) => model.PropertyChanged -= OnModelChanged;
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(MainWindowViewModel.IsBusy) &&
            DataContext is MainWindowViewModel { IsBusy: false, FileLoadedSuccessfully: true })
            Dispatcher.BeginInvoke(() => WeekSelector.Focus());
    }
    private void OnOpenPreferences(object sender, RoutedEventArgs args) => OpenSettings(0);
    private void OnOpenSettings(object sender, RoutedEventArgs args) => OpenSettings(0);
    private void OpenSettings(int tab)
    {
        var window = new AiSettingsWindow(aiSettings, preferences, tab) { Owner = this };
        using var backdrop = new ModalBackdrop(this);
        window.ShowDialog();
        ((MainWindowViewModel)DataContext).RefreshConnection();
    }
}
