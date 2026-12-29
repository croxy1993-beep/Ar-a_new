using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace Aria;

/// <summary>Gerçek ses seviyesine bağlı halkalar: konuşurken TTS, dinlerken mikrofon. Ses yoksa durur.</summary>
public sealed class VoiceOrb : FrameworkElement
{
    public Func<double> Source = () => 0;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    double _level;

    public VoiceOrb()
    {
        _timer.Tick += (_, _) =>
        {
            var target = Math.Clamp(Source(), 0, 1);
            var next = _level + (target - _level) * 0.45;
            if (Math.Abs(next - _level) < 0.002) return;
            _level = next;
            InvalidateVisual();
        };
        IsVisibleChanged += (_, _) => { if (IsVisible && Perf.Anim) _timer.Start(); else _timer.Stop(); };
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight, r = Math.Min(w, h) / 2;
        if (r <= 4) return;
        var c = new Point(w / 2, h / 2);
        for (int i = 0; i < 3; i++)
        {
            double radius = r * (0.62 + i * 0.11 + _level * (0.05 + i * 0.05));
            byte alpha = (byte)Math.Clamp(150 - i * 45 + _level * 90, 0, 255);
            dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb(alpha, 192, 132, 252)), 2 + _level * 3), c, radius, radius);
        }
        dc.DrawEllipse(new RadialGradientBrush(Color.FromArgb((byte)(60 + _level * 150), 168, 85, 247), Color.FromArgb(0, 168, 85, 247)), null, c, r, r);
    }
}
