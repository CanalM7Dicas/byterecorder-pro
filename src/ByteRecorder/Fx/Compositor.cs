using System.Numerics;
using Vortice.Direct2D1;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using D2DAlpha = Vortice.DCommon.AlphaMode;
using D2DPixelFormat = Vortice.DCommon.PixelFormat;

namespace ByteRecorder.Fx;

public class FxSettings
{
    public bool CursorGlow { get; set; } = true;
    public bool ClickRing { get; set; } = true;
    public bool Zoom { get; set; } = true;
    public double ZoomLevel { get; set; } = 2.0;
    public bool Draw { get; set; } = true;
}

/// <summary>Compositor na GPU (Direct2D): escala, zoom suave que segue o mouse, sombra azul no cursor, anel de clique e riscos.</summary>
public sealed class Compositor : IDisposable
{
    private readonly ID3D11Device _dev;
    private readonly ID3D11DeviceContext _ctx;
    private readonly ID2D1Factory1 _factory;
    private readonly ID2D1Device _d2dDevice;
    private readonly ID2D1DeviceContext _dc;
    private readonly ID3D11Texture2D _srcTex;
    private readonly ID2D1Bitmap1 _srcBitmap;
    private readonly Dictionary<ID3D11Texture2D, ID2D1Bitmap1> _targets = new();
    private readonly ID2D1RadialGradientBrush _glowBrush;
    private readonly ID2D1SolidColorBrush _white, _black, _ringBrush, _penBrush;
    private readonly ID2D1PathGeometry _arrow;
    private readonly ID2D1StrokeStyle _round;
    private readonly FxSettings _fx;

    public int SrcW { get; }
    public int SrcH { get; }
    public int OutW { get; }
    public int OutH { get; }

    // estado do zoom
    private bool _zoomTarget;
    private double _zp;           // progresso 0..1 da animação (já com duração aplicada)
    private double _cx, _cy;      // centro suavizado da câmera (px da fonte)
    private const double ZoomSeconds = 0.55, FollowSeconds = 0.14;
    public bool ZoomOn => _zoomTarget;

    // riscos
    private readonly List<List<Vector2>> _strokes = new();
    private List<Vector2>? _current;
    private bool _wasHeld;
    public bool DrawMode { get; private set; }

