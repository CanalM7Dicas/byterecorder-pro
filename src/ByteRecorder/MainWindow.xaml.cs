using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ByteRecorder.Capture;
using ByteRecorder.Core;
using NAudio.CoreAudioApi;

namespace ByteRecorder;

public partial class MainWindow : Window
{
    private readonly RecorderSettings _s = SettingsStore.Load();
    private Recorder? _rec;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private readonly List<(string? Id, string Name)> _mics = new();
    private List<MonitorInfo> _monitors = new();
    private List<WindowInfo> _windows = new();
    private ToolOverlay? _overlay;
    private static readonly int[] Heights = { 0, 1440, 1080, 720, 480 };
    private InputHooks? _capHooks, _appHooks;
    private bool _loading = true;
    private float _meterMic, _meterDesk;

    public MainWindow()
    {
        InitializeComponent();
        _monitors = Monitors.List();
        foreach (var m in _monitors) MonitorBox.Items.Add(m);
        foreach (var f in new[] { 24, 30, 60, 120 }) FpsBox.Items.Add(f + " fps");
        foreach (var sc in new[] { "Nativa da tela", "1440p (2K)", "1080p (Full HD)", "720p (HD)", "480p (PC fraco)" }) ScaleBox.Items.Add(sc);
        foreach (var f in new[] { "Esticar para preencher (recomendado)", "Manter proporção (barras pretas)", "Cortar as bordas" }) FitBox.Items.Add(f);

        _mics.Add((null, "Sem microfone"));
        _mics.Add(("default", "Microfone padrão"));
        try
        {
            using var en = new MMDeviceEnumerator();
            foreach (var d in en.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active)) _mics.Add((d.ID, d.FriendlyName));
        }
        catch { }
        foreach (var m in _mics) MicBox.Items.Add(m.Name);

        RefreshWindows();
        ApplySettingsToUi();
        _loading = false;
        UpdateModeUi();

        DeskSlider.ValueChanged += (_, _) => { DeskLabel.Text = $"{DeskSlider.Value:0} dB"; ApplyLiveGain(); };
        MicSlider.ValueChanged += (_, _) => { MicLabel.Text = $"{MicSlider.Value:0} dB"; ApplyLiveGain(); };
        ZoomSlider.ValueChanged += (_, _) => ZoomLevelLabel.Text = $"Nível {ZoomSlider.Value:0.0#}x";
        DeskLabel.Text = $"{DeskSlider.Value:0} dB"; MicLabel.Text = $"{MicSlider.Value:0} dB";
        ZoomLevelLabel.Text = $"Nível {ZoomSlider.Value:0.0#}x";

