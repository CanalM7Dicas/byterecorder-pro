using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ByteRecorder.Controls;

/// <summary>Medidor de nível segmentado (verde → amarelo → vermelho), valor 0..1.</summary>
public class LevelMeter : FrameworkElement
{
    public static readonly DependencyProperty LevelProperty = DependencyProperty.Register(
        nameof(Level), typeof(double), typeof(LevelMeter),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
    public double Level { get => (double)GetValue(LevelProperty); set => SetValue(LevelProperty, value); }

    private static readonly Brush Off = Freeze(new SolidColorBrush(Color.FromRgb(0x24, 0x24, 0x33)));
    private static readonly Brush Green = Freeze(new SolidColorBrush(Color.FromRgb(0x22, 0xD6, 0x4F)));
    private static readonly Brush Yellow = Freeze(new SolidColorBrush(Color.FromRgb(0xF5, 0xC8, 0x18)));
    private static readonly Brush Red = Freeze(new SolidColorBrush(Color.FromRgb(0xF0, 0x44, 0x4A)));
    private static Brush Freeze(Brush b) { b.Freeze(); return b; }

    protected override void OnRender(DrawingContext dc)
    {
        const int segs = 44;
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        double gap = 2, sw = (w - gap * (segs - 1)) / segs;
        int on = (int)Math.Round(Math.Clamp(Level, 0, 1) * segs);
        for (int i = 0; i < segs; i++)
        {
            double frac = i / (double)segs;
            Brush b = i >= on ? Off : frac < 0.7 ? Green : frac < 0.9 ? Yellow : Red;
            dc.DrawRoundedRectangle(b, null, new Rect(i * (sw + gap), 0, sw, h), 1, 1);
        }
    }
}
