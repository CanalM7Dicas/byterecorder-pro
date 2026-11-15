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
    private ID3D11Texture2D _srcTex;
    private ID2D1Bitmap1 _srcBitmap;
    private readonly Dictionary<ID3D11Texture2D, ID2D1Bitmap1> _targets = new();
    private readonly ID2D1RadialGradientBrush _glowBrush;
    private readonly ID2D1SolidColorBrush _white, _black, _ringBrush, _penBrush;
    private readonly ID2D1PathGeometry _arrow;
    private readonly ID2D1StrokeStyle _round;
    private readonly FxSettings _fx;

    public int SrcW { get; private set; }
    public int SrcH { get; private set; }
    private readonly ByteRecorder.Core.FitMode _fit;
    /// <summary>Modo jogo: sem zoom, marcador, sombra nem cursor desenhado (usa só o cursor do jogo).</summary>
    private volatile bool _game;
    public bool GameMode { get => _game; set { _game = value; if (value) { _zoomTarget = false; DrawMode = false; lock (_strokes) { _strokes.Clear(); _current = null; } } } }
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

    public Compositor(ID3D11Device dev, ID3D11DeviceContext ctx, int srcW, int srcH, int outW, int outH, FxSettings fx, ByteRecorder.Core.FitMode fit)
    {
        _dev = dev; _ctx = ctx; _fx = fx; _fit = fit; SrcW = srcW; SrcH = srcH; OutW = outW; OutH = outH;
        _cx = srcW / 2.0; _cy = srcH / 2.0;

        _factory = D2D1.D2D1CreateFactory<ID2D1Factory1>(Vortice.Direct2D1.FactoryType.MultiThreaded);
        using var dxgi = dev.QueryInterface<IDXGIDevice>();
        _d2dDevice = _factory.CreateDevice(dxgi);
        _dc = _d2dDevice.CreateDeviceContext(DeviceContextOptions.None);

        CreateSource(srcW, srcH);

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

    private void CreateSource(int w, int h)
    {
        _srcTex = _dev.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)w, Height = (uint)h, Format = Format.B8G8R8A8_UNorm, MipLevels = 1, ArraySize = 1,
            SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default,
            BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget
        });
        using var surf = _srcTex.QueryInterface<IDXGISurface>();
        _srcBitmap = _dc.CreateBitmapFromDxgiSurface(surf, new BitmapProperties1(
            new D2DPixelFormat(Format.B8G8R8A8_UNorm, D2DAlpha.Premultiplied), 96, 96, BitmapOptions.None));
        SrcW = w; SrcH = h;
    }

    /// <summary>A fonte mudou de tamanho (janela redimensionada, jogo trocou a resolução do monitor). Chamar na thread de vídeo.</summary>
    public void Resize(int w, int h)
    {
        if (w == SrcW && h == SrcH) return;
        _srcBitmap.Dispose(); _srcTex.Dispose();
        CreateSource(w, h);
        _cx = w / 2.0; _cy = h / 2.0;
        lock (_strokes) { _strokes.Clear(); _current = null; }
    }

    // ---------- controles ----------
    public void ToggleZoom()
    {
        if (!_fx.Zoom || _game) return;
        _zoomTarget = !_zoomTarget;
    }

    public void ToggleDraw()
    {
        if (!_fx.Draw || _game) return;
        DrawMode = !DrawMode;
        if (!DrawMode) { lock (_strokes) { _strokes.Clear(); _current = null; } }
    }

    private static double Smoother(double t) { t = Math.Clamp(t, 0, 1); return t * t * t * (t * (t * 6 - 15) + 10); }

    // ---------- desenho ----------
    /// <param name="src">textura capturada (cópia)</param>
    public void Render(ID3D11Texture2D target, double dt, Vector2 mouse, bool mouseOnScreen, bool leftHeld, double secondsSinceClick, bool cursorShowing = true)
    {
        bool game = _game;
        // animação do zoom
        double step = dt / ZoomSeconds;
        if (_zoomTarget) _zp = Math.Min(1, _zp + step); else _zp = Math.Max(0, _zp - step);
        double z = 1 + (_fx.ZoomLevel - 1) * Smoother(_zp);
        if (mouseOnScreen)
        {
            if (_zp <= 0.0001 && !_zoomTarget) { _cx = mouse.X; _cy = mouse.Y; }       // câmera parada acompanha o mouse para começar nele
            else { double k = 1 - Math.Exp(-dt / FollowSeconds); _cx += (mouse.X - _cx) * k; _cy += (mouse.Y - _cy) * k; }
        }

        // enquadramento: região da fonte (base) e retângulo de destino na saída
        double bx = 0, by = 0, bw = SrcW, bh = SrcH;           // parte da fonte visível sem zoom
        double dx = 0, dy = 0, dw = OutW, dh = OutH;           // onde ela é desenhada
        double sa = SrcW / (double)SrcH, oa = OutW / (double)OutH;
        if (_fit == ByteRecorder.Core.FitMode.Fit && Math.Abs(sa - oa) > 0.002)
        {
            if (sa > oa) { dh = OutW / sa; dy = (OutH - dh) / 2; } else { dw = OutH * sa; dx = (OutW - dw) / 2; }
        }
        else if (_fit == ByteRecorder.Core.FitMode.Crop && Math.Abs(sa - oa) > 0.002)
        {
            if (sa > oa) { bw = SrcH * oa; bx = (SrcW - bw) / 2; } else { bh = SrcW / oa; by = (SrcH - bh) / 2; }
        }
        double cw = bw / z, ch = bh / z;
        double ccx = _cx, ccy = _cy;
        if (_fit == ByteRecorder.Core.FitMode.Crop) { double w = Smoother(_zp); ccx = (bx + bw / 2) + (_cx - (bx + bw / 2)) * w; ccy = (by + bh / 2) + (_cy - (by + bh / 2)) * w; }
        double left = Math.Clamp(ccx - cw / 2, 0, SrcW - cw), top = Math.Clamp(ccy - ch / 2, 0, SrcH - ch);
        if (_fit == ByteRecorder.Core.FitMode.Crop && z <= 1.0001) { left = bx; top = by; }

        // riscos
        if (DrawMode && mouseOnScreen && !game)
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
        double sx0 = dw / cw, sy0 = dh / ch;
        var interp = (sx0 < 0.999 || sy0 < 0.999) ? Vortice.Direct2D1.InterpolationMode.HighQualityCubic : Vortice.Direct2D1.InterpolationMode.Linear;
        _dc.DrawBitmap(_srcBitmap, new Rect((float)dx, (float)dy, (float)dw, (float)dh), 1f, interp,
            new Rect((float)left, (float)top, (float)cw, (float)ch), null);

        float sx = (float)sx0, sy = (float)sy0;
        _dc.Transform = Matrix3x2.CreateScale(sx, sy) * Matrix3x2.CreateTranslation((float)(dx - left * sx), (float)(dy - top * sy));

        lock (_strokes)
        {
            foreach (var st in _strokes)
            {
                if (st.Count == 1) _dc.DrawLine(st[0], st[0] + new Vector2(0.1f, 0), _penBrush, 5f, _round);
                for (int i = 1; i < st.Count; i++) _dc.DrawLine(st[i - 1], st[i], _penBrush, 5f, _round);
            }
        }

        if (mouseOnScreen && !game && cursorShowing)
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
