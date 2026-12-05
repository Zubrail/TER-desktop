using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using v2rayN.Desktop.Common;

namespace v2rayN.Desktop.Views;

/// <summary>Local decorative signal motion; suspended offscreen and in reduced-motion mode.</summary>
public partial class TermitusFutureGlobe : UserControl
{
    private readonly DispatcherTimer _motion;
    private Window? _window;
    private readonly List<Visual> _ancestors = [];
    private double _phase;
    private readonly TranslateTransform[] _starMotion;
    private readonly double[] _starOpacity;
    private readonly TranslateTransform _signalOneMotion = new();
    private readonly TranslateTransform _signalTwoMotion = new();
    private readonly ScaleTransform _pulseScale = new();
    private readonly (Control Dot, double X, double Y, double Offset)[] _stars;

    public TermitusFutureGlobe()
    {
        InitializeComponent();
        _stars = [(starOne, 28, 54, 0), (starTwo, 112, 145, 0.8),
            (starThree, 52, 282, 1.7), (starFour, 226, 28, 2.4),
            (starFive, 708, 86, 3.2), (starSix, 760, 298, 4.1),
            (starSeven, 182, 378, 4.8), (starEight, 656, 414, 5.5)];
        // Animation updates rendering transforms only; Canvas positions/sizes would
        // invalidate layout of the full masked Earth viewport on every tick.
        _starMotion = _stars.Select(_ => new TranslateTransform()).ToArray();
        _starOpacity = _stars.Select(s => s.Dot.Opacity).ToArray();
        SizeChanged += (_, _) => PositionSignals();
        for (var i = 0; i < _stars.Length; i++)
        {
            var (dot, x, y, _) = _stars[i];
            Canvas.SetLeft(dot, x); Canvas.SetTop(dot, y);
            dot.RenderTransform = _starMotion[i];
        }
        Canvas.SetLeft(signalOne, 317.5); Canvas.SetTop(signalOne, 207.5);
        Canvas.SetLeft(signalTwo, 318); Canvas.SetTop(signalTwo, 198);
        signalOne.RenderTransform = _signalOneMotion;
        signalTwo.RenderTransform = _signalTwoMotion;
        nodePulse.Width = nodePulse.Height = 24;
        Canvas.SetLeft(nodePulse, 213); Canvas.SetTop(nodePulse, 118);
        nodePulse.RenderTransformOrigin = RelativePoint.Center;
        nodePulse.RenderTransform = _pulseScale;
        TermitusMotion.DetectOnce();
        _motion = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(66) };
        _motion.Tick += (_, _) => Advance();
        AttachedToVisualTree += (_, _) =>
        {
            _window = TopLevel.GetTopLevel(this) as Window;
            if (_window != null) _window.PropertyChanged += WindowChanged;
            foreach (var ancestor in this.GetVisualAncestors().Where(v => v != _window))
            {
                _ancestors.Add(ancestor);
                ancestor.PropertyChanged += WindowChanged;
            }
            UpdateMotion();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _motion.Stop();
            if (_window != null) _window.PropertyChanged -= WindowChanged;
            foreach (var ancestor in _ancestors) ancestor.PropertyChanged -= WindowChanged;
            _ancestors.Clear();
            _window = null;
        };
        PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty) Dispatcher.UIThread.Post(UpdateMotion, DispatcherPriority.Background);
        };
        PositionSignals();
    }

    private void WindowChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Window.IsActiveProperty || e.Property == IsVisibleProperty ||
            e.Property == Window.WindowStateProperty)
            Dispatcher.UIThread.Post(UpdateMotion, DispatcherPriority.Background);
    }

    private void UpdateMotion()
    {
        var active = IsEffectivelyVisible && _window is { IsVisible: true, IsActive: true }
            && _window.WindowState != WindowState.Minimized && !TermitusMotion.Reduced;
        if (active) _motion.Start(); else _motion.Stop();
    }

    private void Advance()
    {
        if (TermitusMotion.Reduced || !IsEffectivelyVisible ||
            _window is not { IsVisible: true, IsActive: true } || _window.WindowState == WindowState.Minimized)
        {
            _motion.Stop();
            return;
        }
        _phase = (_phase + 0.066 / 5.0) % 1.0;
        PositionSignals();
    }

    private void PositionSignals()
    {
        var angle = _phase * Math.PI * 2;
        // Bounded drift; no particle simulation, bitmap regeneration or additional timer.
        for (var i = 0; i < _stars.Length; i++)
        {
            var offset = _stars[i].Offset;
            _starMotion[i].X = Math.Sin(angle + offset) * 3;
            _starMotion[i].Y = Math.Cos(angle + offset) * 2;
            _stars[i].Dot.Opacity = _starOpacity[i] * FadeAt(_stars[i].Y + _starMotion[i].Y);
        }
        _signalOneMotion.X = Math.Cos(angle) * 230;
        _signalOneMotion.Y = Math.Sin(angle) * 90;
        _signalTwoMotion.X = Math.Cos(angle + 2.1) * 205;
        _signalTwoMotion.Y = Math.Sin(angle + 2.1) * 125;
        signalOne.Opacity = FadeAt(210 + _signalOneMotion.Y);
        signalTwo.Opacity = FadeAt(200 + _signalTwoMotion.Y);
        var pulse = _phase * 2 % 1;
        var scale = (6 + pulse * 18) / 24;
        _pulseScale.ScaleX = _pulseScale.ScaleY = scale;
        nodePulse.StrokeThickness = 1 / scale;
        nodePulse.Opacity = 0.75 * (1 - pulse) * FadeAt(130);
    }
    private double FadeAt(double sourceY)
    {
        if (Bounds.Height <= 0) return 1;
        var scale = Math.Max(Bounds.Width / 800, Bounds.Height / 460);
        return Math.Clamp((Bounds.Height - sourceY * scale) / (Bounds.Height * 0.35), 0, 1);
    }

}
