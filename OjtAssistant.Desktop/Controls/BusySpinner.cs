using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace OjtAssistant.Desktop.Controls;

public sealed class BusySpinner : FrameworkElement
{
    public BusySpinner() { Width = 30; Height = 30; IsHitTestVisible = false; }
    protected override void OnRender(DrawingContext context)
    {
        var rotation = new RotateTransform(0, 15, 15);
        rotation.BeginAnimation(RotateTransform.AngleProperty,
            new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1)) { RepeatBehavior = RepeatBehavior.Forever });
        context.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromRgb(212, 221, 210)), 3), new Point(15, 15), 11, 11);
        context.PushTransform(rotation);
        var arc = new StreamGeometry();
        using (var geometry = arc.Open())
        {
            geometry.BeginFigure(new Point(15, 4), false, false);
            geometry.ArcTo(new Point(26, 15), new Size(11, 11), 0, false, SweepDirection.Clockwise, true, false);
        }
        arc.Freeze();
        context.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromRgb(57, 116, 74)), 3), arc);
        context.Pop();
    }
}
