using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace ByteRecorder;

/// <summary>Selo na tela avisando que zoom/marcador estão ligados. Não aparece na gravação (excluído da captura) e não rouba cliques.</summary>
public sealed class ToolOverlay : Window
{
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr h, int i, int v);
    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr h, uint a);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint f);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RC r);
    [StructLayout(LayoutKind.Sequential)] private struct RC { public int L, T, R, B; }

    private readonly StackPanel _panel = new() { Orientation = Orientation.Horizontal };
    private readonly int _monLeft, _monTop, _monW;
    private bool _zoom, _draw;

    public ToolOverlay(int monLeft, int monTop, int monW)
    {
        _monLeft = monLeft; _monTop = monTop; _monW = monW;
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent;
        ShowInTaskbar = false; Topmost = true; ShowActivated = false; Focusable = false; ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        Content = new Border { Padding = new Thickness(6), Child = _panel };
        SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(this).Handle;
            // 0x80 TOOLWINDOW, 0x20 TRANSPARENT (cliques passam), 0x08000000 NOACTIVATE
            SetWindowLong(h, -20, GetWindowLong(h, -20) | 0x80 | 0x20 | 0x08000000);
            SetWindowDisplayAffinity(h, 0x11);   // WDA_EXCLUDEFROMCAPTURE: some da gravação
        };
    }

    private static Border Pill(string text, Color c) => new()
    {
        Background = new SolidColorBrush(Color.FromArgb(235, 14, 14, 24)),
        BorderBrush = new SolidColorBrush(c), BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(14),
        Padding = new Thickness(14, 6, 16, 6), Margin = new Thickness(4, 0, 4, 0),
        Child = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children =
            {
                new System.Windows.Shapes.Ellipse { Width = 11, Height = 11, Fill = new SolidColorBrush(c), Margin = new Thickness(0, 0, 9, 0), VerticalAlignment = VerticalAlignment.Center },
                new TextBlock { Text = text, Foreground = Brushes.White, FontSize = 16, FontWeight = FontWeights.SemiBold, FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI") }
            }
        }
    };

    public void SetState(bool zoom, bool draw)
    {
        if (zoom == _zoom && draw == _draw && IsVisible == (zoom || draw)) return;
        if (zoom != _zoom || draw != _draw)
        {
            _zoom = zoom; _draw = draw;
            _panel.Children.Clear();
            if (zoom) _panel.Children.Add(Pill("ZOOM LIGADO", Color.FromRgb(0x19, 0xD3, 0xF0)));
            if (draw) _panel.Children.Add(Pill("MARCADOR LIGADO", Color.FromRgb(0xFF, 0x3B, 0x4A)));
        }
        if (!zoom && !draw) { Hide(); return; }
        if (!IsVisible) Show();
        UpdateLayout();
        var h = new WindowInteropHelper(this).Handle;
        GetWindowRect(h, out var r);
        int w = r.R - r.L;
        // topo e centro do monitor; HWND_TOPMOST = -1, NOSIZE|NOACTIVATE
        SetWindowPos(h, new IntPtr(-1), _monLeft + (_monW - w) / 2, _monTop + 24, 0, 0, 0x0001 | 0x0010);
    }
}
