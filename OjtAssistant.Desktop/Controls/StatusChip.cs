using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;

namespace OjtAssistant.Desktop.Controls;

/// <summary>Outcome feedback uses an icon and text; round lights are reserved for connection status.</summary>
public sealed class StatusChip : UserControl
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string),
        typeof(StatusChip), new PropertyMetadata("", Changed));
    public static readonly DependencyProperty StateProperty = DependencyProperty.Register(nameof(State), typeof(StatusState),
        typeof(StatusChip), new PropertyMetadata(StatusState.Neutral, Changed));
    private readonly TextBlock symbol = new() { Margin = new Thickness(0, 0, 8, 0), FontWeight = FontWeights.SemiBold };
    private readonly TextBlock label = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Border surface = new() { BorderThickness = new Thickness(2), Padding = new Thickness(8, 4, 8, 4) };
    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public StatusState State { get => (StatusState)GetValue(StateProperty); set => SetValue(StateProperty, value); }
    public StatusChip()
    {
        var panel = new DockPanel();
        panel.Children.Add(symbol); panel.Children.Add(label); surface.Child = panel;
        Content = surface;
        HorizontalAlignment = HorizontalAlignment.Left;
        AutomationProperties.SetLiveSetting(this, AutomationLiveSetting.Polite);
        Loaded += (_, _) => Update();
    }
    private static void Changed(DependencyObject sender, DependencyPropertyChangedEventArgs args) => ((StatusChip)sender).Update();
    private void Update()
    {
        surface.Visibility = string.IsNullOrWhiteSpace(Text) ? Visibility.Collapsed : Visibility.Visible;
        label.Text = Text;
        AutomationProperties.SetName(this, Text);
        var color = State switch { StatusState.Success => "Green", StatusState.Warning => "Yellow",
            StatusState.Error => "Red", StatusState.Busy => "Cyan", _ => "Cream" };
        symbol.Text = State switch { StatusState.Success => "✓", StatusState.Warning => "!", StatusState.Error => "✕",
            StatusState.Busy => "…", _ => "i" };
        surface.Background = (Brush)FindResource($"Brush.{color}");
        surface.BorderBrush = (Brush)FindResource("Brush.Ink");
        Foreground = (Brush)FindResource(State == StatusState.Error ? "Brush.Paper" : "Brush.Ink");
        if (IsLoaded) UIElementAutomationPeer.CreatePeerForElement(this)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
}
