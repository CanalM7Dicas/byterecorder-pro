using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;

namespace ByteRecorder.Capture;

/// <summary>Captura um monitor via Windows Graphics Capture (GPU) e mantém a ultima textura.</summary>
public sealed class ScreenCapture : IDisposable
{
    public ID3D11Device Device { get; }
    public ID3D11DeviceContext Context { get; }
    public int Width { get; }
    public int Height { get; }
    public int Arrived, Copied; public string Info = "";
    public MonitorInfo Monitor { get; }

    private readonly GraphicsCaptureItem _item;
    private readonly Direct3D11CaptureFramePool _pool;
    private readonly GraphicsCaptureSession _session;
    private readonly object _lock = new();
    private readonly ID3D11Texture2D _latest;
    private bool _hasFrame;

    public ScreenCapture(MonitorInfo monitor, bool captureCursor)
    {
        Monitor = monitor;
        var hr = D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport,
            new[] { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0 }, out var dev, out _, out var ctx);
        if (hr.Failure) throw new InvalidOperationException("Falha ao criar dispositivo D3D11: " + hr);
        Device = dev!; Context = ctx!;
        using (var mt = Device.QueryInterface<ID3D11Multithread>()) mt.SetMultithreadProtected(true);

        _item = Interop.CreateItemForMonitor(monitor.Handle);
        Width = (int)_item.Size.Width; Height = (int)_item.Size.Height;
        var winrtDevice = Interop.CreateWinRTDevice(Device);
        _pool = Direct3D11CaptureFramePool.CreateFreeThreaded(winrtDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, 3, _item.Size);
        _pool.FrameArrived += OnFrame;
        _session = _pool.CreateCaptureSession(_item);
        try { _session.IsCursorCaptureEnabled = captureCursor; } catch { }

        _latest = Device.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)Width, Height = (uint)Height, Format = Format.B8G8R8A8_UNorm, MipLevels = 1, ArraySize = 1,
            SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default,
            BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget
        });
    }

    public void Start() => _session.StartCapture();

    private void OnFrame(Direct3D11CaptureFramePool sender, object args)
    {
        Arrived++;
        using var frame = sender.TryGetNextFrame();
        if (frame == null) return;
        ID3D11Texture2D tex;
        try { tex = Interop.GetTexture(frame.Surface); } catch (Exception ex) { Info = ex.ToString(); return; }
        lock (_lock)
        {
            // copia só a area valida (a pool pode ter tamanho diferente se o monitor mudar)
            using var _t = tex; var d = tex.Description; Info = $"{d.Width}x{d.Height} vs {Width}x{Height}";
            if (d.Width == Width && d.Height == Height)
            {
                Context.CopyResource(_latest, tex); Copied++;
                _hasFrame = true;
            }
        }
    }

    /// <summary>Copia o ultimo frame para o destino. Retorna false se ainda nao chegou frame.</summary>
    public bool CopyLatestTo(ID3D11Texture2D dest)
    {
        lock (_lock)
        {
            if (!_hasFrame) return false;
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
