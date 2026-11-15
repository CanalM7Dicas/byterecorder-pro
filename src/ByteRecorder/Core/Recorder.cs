using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using ByteRecorder.Audio;
using ByteRecorder.Capture;
using ByteRecorder.Encode;
using ByteRecorder.Fx;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace ByteRecorder.Core;

/// <summary>Orquestra captura → compositor GPU (zoom, destaque, riscos) → encoder, com relógio de frame constante para evitar travadas e cortes.</summary>
public sealed class Recorder : IDisposable
{
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
    [StructLayout(LayoutKind.Sequential)] private struct CURSORINFO { public int cbSize, flags; public IntPtr hCursor; public POINT pt; }
    [DllImport("user32.dll")] private static extern bool GetCursorInfo(ref CURSORINFO ci);
    [StructLayout(LayoutKind.Sequential)] private struct RC { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] private struct MINFO { public int size; public RC mon, work; public uint flags; }
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RC r);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr h, int idx);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr m, ref MINFO mi);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, System.Text.StringBuilder sb, int max);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);

    /// <summary>Um jogo (ou qualquer app em tela cheia sem borda) está em foco?</summary>
    private static bool ForegroundIsFullscreen()
    {
        var h = GetForegroundWindow();
        if (h == IntPtr.Zero) return false;
        GetWindowThreadProcessId(h, out var pid);
        if (pid == (uint)Environment.ProcessId) return false;
        if ((GetWindowLong(h, -16) & 0xC00000) == 0xC00000) return false;       // tem barra de título = janela normal
        var sb = new System.Text.StringBuilder(64); GetClassName(h, sb, 64);
        var cls = sb.ToString();
        if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "XamlExplorerHostIslandWindow") return false;
        if (!GetWindowRect(h, out var r)) return false;
        var mi = new MINFO { size = Marshal.SizeOf<MINFO>() };
        if (!GetMonitorInfo(MonitorFromWindow(h, 2), ref mi)) return false;
        return r.L <= mi.mon.L && r.T <= mi.mon.T && r.R >= mi.mon.R && r.B >= mi.mon.B;
    }

    private readonly RecorderSettings _s;
    private ScreenCapture? _cap;
    private MfEncoder? _enc;
    private AudioMixer? _audio;
    private Compositor? _comp;
    private InputHooks? _hooks;
    private Thread? _videoThread, _audioThread;
    private volatile bool _running;
    private readonly Stopwatch _clock = new();
    public string? OutputPath { get; private set; }
    public bool UsingHardware => _enc?.UsingHardware ?? false;
    public bool Tuned => _enc?.Tuned ?? false;
    public TimeSpan Elapsed => TimeSpan.FromSeconds(MediaTicks() / (double)Stopwatch.Frequency);
    public bool IsPaused => _paused;
    private volatile bool _paused; private long _pausedTicks, _pauseStart;
    private long MediaTicks() => (_paused ? _pauseStart : _clock.ElapsedTicks) - _pausedTicks;
    public void Pause() { if (!_running || _paused) return; _pauseStart = _clock.ElapsedTicks; _paused = true; }
    public void Resume() { if (!_paused) return; _audio?.Flush(); _pausedTicks += _clock.ElapsedTicks - _pauseStart; _paused = false; }
    public long DroppedFrames { get; private set; }
    public long FramesWritten { get; private set; }
    public AudioMixer? Audio => _audio;
    public Exception? Error { get; private set; }
    public string CapInfo => $"arrived={_cap?.Arrived} copied={_cap?.Copied} {_cap?.Info}";
    public bool ZoomOn => _comp?.ZoomOn ?? false;
    public bool DrawMode => _comp?.DrawMode ?? false;
    public bool GameMode => _comp?.GameMode ?? false;
    public bool SourceClosed => _cap?.Closed ?? false;
    public string SourceSize => _cap == null ? "" : $"{_cap.Width}x{_cap.Height}";
    public int OutWidth { get; private set; }
    public int OutHeight { get; private set; }
    /// <summary>Também permite acionar os efeitos sem teclado (modo --test).</summary>
    public void ToggleZoom() => _comp?.ToggleZoom();
    public void ToggleDraw() { _comp?.ToggleDraw(); if (_hooks != null) _hooks.DrawModeActive = _comp?.DrawMode ?? false; }

    private readonly IntPtr _windowHandle;
    public Recorder(RecorderSettings s, IntPtr windowHandle = default) { _s = s; _windowHandle = windowHandle; }

    public void Start()
    {
        bool cursorOnCapture;
        if (_s.Mode == 1 && _windowHandle != IntPtr.Zero)
        {
            _cap = ScreenCapture.ForWindow(_windowHandle, _s.CaptureCursor && !_s.Fx.CursorGlow);
        }
        else
        {
            var mons = Monitors.List();
            var mon = mons[Math.Clamp(_s.MonitorIndex, 0, mons.Count - 1)];
            // com o cursor customizado (sombra azul) desligamos o cursor original da captura para não duplicar
            _cap = ScreenCapture.ForMonitor(mon, _s.CaptureCursor && !_s.Fx.CursorGlow);
        }
        cursorOnCapture = _s.CaptureCursor && !_s.Fx.CursorGlow;
        int w = _cap.Width, h = _cap.Height;
        if (_s.OutputHeight > 0 && _s.OutputHeight < h) { w = (int)Math.Round((double)w * _s.OutputHeight / h); h = _s.OutputHeight; }
        w &= ~1; h &= ~1; OutWidth = w; OutHeight = h;

        Directory.CreateDirectory(_s.OutputFolder);
        OutputPath = Path.Combine(_s.OutputFolder, $"ByteRecorder_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.mp4");

        _comp = new Compositor(_cap.Device, _cap.Context, _cap.Width, _cap.Height, w, h, _s.Fx, _s.Fit);
        _audio = new AudioMixer(_s.DesktopAudio, _s.MicDeviceId, _s.DesktopMuted ? -100 : _s.DesktopGainDb, _s.MicMuted ? -100 : _s.MicGainDb);
        _enc = new MfEncoder(OutputPath, _cap.Device, w, h, _s.Fps, _s.BitrateKbps, _audio.HasAudio);

        _hooks = new InputHooks { ZoomBinding = _s.ZoomBinding, DrawBinding = _s.DrawBinding, BlockDrawKey = _s.BlockDrawKey };
        _hooks.ZoomToggle += () => _comp?.ToggleZoom();
        _hooks.DrawToggle += () => ToggleDraw();
        _hooks.Enabled = true;
        _hooks.Start();

        Win32Tuning.Apply();
        _cap.Start();
        _audio.Start();
        _running = true;
        _clock.Start();
        _videoThread = new Thread(() => Guard(() => VideoLoop(w, h, cursorOnCapture))) { Name = "video", Priority = ThreadPriority.AboveNormal, IsBackground = true };
        _audioThread = new Thread(() => Guard(AudioLoop)) { Name = "audio", Priority = ThreadPriority.Highest, IsBackground = true };
        _videoThread.Start();
        if (_audio.HasAudio) _audioThread.Start();
    }

    private void Guard(Action a) { try { a(); } catch (Exception e) { Error = e; _running = false; } }

    // Fila que separa renderizar (rápido, na GPU) de gravar no disco (pode travar num pico do SSD).
    // O disco pode atrasar até ~poolSize frames sem que a gravação perca nenhum.
    private BlockingCollection<(int Slot, long Ts)>? _jobs;
    private ConcurrentQueue<int>? _free;
    private Thread? _encodeThread;

    private void EncodeLoop(ID3D11Texture2D[] pool, long frameHns)
    {
        var mm = Win32Tuning.EnterMultimediaMode("Playback");
        try
        {
            foreach (var (slot, ts) in _jobs!.GetConsumingEnumerable())
            {
                _enc!.WriteVideo(pool[slot], ts, frameHns);
                FramesWritten++;
                _free!.Enqueue(slot);
            }
        }
        finally { Win32Tuning.LeaveMultimediaMode(mm); }
    }

    private void VideoLoop(int w, int h, bool cursorOnCapture)
    {
        var mm = Win32Tuning.EnterMultimediaMode("Playback");
        // ~128 MB de VRAM para o buffer (entre 6 e 16 frames), conforme a resolução
        int poolSize = Math.Clamp((int)(128L * 1024 * 1024 / ((long)w * h * 4)), 6, 16);
        var pool = new ID3D11Texture2D[poolSize];
        var desc = new Texture2DDescription
        {
            Width = (uint)w, Height = (uint)h, Format = Format.B8G8R8A8_UNorm, MipLevels = 1, ArraySize = 1,
            SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default,
            BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget
        };
        for (int i = 0; i < poolSize; i++) pool[i] = _cap!.Device.CreateTexture2D(desc);

        long frameHns = 10_000_000L / _s.Fps;
        long frameIndex = 0;
        long lastTicks = MediaTicks(), lastGameCheck = 0;
        _free = new ConcurrentQueue<int>(Enumerable.Range(0, poolSize));
        _jobs = new BlockingCollection<(int, long)>(poolSize);
        _encodeThread = new Thread(() => Guard(() => EncodeLoop(pool, frameHns))) { Name = "encode", Priority = ThreadPriority.AboveNormal, IsBackground = true };
        _encodeThread.Start();
        while (_running)
        {
            if (_paused) { Thread.Sleep(5); continue; }
            // espera até o instante exato do próximo frame (relógio constante)
            long target = frameIndex * frameHns;
            long now = MediaTicks() * 10_000_000L / Stopwatch.Frequency;
            if (now < target)
            {
                var waitMs = (target - now) / 10_000.0;
                if (waitMs > 2) Thread.Sleep((int)(waitMs - 1));
                else Thread.SpinWait(50);
                continue;
            }
            // se ficamos muito atrás, pula índices (mantém sincronia com o áudio) em vez de acumular atraso
            long behind = (now - target) / frameHns;
            if (behind > 3) { DroppedFrames += behind; frameIndex += behind; target = frameIndex * frameHns; }

            // a fonte pode ter mudado de tamanho (janela redimensionada, jogo mudou a resolução): acompanha
            if (_cap!.Width != _comp!.SrcW || _cap.Height != _comp.SrcH) _comp.Resize(_cap.Width, _cap.Height);
            // modo jogo: confere ~4x por segundo
            if (_s.AutoGameMode && Stopwatch.GetTimestamp() - lastGameCheck > Stopwatch.Frequency / 4)
            {
                lastGameCheck = Stopwatch.GetTimestamp();
                bool g = ForegroundIsFullscreen();
                if (g != _comp.GameMode)
                {
                    _comp.GameMode = g;
                    if (_hooks != null) { _hooks.Enabled = !g; if (g) _hooks.DrawModeActive = false; }
                    // em jogo, deixa o cursor do sistema (se o jogo mostrar) ir no vídeo; fora dele só a sombra azul
                    _cap.SetCursorCapture(g ? _s.CaptureCursor : cursorOnCapture);
                }
            }
            if (_cap.CopyLatestTo(_comp.SourceTexture, _comp.SrcW, _comp.SrcH))
            {
                // sem buffer livre = o disco/encoder está muito atrasado: pula este frame em vez de travar tudo
                if (!_free.TryDequeue(out var slot)) { DroppedFrames++; frameIndex++; continue; }
                long ticks = MediaTicks();
                double dt = (ticks - lastTicks) / (double)Stopwatch.Frequency;
                lastTicks = ticks;

                GetCursorPos(out var p);
                bool onScreen = false; Vector2 mouse = default;
                if (_cap.GetScreenRect(out int rl, out int rt, out int rw, out int rh))
                {
                    float mx = p.X - rl, my = p.Y - rt;
                    onScreen = mx >= 0 && my >= 0 && mx < rw && my < rh;
                    // a fonte pode ter outra escala do que a área na tela; usa a proporção
                    mouse = new Vector2(mx * _cap.Width / (float)rw, my * _cap.Height / (float)rh);
                }
                var ci = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
                bool showing = !GetCursorInfo(ref ci) || (ci.flags & 1) != 0;   // jogo que esconde o cursor = sem sombra
                double sinceClick = _hooks!.LeftClickTicks == 0 ? -1 : (Stopwatch.GetTimestamp() - _hooks.LeftClickTicks) / (double)Stopwatch.Frequency;

                _comp.Render(pool[slot], dt, mouse, onScreen, _hooks.LeftHeld, sinceClick, showing);
                _jobs.Add((slot, target));
            }
            frameIndex++;
        }
        // termina de gravar o que já estava na fila antes de liberar as texturas
        _jobs.CompleteAdding();
        _encodeThread.Join(8000);
        foreach (var t in pool) t.Dispose();
        Win32Tuning.LeaveMultimediaMode(mm);
    }

    private void AudioLoop()
    {
        var mm = Win32Tuning.EnterMultimediaMode("Pro Audio");
        try { AudioLoopCore(); } finally { Win32Tuning.LeaveMultimediaMode(mm); }
    }

    private void AudioLoopCore()
    {
        var chunk = new byte[AudioMixer.ChunkFrames * 4];
        long chunkHns = 10_000_000L * AudioMixer.ChunkFrames / MfEncoder.SampleRate;
        long n = 0;
        while (_running)
        {
            if (_paused) { Thread.Sleep(5); continue; }
            long due = n * chunkHns;
            long now = MediaTicks() * 10_000_000L / Stopwatch.Frequency;
            if (now < due) { Thread.Sleep(1); continue; }
            _audio!.ReadChunk(chunk);
            _enc!.WriteAudio(chunk, chunk.Length, due, chunkHns);
            n++;
        }
    }

    public string? Stop()
    {
        _running = false;
        if (_hooks != null) { _hooks.Enabled = false; _hooks.DrawModeActive = false; }
        _videoThread?.Join(12000); _audioThread?.Join(2000);
        _clock.Stop();
        _audio?.Stop();
        try { _enc?.Finish(); } catch (Exception e) { Error ??= e; }
        Win32Tuning.Restore();
        return OutputPath;
    }

    public void Dispose()
    {
        _running = false;
        _hooks?.Dispose();
        _audio?.Dispose(); _comp?.Dispose(); _cap?.Dispose(); _enc?.Dispose();
    }
}
