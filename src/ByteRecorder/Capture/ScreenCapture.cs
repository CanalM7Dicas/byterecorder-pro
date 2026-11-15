using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;

namespace ByteRecorder.Capture;

/// <summary>Captura um monitor ou uma janela via Windows Graphics Capture (GPU) e mantém a última textura.</summary>
public sealed class ScreenCapture : IDisposable
{
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int L, T, R, B; }
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr h, int attr, out RECT r, int size);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr h);

    public ID3D11Device Device { get; }
    public ID3D11DeviceContext Context { get; }
    /// <summary>Tamanho atual da fonte (pode mudar se a janela ou a resolução do monitor mudar).</summary>
    public int Width { get; private set; }
    public int Height { get; private set; }
    public int Arrived, Copied; public string Info = "";
    public MonitorInfo? Monitor { get; }
    public IntPtr WindowHandle { get; }
    public bool Closed { get; private set; }

    private readonly GraphicsCaptureItem _item;
    private readonly IDirect3DDevice _winrtDevice;
    private readonly Direct3D11CaptureFramePool _pool;
    private readonly GraphicsCaptureSession _session;
    private readonly object _lock = new();
    private ID3D11Texture2D _latest;
    private bool _hasFrame;
    private int _poolW, _poolH;
    private readonly int _monLeft, _monTop, _monW, _monH;

    private ScreenCapture(GraphicsCaptureItem item, bool captureCursor, MonitorInfo? mon, IntPtr hwnd)
    {
        Monitor = mon; WindowHandle = hwnd;
        if (mon != null) { _monLeft = mon.Left; _monTop = mon.Top; _monW = mon.Width; _monH = mon.Height; }
        var hr = D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport,
            new[] { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0 }, out var dev, out _, out var ctx);
        if (hr.Failure) throw new InvalidOperationException("Falha ao criar dispositivo D3D11: " + hr);
        Device = dev!; Context = ctx!;
        using (var mt = Device.QueryInterface<ID3D11Multithread>()) mt.SetMultithreadProtected(true);

        _item = item;
        _item.Closed += (_, _) => Closed = true;
        Width = _poolW = Math.Max(2, (int)_item.Size.Width); Height = _poolH = Math.Max(2, (int)_item.Size.Height);
        _winrtDevice = Interop.CreateWinRTDevice(Device);
        _pool = Direct3D11CaptureFramePool.CreateFreeThreaded(_winrtDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, 3, new SizeInt32 { Width = Width, Height = Height });
        _pool.FrameArrived += OnFrame;
        _session = _pool.CreateCaptureSession(_item);
        try { _session.IsCursorCaptureEnabled = captureCursor; } catch { }
        _latest = NewTexture(Width, Height);
    }

    public static ScreenCapture ForMonitor(MonitorInfo monitor, bool captureCursor) =>
        new(Interop.CreateItemForMonitor(monitor.Handle), captureCursor, monitor, IntPtr.Zero);

    public static ScreenCapture ForWindow(IntPtr hwnd, bool captureCursor) =>
        new(Interop.CreateItemForWindow(hwnd), captureCursor, null, hwnd);

    private ID3D11Texture2D NewTexture(int w, int h) => Device.CreateTexture2D(new Texture2DDescription
    {
        Width = (uint)w, Height = (uint)h, Format = Format.B8G8R8A8_UNorm, MipLevels = 1, ArraySize = 1,
        SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default,
        BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget
    });

    /// <summary>Liga/desliga o cursor do sistema dentro da captura (pode mudar durante a gravação).</summary>
    public void SetCursorCapture(bool on) { try { _session.IsCursorCaptureEnabled = on; } catch { } }

    /// <summary>Retângulo da fonte em coordenadas de tela (pixels físicos): usado para mapear o mouse.</summary>
    public bool GetScreenRect(out int left, out int top, out int w, out int h)
    {
        if (Monitor != null) { left = _monLeft; top = _monTop; w = _monW; h = _monH; return true; }
        left = top = w = h = 0;
        if (!IsWindow(WindowHandle)) return false;
        RECT r;
        if (DwmGetWindowAttribute(WindowHandle, 9, out r, Marshal.SizeOf<RECT>()) != 0 && !GetWindowRect(WindowHandle, out r)) return false;
        left = r.L; top = r.T; w = r.R - r.L; h = r.B - r.T;
        return w > 0 && h > 0;
    }

    public void Start() => _session.StartCapture();

    private void OnFrame(Direct3D11CaptureFramePool sender, object args)
    {
        Arrived++;
        using var frame = sender.TryGetNextFrame();
        if (frame == null) return;
        var cs = frame.ContentSize;
        ID3D11Texture2D tex;
        try { tex = Interop.GetTexture(frame.Surface); } catch (Exception ex) { Info = ex.ToString(); return; }
        using (tex)
        {
            var d = tex.Description;
            lock (_lock)
            {
                Info = $"{d.Width}x{d.Height}";
                if (d.Width != _latest.Description.Width || d.Height != _latest.Description.Height)
                {
                    _latest.Dispose(); _latest = NewTexture((int)d.Width, (int)d.Height);
                    Width = (int)d.Width; Height = (int)d.Height;
                }
                Context.CopyResource(_latest, tex); Copied++;
                _hasFrame = true;
            }
        }
        // a janela/monitor mudou de tamanho: ajusta a fila de quadros para os próximos
        int cw = Math.Max(2, cs.Width), ch = Math.Max(2, cs.Height);
        if (cw != _poolW || ch != _poolH)
        {
            _poolW = cw; _poolH = ch;
            try { sender.Recreate(_winrtDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, 3, new SizeInt32 { Width = cw, Height = ch }); } catch { }
        }
    }

    /// <summary>Copia o último frame para o destino (mesmo tamanho). Retorna false se não há frame ou o tamanho não bate.</summary>
    public bool CopyLatestTo(ID3D11Texture2D dest, int w, int h)
    {
        lock (_lock)
        {
            if (!_hasFrame || Width != w || Height != h) return false;
            Context.CopyResource(dest, _latest);
            return true;
        }
    }

    public void Dispose()
    {
        try { _session.Dispose(); } catch { }
        try { _pool.FrameArrived -= OnFrame; _pool.Dispose(); } catch { }
        _latest.Dispose(); Context.Dispose(); Device.Dispose();
    }
}
