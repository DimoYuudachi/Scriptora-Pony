using OjtAssistant.Desktop.Resources;
using OjtAssistant.Desktop.Configuration;
using System.ComponentModel;
using System.Windows;
using OjtAssistant.Desktop.ViewModels;

namespace OjtAssistant.Desktop.Views;

public partial class AiSettingsWindow : Window
{
    private readonly AiSettingsViewModel model;
    private readonly UiPreferences preferences;
    private bool initializing = true;

    public AiSettingsWindow(AiSettingsViewModel model, UiPreferences? preferences = null, int initialTab = 0)
    {
        this.model = model;
        this.preferences = preferences ?? new UiPreferences();
        InitializeComponent();
        model.IsLogoutConfirmationOpen = false;
        model.RefreshConnection();
        model.StatusMessage = "";
        DataContext = model;
        SettingsTabs.SelectedIndex = initialTab;
        ApiKeyBox.Password = model.ApiKey;
        AnimationSwitch.IsChecked = this.preferences.ShowWaitingAnimation;
        AnimationValue.Text = AnimationSwitch.IsChecked == true ? UiText.Get("Message.057") : UiText.Get("Message.058");
        AppearanceError.Text = this.preferences.LoadError ?? "";
        initializing = false;
        SourceInitialized += (_, _) => {
            MaxHeight = SystemParameters.WorkArea.Height * 0.95;
            MaxWidth = SystemParameters.WorkArea.Width * 0.95;
            MinHeight = Math.Min(MinHeight, MaxHeight);
            MinWidth = Math.Min(MinWidth, MaxWidth);
            Height = Math.Min(Height, MaxHeight);
            Width = Math.Min(Width, MaxWidth);
        };
        Loaded += (_, _) => {
            Left = Math.Clamp(Left, SystemParameters.WorkArea.Left, SystemParameters.WorkArea.Right - ActualWidth);
            Top = Math.Clamp(Top, SystemParameters.WorkArea.Top, SystemParameters.WorkArea.Bottom - ActualHeight);
        };
        model.PropertyChanged += OnModelChanged;
        model.ResponseModelChanged += OnResponseModelChanged;
        Closed += (_, _) =>
        {
            model.PropertyChanged -= OnModelChanged;
            model.ResponseModelChanged -= OnResponseModelChanged;
        };
    }

    private void OnResponseModelChanged(object? sender, EventArgs args) =>
        Dispatcher.BeginInvoke(() => model.RefreshConnection());

    private void OnModelChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(model.IsBusy) && !model.IsBusy &&
            model.SignInChatGptCommand.IsRunning && model.IsChatGptSignedIn) Activate();
    }
    private void OnApiExpanded(object sender, RoutedEventArgs args)
    {
        if (initializing) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (!IsLoaded) return;
            UpdateLayout();
            ApiUrlInput.Focus();
            ConnectionScroll.ScrollToVerticalOffset(Math.Max(0, ApiExpander.TranslatePoint(new Point(0, 0), ConnectionContent).Y - 8));
        });
    }

    private void OnAbout(object sender, RoutedEventArgs args) =>
        new AboutWindow { Owner = this }.ShowDialog();

    private void OnPasswordChanged(object sender, RoutedEventArgs args) => model.ApiKey = ApiKeyBox.Password;
    private void OnSignOut(object sender, RoutedEventArgs args)
    {
        model.IsLogoutConfirmationOpen = true;
        Dispatcher.BeginInvoke(() => CancelLogoutButton.Focus());
    }
    private void OnCancelLogout(object sender, RoutedEventArgs args) => model.IsLogoutConfirmationOpen = false;
    private async void OnConfirmLogout(object sender, RoutedEventArgs args)
    {
        await model.SignOutChatGptCommand.ExecuteAsync(null);
        model.IsLogoutConfirmationOpen = false;
    }
    private void OnAnimationChanged(object sender, RoutedEventArgs args)
    {
        if (initializing) return;
        try
        {
            preferences.SetWaitingAnimation(AnimationSwitch.IsChecked == true);
            AnimationValue.Text = AnimationSwitch.IsChecked == true ? UiText.Get("Message.057") : UiText.Get("Message.058");
            AppearanceError.Text = "";
        }
        catch (Exception ex)
        {
            AppearanceError.Text = UiError.Message(ex, "Error.SettingsSave");
            initializing = true;
            AnimationSwitch.IsChecked = preferences.ShowWaitingAnimation;
            initializing = false;
        }
    }
    private void OnRevealKey(object sender, RoutedEventArgs args)
    {
        var show = RevealKey.IsChecked == true;
        if (!show) ApiKeyBox.Password = model.ApiKey;
        ApiKeyBox.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        VisibleApiKey.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }
    private void OnCancel(object sender, RoutedEventArgs args)
    {
        model.TestApiCommand.Cancel();
        model.SaveApiCommand.Cancel();
        model.SignInChatGptCommand.Cancel();
    }
    private void OnClose(object sender, RoutedEventArgs args) => Close();
    protected override void OnClosing(CancelEventArgs args)
    {
        if (model.IsBusy) args.Cancel = true;
        base.OnClosing(args);
    }
}



