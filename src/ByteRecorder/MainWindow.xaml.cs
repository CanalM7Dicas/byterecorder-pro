using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ByteRecorder.Capture;
using ByteRecorder.Core;
using NAudio.CoreAudioApi;

namespace ByteRecorder;

public partial class MainWindow : Window
{
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr h);

    private readonly RecorderSettings _s = SettingsStore.Load();
    private Recorder? _rec;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private readonly DispatcherTimer _previewTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly List<(string? Id, string Name)> _mics = new();
    private List<MonitorInfo> _monitors = new();
    private InputHooks? _capHooks, _appHooks;
    private bool _loading = true;
    private float _meterMic, _meterDesk;

    public MainWindow()
    {
        InitializeComponent();
        _monitors = Monitors.List();
        foreach (var m in _monitors) MonitorBox.Items.Add(m);
        foreach (var f in new[] { 24, 30, 60, 120 }) FpsBox.Items.Add(f + " fps");
        foreach (var sc in new[] { "Nativa (100%)", "75%", "50% (PC fraco)" }) ScaleBox.Items.Add(sc);

        _mics.Add((null, "Sem microfone"));
        _mics.Add(("default", "Microfone padrão"));
        try
        {
            using var en = new MMDeviceEnumerator();
            foreach (var d in en.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active)) _mics.Add((d.ID, d.FriendlyName));
        }
        catch { }
        foreach (var m in _mics) MicBox.Items.Add(m.Name);

        ApplySettingsToUi();
        _loading = false;

        DeskSlider.ValueChanged += (_, _) => { DeskLabel.Text = $"{DeskSlider.Value:0} dB"; ApplyLiveGain(); };
        MicSlider.ValueChanged += (_, _) => { MicLabel.Text = $"{MicSlider.Value:0} dB"; ApplyLiveGain(); };
        ZoomSlider.ValueChanged += (_, _) => ZoomLevelLabel.Text = $"Nível {ZoomSlider.Value:0.0#}x";
        DeskLabel.Text = $"{DeskSlider.Value:0} dB"; MicLabel.Text = $"{MicSlider.Value:0} dB";
        ZoomLevelLabel.Text = $"Nível {ZoomSlider.Value:0.0#}x";

        _timer.Tick += (_, _) => Tick();
        _previewTimer.Tick += (_, _) => UpdatePreview();
        _previewTimer.Start(); UpdatePreview();

        _appHooks = new InputHooks { Enabled = true };
        RebuildHotkeys();
        _appHooks.Start();

        StateChanged += (_, _) =>
        {
            bool max = WindowState == WindowState.Maximized;
            Root.Margin = max ? new Thickness(7) : new Thickness(0);
            MaxIcon.Text = max ? "" : "";
        };
        Closing += (_, _) =>
        {
            try { ReadUiIntoSettings(); SettingsStore.Save(_s); } catch { }
            try { _rec?.Stop(); _rec?.Dispose(); _appHooks?.Dispose(); _capHooks?.Dispose(); } catch { }
        };
    }

    // ---------- configurações <-> interface ----------
    private void ApplySettingsToUi()
    {
        MonitorBox.SelectedIndex = Math.Clamp(_s.MonitorIndex, 0, _monitors.Count - 1);
        var fi = Array.IndexOf(new[] { 24, 30, 60, 120 }, _s.Fps); FpsBox.SelectedIndex = fi < 0 ? 2 : fi;
        ScaleBox.SelectedIndex = _s.Scale >= 0.99 ? 0 : _s.Scale >= 0.7 ? 1 : 2;
        BitrateBox.Text = _s.BitrateKbps.ToString();
        var mi = _mics.FindIndex(m => m.Id == _s.MicDeviceId); MicBox.SelectedIndex = mi < 0 ? 1 : mi;
        MicSlider.Value = Math.Clamp(_s.MicGainDb, -40, 12); DeskSlider.Value = Math.Clamp(_s.DesktopGainDb, -40, 12);
        GlowCheck.IsChecked = _s.Fx.CursorGlow; RingCheck.IsChecked = _s.Fx.ClickRing;
        ZoomCheck.IsChecked = _s.Fx.Zoom; ZoomSlider.Value = Math.Clamp(_s.Fx.ZoomLevel, 1.25, 4);
        DrawCheck.IsChecked = _s.Fx.Draw; BlockCheck.IsChecked = _s.BlockDrawKey;
        MinimizeCheck.IsChecked = _s.MinimizeOnRecord; CursorCheck.IsChecked = _s.CaptureCursor;
        FolderBox.Text = _s.OutputFolder;
        UpdateMuteIcons(); UpdateKeyTexts();
    }

    private void ReadUiIntoSettings()
    {
        _s.MonitorIndex = Math.Max(0, MonitorBox.SelectedIndex);
        _s.Fps = new[] { 24, 30, 60, 120 }[Math.Max(0, FpsBox.SelectedIndex)];
        _s.Scale = ScaleBox.SelectedIndex switch { 1 => 0.75, 2 => 0.5, _ => 1.0 };
        if (int.TryParse(BitrateBox.Text, out var kbps) && kbps >= 500) _s.BitrateKbps = kbps;
        _s.MicDeviceId = _mics[Math.Max(0, MicBox.SelectedIndex)].Id;
        _s.DesktopGainDb = DeskSlider.Value; _s.MicGainDb = MicSlider.Value;
        _s.Fx.CursorGlow = GlowCheck.IsChecked == true; _s.Fx.ClickRing = RingCheck.IsChecked == true;
        _s.Fx.Zoom = ZoomCheck.IsChecked == true; _s.Fx.ZoomLevel = ZoomSlider.Value;
        _s.Fx.Draw = DrawCheck.IsChecked == true; _s.BlockDrawKey = BlockCheck.IsChecked == true;
        _s.MinimizeOnRecord = MinimizeCheck.IsChecked == true; _s.CaptureCursor = CursorCheck.IsChecked == true;
    }

    // ---------- barra de título ----------
    private void Min_Click(object s, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Max_Click(object s, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Close_Click(object s, RoutedEventArgs e) => Close();
    private void Settings_Click(object s, RoutedEventArgs e) => SettingsLayer.Visibility = Visibility.Visible;
    private void CloseSettings_Click(object s, RoutedEventArgs e) { SettingsLayer.Visibility = Visibility.Collapsed; ReadUiIntoSettings(); SettingsStore.Save(_s); }

    // ---------- áudio ----------
    private void UpdateMuteIcons()
    {
        MicMuteIcon.Text = _s.MicMuted ? "" : "";
        DeskMuteIcon.Text = _s.DesktopMuted ? "" : "";
        MicMuteBtn.Opacity = _s.MicMuted ? 0.6 : 1; DeskMuteBtn.Opacity = _s.DesktopMuted ? 0.6 : 1;
    }
    private void MicMute_Click(object s, RoutedEventArgs e) { _s.MicMuted = !_s.MicMuted; UpdateMuteIcons(); ApplyLiveGain(); }
    private void DeskMute_Click(object s, RoutedEventArgs e) { _s.DesktopMuted = !_s.DesktopMuted; UpdateMuteIcons(); ApplyLiveGain(); }
    private void ApplyLiveGain()
    {
        if (_loading || _rec?.Audio == null) return;
        _rec.Audio.SetMicGainDb(_s.MicMuted ? -100 : MicSlider.Value);
        _rec.Audio.SetDesktopGainDb(_s.DesktopMuted ? -100 : DeskSlider.Value);
    }

    // ---------- prévia leve (só quando não está gravando) ----------
    private void UpdatePreview()
    {
        if (_rec != null || WindowState == WindowState.Minimized || !IsVisible) return;
        try
        {
            var mon = _monitors[Math.Clamp(MonitorBox.SelectedIndex, 0, _monitors.Count - 1)];
            int tw = 640, th = Math.Max(1, tw * mon.Height / mon.Width);
            using var full = new Bitmap(mon.Width, mon.Height);
            using (var g = Graphics.FromImage(full)) g.CopyFromScreen(mon.Left, mon.Top, 0, 0, full.Size);
            using var small = new Bitmap(tw, th);
            using (var g = Graphics.FromImage(small)) { g.InterpolationMode = InterpolationMode.Bilinear; g.DrawImage(full, 0, 0, tw, th); }
            var h = small.GetHbitmap();
            try
            {
                var src = Imaging.CreateBitmapSourceFromHBitmap(h, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                src.Freeze(); PreviewImage.Source = src;
            }
            finally { DeleteObject(h); }
        }
        catch { }
    }

    // ---------- atalhos globais ----------
    private void RebuildHotkeys()
    {
        if (_appHooks == null) return;
        _appHooks.Extra = new (Binding, Action)[]
        {
            (_s.StartBinding, () => Dispatcher.BeginInvoke(() => { if (_rec == null) StartRecording(); })),
            (_s.PauseBinding, () => Dispatcher.BeginInvoke(TogglePause)),
            (_s.StopBinding,  () => Dispatcher.BeginInvoke(() => { if (_rec != null) StopRecording(); })),
        };
    }

    private void UpdateKeyTexts()
    {
        StartKeyText.Text = "Iniciar: " + _s.StartBinding;
        PauseKeyText.Text = "Pausar / continuar: " + _s.PauseBinding;
        StopKeyText.Text = "Finalizar: " + _s.StopBinding;
        ZoomKeyText.Text = "Tecla do zoom: " + _s.ZoomBinding;
        DrawKeyText.Text = "Tecla do marcador: " + _s.DrawBinding;
    }

    private void StartKey_Click(object s, RoutedEventArgs e) => CaptureKey(StartKeyButton, b => _s.StartBinding = b);
    private void PauseKey_Click(object s, RoutedEventArgs e) => CaptureKey(PauseKeyButton, b => _s.PauseBinding = b);
    private void StopKey_Click(object s, RoutedEventArgs e) => CaptureKey(StopKeyButton, b => _s.StopBinding = b);
    private void ZoomKey_Click(object s, RoutedEventArgs e) => CaptureKey(ZoomKeyButton, b => _s.ZoomBinding = b);
    private void DrawKey_Click(object s, RoutedEventArgs e) => CaptureKey(DrawKeyButton, b => _s.DrawBinding = b);

    /// <summary>Escuta as próximas teclas (globais) até todas serem soltas; Esc sozinho cancela.</summary>
    private void CaptureKey(System.Windows.Controls.Button btn, Action<Binding> apply)
    {
        if (_capHooks != null || _rec != null) return;
        btn.Content = "Pressione…";
        if (_appHooks != null) _appHooks.Enabled = false;
        var collected = new List<int>(); var held = new HashSet<int>();
        _capHooks = new InputHooks { CaptureMode = true };
        _capHooks.KeyCaptured += (vk, down) => Dispatcher.BeginInvoke(() =>
        {
            if (_capHooks == null) return;
            if (down) { held.Add(vk); if (!collected.Contains(vk)) collected.Add(vk); }
            else
            {
                held.Remove(vk);
                if (held.Count == 0 && collected.Count > 0)
                {
                    if (!(collected.Count == 1 && collected[0] == 0x1B)) apply(Binding.Of(collected.ToArray()));
                    _capHooks.Dispose(); _capHooks = null;
                    btn.Content = "Alterar";
                    UpdateKeyTexts(); RebuildHotkeys();
                    if (_appHooks != null) _appHooks.Enabled = true;
                    SettingsStore.Save(_s);
                }
            }
        });
        _capHooks.Start();
    }

    // ---------- pasta ----------
    private void ChooseFolder_Click(object s, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { InitialDirectory = _s.OutputFolder };
        if (dlg.ShowDialog() == true) { _s.OutputFolder = dlg.FolderName; FolderBox.Text = dlg.FolderName; SettingsStore.Save(_s); }
    }

    private void OpenFolder_Click(object s, RoutedEventArgs e)
    {
        Directory.CreateDirectory(_s.OutputFolder);
        Process.Start("explorer.exe", _s.OutputFolder);
    }

    // ---------- gravação ----------
    private void Rec_Click(object s, RoutedEventArgs e) { if (_rec == null) StartRecording(); else StopRecording(); }

    private void TogglePause()
    {
        if (_rec == null) return;
        if (_rec.IsPaused) _rec.Resume(); else _rec.Pause();
        PauseText.Text = _rec.IsPaused ? "Continuar" : "Pausar";
        PauseIcon.Text = _rec.IsPaused ? "" : "";
    }
    private void Pause_Click(object s, RoutedEventArgs e) => TogglePause();

    private void StartRecording()
    {
        if (!int.TryParse(BitrateBox.Text, out var kbps) || kbps < 500) { StatusText.Text = "Bitrate inválido (mínimo 500 kbps)."; return; }
        ReadUiIntoSettings();
        SettingsStore.Save(_s);
        try { _rec = new Recorder(_s); _rec.Start(); }
        catch (Exception ex)
        {
            try { _rec?.Dispose(); } catch { }
            _rec = null; StatusText.Text = "Erro ao iniciar: " + ex.Message; return;
        }
        SetRecordingUi(true);
        if (_s.MinimizeOnRecord) WindowState = WindowState.Minimized;
        _timer.Start();
    }

    private void StopRecording()
    {
        _timer.Stop();
        var r = _rec!; _rec = null;
        var path = r.Stop();
        var err = r.Error; var dropped = r.DroppedFrames; var hw = r.UsingHardware;
        r.Dispose();
        SetRecordingUi(false);
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        _meterMic = _meterDesk = 0; MicMeter.Level = 0; DeskMeter.Level = 0;
        TimerText.Text = "00:00:00";
        StatusText.Text = err != null ? "Erro durante a gravação: " + err.Message
            : $"Salvo: {Path.GetFileName(path)}  ·  {(hw ? "GPU" : "CPU")}  ·  {dropped} frames pulados";
        UpdatePreview();
    }

    private void SetRecordingUi(bool rec)
    {
        RecOverlay.Visibility = rec ? Visibility.Visible : Visibility.Collapsed;
        PauseButton.Visibility = rec ? Visibility.Visible : Visibility.Collapsed;
        PauseText.Text = "Pausar"; PauseIcon.Text = "";
        RecText.Text = rec ? "Parar gravação" : "Iniciar gravação";
        RecIcon.Fill = rec ? System.Windows.Media.Brushes.White : new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFF, 0x3B, 0x4A));
        if (rec) RecIcon.Width = RecIcon.Height = 18; else RecIcon.Width = RecIcon.Height = 22;
        MonitorBox.IsEnabled = FpsBox.IsEnabled = ScaleBox.IsEnabled = BitrateBox.IsEnabled = MicBox.IsEnabled = !rec;
        GlowCheck.IsEnabled = RingCheck.IsEnabled = ZoomCheck.IsEnabled = ZoomSlider.IsEnabled = DrawCheck.IsEnabled = BlockCheck.IsEnabled = !rec;
        ZoomKeyButton.IsEnabled = DrawKeyButton.IsEnabled = !rec;
    }

    private static float ToMeter(float peak)
    {
        if (peak < 0.001f) return 0;
        float db = 20f * MathF.Log10(peak);
        return Math.Clamp((db + 60f) / 60f, 0f, 1f);
    }

    private void Tick()
    {
        if (_rec == null) return;
        if (_rec.Error != null) { StopRecording(); return; }
        var t = _rec.Elapsed;
        TimerText.Text = $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}";
        RecState.Text = _rec.IsPaused ? "Pausado" : "Gravando";
        RecDot.Opacity = _rec.IsPaused ? 0.35 : (t.Milliseconds < 500 ? 1 : 0.45);
        RecBadges.Text = string.Join("   ", new[] { _rec.ZoomOn ? "Zoom ligado" : null, _rec.DrawMode ? "Marcador ligado" : null }.Where(x => x != null));
        RecEngine.Text = $"{(_rec.UsingHardware ? "Encoder da placa de vídeo (GPU)" : "Encoder por software (CPU)")}  ·  {_rec.DroppedFrames} frames pulados";
        StatusText.Text = _rec.IsPaused ? "Pausado — aperte o atalho de pausa para continuar." : "Gravando…";
        if (_rec.Audio != null)
        {
            float d = ToMeter(_rec.Audio.PeakDesktop), m = ToMeter(_rec.Audio.PeakMic);
            _meterDesk = d > _meterDesk ? d : _meterDesk * 0.85f + d * 0.15f;
            _meterMic = m > _meterMic ? m : _meterMic * 0.85f + m * 0.15f;
            DeskMeter.Level = _meterDesk; MicMeter.Level = _meterMic;
        }
    }
}

// ---------- tamanho/posição corretos em qualquer monitor (escalas de DPI diferentes) ----------
public partial class MainWindow
{
    [StructLayout(LayoutKind.Sequential)] private struct RC { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] private struct MI { public int size; public RC mon, work; public uint flags; }
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr m, ref MI mi);

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        FitAndCenter();
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(FitAndCenter, DispatcherPriority.Loaded);
    }

    private void FitAndCenter()
    {
        if (WindowState != WindowState.Normal) return;
        var hwnd = new WindowInteropHelper(this).Handle;
        var mi = new MI { size = Marshal.SizeOf<MI>() };
        if (!GetMonitorInfo(MonitorFromWindow(hwnd, 2), ref mi)) return;
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        double workW = (mi.work.R - mi.work.L) / scale, workH = (mi.work.B - mi.work.T) / scale;
        Width = Math.Min(1120, workW - 40); Height = Math.Min(820, workH - 40);
        Left = mi.work.L / scale + (workW - Width) / 2;
        Top = mi.work.T / scale + (workH - Height) / 2;
    }
}
