using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using ByteRecorder.Capture;
using ByteRecorder.Core;
using NAudio.CoreAudioApi;

namespace ByteRecorder;

public partial class MainWindow : Window
{
    private readonly RecorderSettings _s = new();
    private Recorder? _rec;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly List<(string? Id, string Name)> _mics = new();

    public MainWindow()
    {
        InitializeComponent();
        foreach (var m in Monitors.List()) MonitorBox.Items.Add(m);
        MonitorBox.SelectedIndex = 0;
        foreach (var f in new[] { 24, 30, 60, 120 }) FpsBox.Items.Add(f);
        FpsBox.SelectedItem = 60;

        _mics.Add((null, "Sem microfone"));
        _mics.Add(("default", "Microfone padrão do Windows"));
        try
        {
            using var en = new MMDeviceEnumerator();
            foreach (var d in en.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
                _mics.Add((d.ID, d.FriendlyName));
        }
        catch { }
        foreach (var m in _mics) MicBox.Items.Add(m.Name);
        MicBox.SelectedIndex = 1;

        foreach (var sc in new[] { (1.0, "Nativa (100%)"), (0.75, "75%"), (0.5, "50% (PC fraco)") }) ScaleBox.Items.Add(sc.Item2);
        ScaleBox.SelectedIndex = 0;
        ZoomSlider.ValueChanged += (_, _) => ZoomLevelLabel.Text = $"Nível: {ZoomSlider.Value:0.0#}x";
        UpdateKeyTexts();
        _appHooks = new InputHooks { Enabled = true };
        RebuildHotkeys();
        _appHooks.Start();

        FolderBox.Text = _s.OutputFolder;
        DeskSlider.ValueChanged += (_, _) => { DeskLabel.Text = $"Áudio do PC: {DeskSlider.Value:0} dB"; _rec?.Audio?.SetDesktopGainDb(DeskSlider.Value); };
        MicSlider.ValueChanged += (_, _) => { MicLabel.Text = $"Microfone: {MicSlider.Value:0} dB"; _rec?.Audio?.SetMicGainDb(MicSlider.Value); };
        _timer.Tick += (_, _) => Tick();
        Closing += (_, _) => { try { _rec?.Stop(); _rec?.Dispose(); _appHooks?.Dispose(); _capHooks?.Dispose(); } catch { } };
    }

    // ---------- remapeamento de teclas ----------
    private InputHooks? _capHooks, _appHooks;

    /// <summary>Atalhos globais de iniciar/pausar/finalizar (funcionam com a janela em segundo plano).</summary>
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

    private void TogglePause()
    {
        if (_rec == null) return;
        if (_rec.IsPaused) { _rec.Resume(); PauseButton.Content = "Pausar"; }
        else { _rec.Pause(); PauseButton.Content = "Continuar"; }
    }

    private void Pause_Click(object sender, RoutedEventArgs e) => TogglePause();
    private void StartKey_Click(object sender, RoutedEventArgs e) => CaptureKey(StartKeyButton, b => _s.StartBinding = b);
    private void PauseKey_Click(object sender, RoutedEventArgs e) => CaptureKey(PauseKeyButton, b => _s.PauseBinding = b);
    private void StopKey_Click(object sender, RoutedEventArgs e) => CaptureKey(StopKeyButton, b => _s.StopBinding = b);

    private void UpdateKeyTexts()
    {
        StartKeyText.Text = "Iniciar: " + _s.StartBinding;
        PauseKeyText.Text = "Pausar / continuar: " + _s.PauseBinding;
        StopKeyText.Text = "Finalizar: " + _s.StopBinding;
        ZoomKeyText.Text = "Tecla do zoom: " + _s.ZoomBinding;
        DrawKeyText.Text = "Tecla do marcador: " + _s.DrawBinding;
    }

    private void ZoomKey_Click(object sender, RoutedEventArgs e) => CaptureKey(ZoomKeyButton, b => _s.ZoomBinding = b);
    private void DrawKey_Click(object sender, RoutedEventArgs e) => CaptureKey(DrawKeyButton, b => _s.DrawBinding = b);

    /// <summary>Escuta as próximas teclas (globais) até todas serem soltas; Esc sozinho cancela.</summary>
    private void CaptureKey(System.Windows.Controls.Button btn, Action<Binding> apply)
    {
        if (_capHooks != null || _rec != null) return;
        btn.Content = "Pressione…";
        if (_appHooks != null) _appHooks.Enabled = false; // não dispara F9/F10/F11 enquanto se escolhe a tecla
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
                    UpdateKeyTexts();
                    RebuildHotkeys();
                    if (_appHooks != null) _appHooks.Enabled = true;
                }
            }
        });
        _capHooks.Start();
    }

    private void ChooseFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { InitialDirectory = _s.OutputFolder };
        if (dlg.ShowDialog() == true) { _s.OutputFolder = dlg.FolderName; FolderBox.Text = dlg.FolderName; }
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(_s.OutputFolder);
        Process.Start("explorer.exe", _s.OutputFolder);
    }

    private void Rec_Click(object sender, RoutedEventArgs e)
    {
        if (_rec == null) StartRecording(); else StopRecording();
    }

    private void StartRecording()
    {
        if (!int.TryParse(BitrateBox.Text, out var kbps) || kbps < 500) { StatusText.Text = "Bitrate inválido (mínimo 500 kbps)."; return; }
        _s.MonitorIndex = MonitorBox.SelectedIndex;
        _s.Fps = (int)FpsBox.SelectedItem;
        _s.BitrateKbps = kbps;
        _s.CaptureCursor = CursorCheck.IsChecked == true;
        _s.MicDeviceId = _mics[MicBox.SelectedIndex].Id;
        _s.DesktopGainDb = DeskSlider.Value;
        _s.MicGainDb = MicSlider.Value;
        _s.Scale = ScaleBox.SelectedIndex switch { 1 => 0.75, 2 => 0.5, _ => 1.0 };
        _s.Fx.CursorGlow = GlowCheck.IsChecked == true;
        _s.Fx.ClickRing = RingCheck.IsChecked == true;
        _s.Fx.Zoom = ZoomCheck.IsChecked == true;
        _s.Fx.ZoomLevel = ZoomSlider.Value;
        _s.Fx.Draw = DrawCheck.IsChecked == true;
        _s.BlockDrawKey = BlockCheck.IsChecked == true;
        try
        {
            _rec = new Recorder(_s);
            _rec.Start();
        }
        catch (Exception ex)
        {
            _rec?.Dispose(); _rec = null;
            StatusText.Text = "Erro ao iniciar: " + ex.Message;
            return;
        }
        PauseButton.Content = "Pausar"; PauseButton.Visibility = Visibility.Visible;
        if (MinimizeCheck.IsChecked == true) WindowState = WindowState.Minimized;
        RecButton.Content = "Parar gravação";
        RecButton.Background = System.Windows.Media.Brushes.IndianRed;
        MonitorBox.IsEnabled = FpsBox.IsEnabled = BitrateBox.IsEnabled = MicBox.IsEnabled = CursorCheck.IsEnabled = false;
        _timer.Start();
    }

    private void StopRecording()
    {
        _timer.Stop();
        var r = _rec!; _rec = null;
        var path = r.Stop();
        var err = r.Error; var dropped = r.DroppedFrames; var hw = r.UsingHardware;
        r.Dispose();
        PauseButton.Visibility = Visibility.Collapsed;
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        RecButton.Content = "Iniciar gravação";
        RecButton.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x4C, 0x8D, 0xFF));
        MonitorBox.IsEnabled = FpsBox.IsEnabled = BitrateBox.IsEnabled = MicBox.IsEnabled = CursorCheck.IsEnabled = true;
        DeskMeter.Value = MicMeter.Value = 0;
        StatusText.Text = err != null ? "Erro durante a gravação: " + err.Message
            : $"Salvo: {Path.GetFileName(path)}  ({(hw ? "GPU" : "CPU")}, {dropped} frames pulados)";
    }

    private void Tick()
    {
        if (_rec == null) return;
        if (_rec.Error != null) { StopRecording(); return; }
        var t = _rec.Elapsed;
        StatusText.Text = $"{(_rec.IsPaused ? "⏸ Pausado" : "● Gravando")} {t:hh\\:mm\\:ss}   ({(_rec.UsingHardware ? "GPU" : "CPU")}, {_rec.DroppedFrames} pulados)"
            + (_rec.ZoomOn ? "  🔍" : "") + (_rec.DrawMode ? "  ✏" : "");
        if (_rec.Audio != null) { DeskMeter.Value = _rec.Audio.PeakDesktop; MicMeter.Value = _rec.Audio.PeakMic; }
    }
}
