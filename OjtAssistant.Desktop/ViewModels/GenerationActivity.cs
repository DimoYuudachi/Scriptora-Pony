using OjtAssistant.Desktop.Resources;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using OjtAssistant.Desktop.Configuration;

namespace OjtAssistant.Desktop.ViewModels;

public enum GenerationState { Idle, Loading, Running, LongWait, Cancelling, Succeeded, PartiallySucceeded, Failed, Cancelled }

public sealed partial class GenerationActivity : ObservableObject, IDisposable
{
    private const int LongWaitSeconds = 30;
    private const int RotationSeconds = 6;
    private readonly UiPreferences preferences;
    private readonly Stopwatch elapsed = new();
    private readonly DispatcherTimer timer;
    private TimeSpan runningStarted;
    private bool longWaitRunning;
    private string waitingMessageKey = string.Empty;
    private string? alternateMessageKey;
    private string? longWaitMessageKey;

    [ObservableProperty] private GenerationState state;
    [ObservableProperty] private string message = "";
    [ObservableProperty] private string detail = "";

    public GenerationActivity(UiPreferences preferences)
    {
        this.preferences = preferences;
        timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += Tick;
        preferences.PropertyChanged += PreferenceChanged;
        SystemParameters.StaticPropertyChanged += SystemPreferenceChanged;
    }

    public bool IsActive => State is GenerationState.Loading or GenerationState.Running or GenerationState.LongWait or GenerationState.Cancelling;
    public bool CanStop => IsActive && State != GenerationState.Cancelling;
    public bool IsFailed => State == GenerationState.Failed;
    public Controls.StatusState ResultStatus => State switch {
        GenerationState.Succeeded => Controls.StatusState.Success,
        GenerationState.PartiallySucceeded => Controls.StatusState.Warning,
        GenerationState.Failed => Controls.StatusState.Error,
        _ => Controls.StatusState.Neutral
    };
    public bool MotionAllowed => preferences.ShowWaitingAnimation && SystemParameters.ClientAreaAnimation;
    public GenerationState HorseState => State == GenerationState.LongWait && longWaitRunning ? GenerationState.Running : State;

    public void Start()
    {
        Detail = "";
        longWaitRunning = false;
        elapsed.Restart();
        runningStarted = TimeSpan.Zero;
        BeginPhase(GenerationState.Loading, "Progress.FileChecking");
        timer.Start();
    }

    public void Synchronizing() =>
        BeginPhase(GenerationState.Loading, "Progress.FilePony", "Progress.FileNotes", "Progress.FilePony");

    public void Generating() =>
        BeginPhase(GenerationState.Running, "Progress.DraftPony", "Progress.DraftNotes", "Message.056");

    private void BeginPhase(GenerationState phase, string key, string? alternateKey = null, string? longWaitKey = null)
    {
        runningStarted = elapsed.Elapsed;
        waitingMessageKey = key;
        alternateMessageKey = alternateKey;
        longWaitMessageKey = longWaitKey;
        longWaitRunning = false;
        Change(phase, UiText.Get(key));
    }

    public void Finish(GenerationState result, string text, string explanation = "")
    {
        timer.Stop();
        elapsed.Stop();
        Detail = explanation;
        Change(result, text);
    }

    public void Dismiss() => Change(GenerationState.Idle, "");

    public void Cancelling()
    {
        if (!CanStop) return;
        timer.Stop();
        Change(GenerationState.Cancelling, UiText.Get("Message.055"));
    }

    private void Tick(object? sender, EventArgs args) =>
        UpdateWaitingMessage((elapsed.Elapsed - runningStarted).TotalSeconds);

    private void UpdateWaitingMessage(double seconds)
    {
        if (State is GenerationState.Loading or GenerationState.Running)
        {
            if (longWaitMessageKey is not null && seconds >= LongWaitSeconds)
                Change(GenerationState.LongWait, UiText.Get(longWaitMessageKey));
            else if (alternateMessageKey is not null)
                Message = UiText.Get(seconds % (RotationSeconds * 2) < RotationSeconds
                    ? waitingMessageKey : alternateMessageKey);
        }

        if (State != GenerationState.LongWait) return;
        var running = (seconds - LongWaitSeconds) % (RotationSeconds * 2) >= RotationSeconds;
        Message = UiText.Get(running ? alternateMessageKey! : longWaitMessageKey!);
        if (running == longWaitRunning) return;
        longWaitRunning = running;
        OnPropertyChanged(nameof(HorseState));
    }

    private void Change(GenerationState value, string text)
    {
        State = value;
        Message = text;
        foreach (var name in new[] { nameof(IsActive), nameof(CanStop), nameof(IsFailed), nameof(ResultStatus), nameof(HorseState) })
            OnPropertyChanged(name);
    }

    private void PreferenceChanged(object? sender, PropertyChangedEventArgs args) => OnPropertyChanged(nameof(MotionAllowed));
    private void SystemPreferenceChanged(object? sender, PropertyChangedEventArgs args) => OnPropertyChanged(nameof(MotionAllowed));
    public void Dispose()
    {
        timer.Stop();
        preferences.PropertyChanged -= PreferenceChanged;
        SystemParameters.StaticPropertyChanged -= SystemPreferenceChanged;
    }
}
