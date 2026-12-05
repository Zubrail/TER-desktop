using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using v2rayN.Desktop.Common;

namespace v2rayN.Desktop.Views;

/// <summary>Decorative state wave; never samples or changes the VPN engine.</summary>
public partial class TermitusFutureConnection : UserControl
{
    private readonly DispatcherTimer _motion;
    private readonly List<Visual> _ancestors = [];
    private Window? _window;
    private double _phase;

    public TermitusFutureConnection()
    {
        InitializeComponent();
        TermitusMotion.DetectOnce();
        _motion = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(66) };
        _motion.Tick += (_, _) => Advance();
        AttachedToVisualTree += (_, _) =>
        {
            _window = TopLevel.GetTopLevel(this) as Window;
            if (_window != null) _window.PropertyChanged += VisibilityChanged;
            foreach (var ancestor in this.GetVisualAncestors().Where(v => v != _window))
            {
                _ancestors.Add(ancestor);
                ancestor.PropertyChanged += VisibilityChanged;
            }
            UpdateMotion();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _motion.Stop();
            if (_window != null) _window.PropertyChanged -= VisibilityChanged;
            foreach (var ancestor in _ancestors) ancestor.PropertyChanged -= VisibilityChanged;
            _ancestors.Clear();
            _window = null;
        };
        PropertyChanged += VisibilityChanged;
        RenderWave();
    }

    private void VisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty || e.Property == Window.IsActiveProperty ||
            e.Property == Window.WindowStateProperty)
            Dispatcher.UIThread.Post(UpdateMotion, DispatcherPriority.Background);
    }

    private bool CanAnimate => IsEffectivelyVisible && !TermitusMotion.Reduced &&
        _window is { IsVisible: true, IsActive: true } && _window.WindowState != WindowState.Minimized;

    private void UpdateMotion()
    {
        if (CanAnimate) _motion.Start(); else _motion.Stop();
    }

    private void Advance()
    {
        if (!CanAnimate) { _motion.Stop(); return; }
        _phase = (_phase + Math.PI / 45) % (Math.PI * 2);
        RenderWave();
    }

    private void RenderWave()
    {
        // Neutral idle wave stays small; stronger colour and motion follow actual UI state.
        var amplitude = waveMain.Classes.Contains("connected") || waveMain.Classes.Contains("busy") ? 8.0 : 5.0;
        waveMain.Data = waveGlow.Data = Wave(amplitude, _phase);
        waveAlt.Data = Wave(amplitude * 0.8, _phase + Math.PI);
        waveRibbon.Data = Ribbon(amplitude, _phase);
        waveRibbonAlt.Data = Ribbon(amplitude * 0.8, _phase + Math.PI);
    }

    private static StreamGeometry Ribbon(double amplitude, double phase)
    {
        var geometry = new StreamGeometry();
        using var context = geometry.Open();
        for (var edge = 0; edge < 2; edge++)
        for (var i = 0; i <= 60; i++)
        {
            var sample = edge == 0 ? i : 60 - i;
            var x = sample * 6.0;
            var envelope = Math.Sin(Math.PI * sample / 60);
            var y = 12 + Math.Sin(x / 32 + phase + edge * 0.9) * amplitude * envelope;
            if (edge == 0 && i == 0) context.BeginFigure(new Point(x, y), true);
            else context.LineTo(new Point(x, y));
        }
        context.EndFigure(true);
        return geometry;
    }

    private static StreamGeometry Wave(double amplitude, double phase)
    {
        var geometry = new StreamGeometry();
        using var context = geometry.Open();
        for (var i = 0; i <= 60; i++)
        {
            var x = i * 6.0;
            var envelope = Math.Sin(Math.PI * i / 60);
            var y = 12 + Math.Sin(x / 32 + phase) * amplitude * envelope;
            var point = new Point(x, y);
            if (i == 0) context.BeginFigure(point, false); else context.LineTo(point);
        }
        context.EndFigure(false);
        return geometry;
    }
}