        _timer.Tick += (_, _) => Tick();
        UpdateSummary();
        foreach (var cb in new System.Windows.Controls.Primitives.Selector[] { MonitorBox, FpsBox, ScaleBox, FitBox, MicBox, WindowBox })
            cb.SelectionChanged += (_, _) => UpdateSummary();
        WindowBox.DropDownOpened += (_, _) => RefreshWindows();
        BitrateBox.TextChanged += (_, _) => UpdateSummary();
        foreach (var ck in new[] { GlowCheck, RingCheck, ZoomCheck, DrawCheck, GameCheck }) ck.Click += (_, _) => UpdateSummary();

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
            try { _overlay?.Close(); _rec?.Stop(); _rec?.Dispose(); _appHooks?.Dispose(); _capHooks?.Dispose(); } catch { }
        };
    }

    // ---------- configurações <-> interface ----------
    private void ApplySettingsToUi()
    {
        MonitorBox.SelectedIndex = Math.Clamp(_s.MonitorIndex, 0, _monitors.Count - 1);
        var fi = Array.IndexOf(new[] { 24, 30, 60, 120 }, _s.Fps); FpsBox.SelectedIndex = fi < 0 ? 2 : fi;
        var hi = Array.IndexOf(Heights, _s.OutputHeight); ScaleBox.SelectedIndex = hi < 0 ? 0 : hi;
        FitBox.SelectedIndex = (int)_s.Fit;
        (_s.Mode == 1 ? ModeWindow : ModeScreen).IsChecked = true;
        GameCheck.IsChecked = _s.AutoGameMode; BadgeCheck.IsChecked = _s.ShowToolBadge;
        if (_s.WindowTitle != null) { var wi = _windows.FindIndex(w => w.Title == _s.WindowTitle); if (wi >= 0) WindowBox.SelectedIndex = wi; }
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
        _s.OutputHeight = Heights[Math.Max(0, ScaleBox.SelectedIndex)];
        _s.Fit = (FitMode)Math.Max(0, FitBox.SelectedIndex);
        _s.Mode = ModeWindow.IsChecked == true ? 1 : 0;
        _s.AutoGameMode = GameCheck.IsChecked == true; _s.ShowToolBadge = BadgeCheck.IsChecked == true;
        if (WindowBox.SelectedItem is WindowInfo wsel) _s.WindowTitle = wsel.Title;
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

    // ---------- modo (tela / janela) e resumo ----------
    private void Mode_Changed(object s, RoutedEventArgs e)
    {
        if (MonitorPanel == null || WindowPanel == null || _loading) return;
        UpdateModeUi(); UpdateSummary();
    }

    private void UpdateModeUi()
    {
        bool win = ModeWindow.IsChecked == true;
        MonitorPanel.Visibility = win ? Visibility.Collapsed : Visibility.Visible;
        WindowPanel.Visibility = win ? Visibility.Visible : Visibility.Collapsed;
        if (win) RefreshWindows();
    }

    private void RefreshWindows_Click(object s, RoutedEventArgs e) => RefreshWindows();

    private void RefreshWindows()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var prev = (WindowBox.SelectedItem as WindowInfo);
        _windows = WindowList.List(hwnd);
        WindowBox.Items.Clear();
        foreach (var w in _windows) WindowBox.Items.Add(w);
        int i = prev == null ? -1 : _windows.FindIndex(w => w.Handle == prev.Handle);
        if (i < 0 && prev != null) i = _windows.FindIndex(w => w.Title == prev.Title);
        if (i >= 0) WindowBox.SelectedIndex = i;
    }

    private void UpdateSummary()
    {
        if (_loading || SumSource == null || _rec != null) return;
        bool win = ModeWindow.IsChecked == true;
        string src; int sw = 0, sh = 0;
        if (win)
        {
            if (WindowBox.SelectedItem is WindowInfo w) src = "Janela: " + w.Title; else src = "Nenhuma janela escolhida";
        }
        else
        {
            var mon = _monitors[Math.Clamp(MonitorBox.SelectedIndex, 0, _monitors.Count - 1)];
            src = mon.ToString(); sw = mon.Width; sh = mon.Height;
        }
        SumSource.Text = src;
        int oh = Heights[Math.Max(0, ScaleBox.SelectedIndex)];
        string res = "resolução nativa";
        if (sh > 0) { int h2 = oh > 0 && oh < sh ? oh : sh; int w2 = (int)Math.Round((double)sw * h2 / sh) & ~1; res = $"{w2}x{h2 & ~1}"; }
        else if (oh > 0) res = oh + "p";
        SumOutput.Text = $"Saída: {res}  ·  {new[] { 24, 30, 60, 120 }[Math.Max(0, FpsBox.SelectedIndex)]} fps  ·  {BitrateBox.Text} kbps";
        SumAudio.Text = "Áudio: sistema" + (MicBox.SelectedIndex > 0 ? " + microfone" : "");
        var tools = new List<string>();
        if (GlowCheck.IsChecked == true) tools.Add("sombra do mouse");
        if (RingCheck.IsChecked == true) tools.Add("anel de clique");
        if (ZoomCheck.IsChecked == true) tools.Add("zoom");
        if (DrawCheck.IsChecked == true) tools.Add("marcador");
        SumTools.Text = "Ferramentas: " + (tools.Count == 0 ? "nenhuma" : string.Join(", ", tools)) + (GameCheck.IsChecked == true ? "  ·  desligam sozinhas em jogos" : "");
        SumKeys.Text = $"{_s.StartBinding} inicia  ·  {_s.PauseBinding} pausa  ·  {_s.StopBinding} finaliza";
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
        IntPtr hwnd = IntPtr.Zero;
        if (_s.Mode == 1)
        {
            if (WindowBox.SelectedItem is not WindowInfo wi) { StatusText.Text = "Escolha uma janela para gravar (ou use Tela inteira)."; return; }
            hwnd = wi.Handle;
        }
        try { _rec = new Recorder(_s, hwnd); _rec.Start(); }
        catch (Exception ex)
        {
            try { _rec?.Dispose(); } catch { }
            _rec = null; StatusText.Text = "Erro ao iniciar: " + ex.Message; return;
        }
        SetRecordingUi(true);
        if (_s.ShowToolBadge)
        {
            var om = _s.Mode == 1 ? _monitors[0] : _monitors[Math.Clamp(_s.MonitorIndex, 0, _monitors.Count - 1)];
            _overlay = new ToolOverlay(om.Left, om.Top, om.Width);
        }
        if (_s.MinimizeOnRecord) WindowState = WindowState.Minimized;
        _timer.Start();
    }

    private void StopRecording()
    {
        _timer.Stop();
        try { _overlay?.Close(); } catch { } _overlay = null;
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
        UpdateSummary();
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
        WindowBox.IsEnabled = FitBox.IsEnabled = ModeScreen.IsEnabled = ModeWindow.IsEnabled = !rec;
        SummaryPanel.Visibility = rec ? Visibility.Collapsed : Visibility.Visible;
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
        if (_rec.SourceClosed) { StopRecording(); StatusText.Text = "A janela gravada foi fechada. " + StatusText.Text; return; }
        _overlay?.SetState(_rec.ZoomOn && !_rec.GameMode, _rec.DrawMode && !_rec.GameMode);
        var t = _rec.Elapsed;
        TimerText.Text = $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}";
        RecState.Text = _rec.IsPaused ? "Pausado" : "Gravando";
        RecDot.Opacity = _rec.IsPaused ? 0.35 : (t.Milliseconds < 500 ? 1 : 0.45);
        RecBadges.Text = string.Join("   ", new[] { _rec.GameMode ? "Modo jogo: ferramentas desligadas" : null, _rec.ZoomOn ? "Zoom ligado" : null, _rec.DrawMode ? "Marcador ligado" : null }.Where(x => x != null));
        RecEngine.Text = $"{(_rec.UsingHardware ? "Encoder da placa de vídeo (GPU)" : "Encoder por software (CPU)")}  ·  {_rec.DroppedFrames} frames pulados  ·  {_rec.OutWidth}x{_rec.OutHeight}";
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