    public Compositor(ID3D11Device dev, ID3D11DeviceContext ctx, int srcW, int srcH, int outW, int outH, FxSettings fx)
    {
        _dev = dev; _ctx = ctx; _fx = fx; SrcW = srcW; SrcH = srcH; OutW = outW; OutH = outH;
        _cx = srcW / 2.0; _cy = srcH / 2.0;

        _factory = D2D1.D2D1CreateFactory<ID2D1Factory1>(Vortice.Direct2D1.FactoryType.MultiThreaded);
        using var dxgi = dev.QueryInterface<IDXGIDevice>();
        _d2dDevice = _factory.CreateDevice(dxgi);
        _dc = _d2dDevice.CreateDeviceContext(DeviceContextOptions.None);

        _srcTex = dev.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)srcW, Height = (uint)srcH, Format = Format.B8G8R8A8_UNorm, MipLevels = 1, ArraySize = 1,
            SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default,
            BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget
        });
        using (var surf = _srcTex.QueryInterface<IDXGISurface>())
            _srcBitmap = _dc.CreateBitmapFromDxgiSurface(surf, new BitmapProperties1(
                new D2DPixelFormat(Format.B8G8R8A8_UNorm, D2DAlpha.Premultiplied), 96, 96, BitmapOptions.None));

        var stops = _dc.CreateGradientStopCollection(new[]
        {
            new GradientStop { Position = 0f, Color = new Color4(0.20f, 0.52f, 1f, 0.70f) },
            new GradientStop { Position = 0.45f, Color = new Color4(0.16f, 0.46f, 1f, 0.38f) },
            new GradientStop { Position = 1f, Color = new Color4(0.12f, 0.40f, 1f, 0f) },
        });
        _glowBrush = _dc.CreateRadialGradientBrush(new RadialGradientBrushProperties
        {
            Center = Vector2.Zero, GradientOriginOffset = Vector2.Zero, RadiusX = 64, RadiusY = 64
        }, stops);
        stops.Dispose();
        _white = _dc.CreateSolidColorBrush(new Color4(1, 1, 1, 1));
        _black = _dc.CreateSolidColorBrush(new Color4(0.04f, 0.05f, 0.08f, 1));
        _ringBrush = _dc.CreateSolidColorBrush(new Color4(0.45f, 0.72f, 1f, 1));
        _penBrush = _dc.CreateSolidColorBrush(new Color4(1f, 0.23f, 0.19f, 1));
        _round = _factory.CreateStrokeStyle(new StrokeStyleProperties
        {
            StartCap = CapStyle.Round, EndCap = CapStyle.Round, LineJoin = LineJoin.Round
        });

        _arrow = _factory.CreatePathGeometry();
        using (var sink = _arrow.Open())
        {
            sink.BeginFigure(new Vector2(0, 0), FigureBegin.Filled);
            foreach (var p in new[] { new Vector2(0, 17), new Vector2(4.5f, 13.2f), new Vector2(7.8f, 20.6f),
                                      new Vector2(10.6f, 19.4f), new Vector2(7.4f, 12.2f), new Vector2(12.6f, 12.2f) })
                sink.AddLine(p);
            sink.EndFigure(FigureEnd.Closed);
            sink.Close();
        }
    }

    // ---------- controles ----------
    public void ToggleZoom()
    {
        if (!_fx.Zoom) return;
        _zoomTarget = !_zoomTarget;
    }

    public void ToggleDraw()
    {
        if (!_fx.Draw) return;
        DrawMode = !DrawMode;
        if (!DrawMode) { lock (_strokes) { _strokes.Clear(); _current = null; } }
    }

    private static double Smoother(double t) { t = Math.Clamp(t, 0, 1); return t * t * t * (t * (t * 6 - 15) + 10); }

    // ---------- desenho ----------
    /// <param name="src">textura capturada (cópia)</param>
    public void Render(ID3D11Texture2D target, double dt, Vector2 mouse, bool mouseOnScreen, bool leftHeld, double secondsSinceClick)
    {
        // animação do zoom
        double step = dt / ZoomSeconds;
        if (_zoomTarget) _zp = Math.Min(1, _zp + step); else _zp = Math.Max(0, _zp - step);
        double z = 1 + (_fx.ZoomLevel - 1) * Smoother(_zp);
        if (mouseOnScreen)
        {
            if (_zp <= 0.0001 && !_zoomTarget) { _cx = mouse.X; _cy = mouse.Y; }       // câmera parada acompanha o mouse para começar nele
            else { double k = 1 - Math.Exp(-dt / FollowSeconds); _cx += (mouse.X - _cx) * k; _cy += (mouse.Y - _cy) * k; }
        }
        double cw = SrcW / z, ch = SrcH / z;
        double left = Math.Clamp(_cx - cw / 2, 0, SrcW - cw), top = Math.Clamp(_cy - ch / 2, 0, SrcH - ch);

        // riscos
        if (DrawMode && mouseOnScreen)
        {
            lock (_strokes)
            {
                if (leftHeld)
                {
                    if (!_wasHeld) { _current = new List<Vector2>(); _strokes.Add(_current); }
                    _current?.Add(mouse);
                }
                else _current = null;
            }
        }
        _wasHeld = leftHeld;

        if (!_targets.TryGetValue(target, out var bmp))
        {
            using var surf = target.QueryInterface<IDXGISurface>();
            bmp = _dc.CreateBitmapFromDxgiSurface(surf, new BitmapProperties1(
                new D2DPixelFormat(Format.B8G8R8A8_UNorm, D2DAlpha.Premultiplied), 96, 96,
                BitmapOptions.Target | BitmapOptions.CannotDraw));
            _targets[target] = bmp;
        }

        _dc.Target = bmp;
        _dc.BeginDraw();
        _dc.Transform = Matrix3x2.Identity;
        _dc.Clear(new Color4(0, 0, 0, 1));
        _dc.DrawBitmap(_srcBitmap, new Rect(0, 0, OutW, OutH), 1f, Vortice.Direct2D1.InterpolationMode.Linear,
            new Rect((float)left, (float)top, (float)cw, (float)ch), null);

        float s = (float)(OutW / cw);
        _dc.Transform = Matrix3x2.CreateScale(s) * Matrix3x2.CreateTranslation((float)(-left * s), (float)(-top * s));

        lock (_strokes)
        {
            foreach (var st in _strokes)
            {
                if (st.Count == 1) _dc.DrawLine(st[0], st[0] + new Vector2(0.1f, 0), _penBrush, 5f, _round);
                for (int i = 1; i < st.Count; i++) _dc.DrawLine(st[i - 1], st[i], _penBrush, 5f, _round);
            }
        }

        if (mouseOnScreen)
        {
            if (_fx.CursorGlow)
            {
                _glowBrush.Center = mouse;
                _dc.FillEllipse(new Ellipse(mouse, 64, 64), _glowBrush);
            }
            if (_fx.ClickRing && secondsSinceClick is >= 0 and < 0.45)
            {
                double t = secondsSinceClick / 0.45;
                float r = (float)(12 + 34 * (1 - Math.Pow(1 - t, 3)));
                _ringBrush.Opacity = (float)(0.85 * (1 - t));
                _dc.DrawEllipse(new Ellipse(mouse, r, r), _ringBrush, 3f);
            }
            if (_fx.CursorGlow || DrawMode)
            {
                var prev = _dc.Transform;
                _dc.Transform = Matrix3x2.CreateScale(1.2f) * Matrix3x2.CreateTranslation(mouse) * prev;
                _dc.FillGeometry(_arrow, _white, null);
                _dc.DrawGeometry(_arrow, _black, 1.3f, null);
                _dc.Transform = prev;
            }
        }
        _dc.EndDraw();
        _dc.Target = null;
    }

    /// <summary>Copia o ultimo frame capturado para a textura-fonte e libera o contexto D3D.</summary>
    public ID3D11Texture2D SourceTexture => _srcTex;

    public void Dispose()
    {
        foreach (var b in _targets.Values) b.Dispose();
        _targets.Clear();
        _arrow.Dispose(); _round.Dispose(); _penBrush.Dispose(); _ringBrush.Dispose(); _black.Dispose(); _white.Dispose();
        _glowBrush.Dispose(); _srcBitmap.Dispose(); _srcTex.Dispose(); _dc.Dispose(); _d2dDevice.Dispose(); _factory.Dispose();
    }
}
