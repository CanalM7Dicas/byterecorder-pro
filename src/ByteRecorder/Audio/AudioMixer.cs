using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace ByteRecorder.Audio;

/// <summary>Captura áudio do desktop (loopback) e do microfone, aplica ganho (dB) separado e entrega PCM16 48kHz estéreo em blocos de 10ms.</summary>
public sealed class AudioMixer : IDisposable
{
    private readonly WasapiCapture? _loop, _mic;
    private readonly BufferedWaveProvider? _loopBuf, _micBuf;
    private readonly ISampleProvider? _loopChain, _micChain;
    private readonly VolumeSampleProvider? _loopVol, _micVol;
    public const int ChunkFrames = 480; // 10ms @ 48k

    public AudioMixer(bool desktop, string? micDeviceId, double desktopDb, double micDb)
    {
        var enumr = new MMDeviceEnumerator();
        if (desktop)
        {
            _loop = new WasapiLoopbackCapture(enumr.GetDefaultAudioEndpoint(DataFlow.Render, Role.Console));
            (_loopBuf, _loopChain, _loopVol) = Build(_loop.WaveFormat, desktopDb);
            _loop.DataAvailable += (s, e) => _loopBuf!.AddSamples(e.Buffer, 0, e.BytesRecorded);
        }
        if (micDeviceId != null)
        {
            var dev = micDeviceId == "default" ? enumr.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console) : enumr.GetDevice(micDeviceId);
            _mic = new WasapiCapture(dev, true, 20);
            (_micBuf, _micChain, _micVol) = Build(_mic.WaveFormat, micDb);
            _mic.DataAvailable += (s, e) => _micBuf!.AddSamples(e.Buffer, 0, e.BytesRecorded);
        }
    }

    public bool HasAudio => _loop != null || _mic != null;

    private static (BufferedWaveProvider, ISampleProvider, VolumeSampleProvider) Build(WaveFormat fmt, double db)
    {
        var buf = new BufferedWaveProvider(fmt) { DiscardOnBufferOverflow = true, ReadFully = true, BufferDuration = TimeSpan.FromSeconds(2) };
        ISampleProvider sp = buf.ToSampleProvider();
        if (sp.WaveFormat.Channels == 1) sp = new MonoToStereoSampleProvider(sp);
        else if (sp.WaveFormat.Channels > 2) sp = new MultiplexingSampleProvider(new[] { sp }, 2);
        if (sp.WaveFormat.SampleRate != 48000) sp = new WdlResamplingSampleProvider(sp, 48000);
        var vol = new VolumeSampleProvider(sp) { Volume = (float)Math.Pow(10, db / 20.0) };
        return (buf, vol, vol);
    }

    public void SetDesktopGainDb(double db) { if (_loopVol != null) _loopVol.Volume = (float)Math.Pow(10, db / 20.0); }
    public void SetMicGainDb(double db) { if (_micVol != null) _micVol.Volume = (float)Math.Pow(10, db / 20.0); }

    public void Start() { _loop?.StartRecording(); _mic?.StartRecording(); }
    public void Flush() { _loopBuf?.ClearBuffer(); _micBuf?.ClearBuffer(); }
    public void Stop() { try { _loop?.StopRecording(); } catch { } try { _mic?.StopRecording(); } catch { } }

    private readonly float[] _a = new float[ChunkFrames * 2], _b = new float[ChunkFrames * 2];
    public float PeakDesktop { get; private set; }
    public float PeakMic { get; private set; }

    /// <summary>Preenche 'pcm' com 10ms de áudio misturado (PCM16 LE estéreo).</summary>
    public void ReadChunk(byte[] pcm)
    {
        Array.Clear(_a); Array.Clear(_b);
        _loopChain?.Read(_a, 0, _a.Length);
        _micChain?.Read(_b, 0, _b.Length);
        float pa = 0, pb = 0;
        for (int i = 0; i < _a.Length; i++)
        {
            pa = Math.Max(pa, Math.Abs(_a[i])); pb = Math.Max(pb, Math.Abs(_b[i]));
            var v = Math.Clamp(_a[i] + _b[i], -1f, 1f);
            short s = (short)(v * 32767f);
            pcm[i * 2] = (byte)(s & 0xff); pcm[i * 2 + 1] = (byte)(s >> 8);
        }
        PeakDesktop = Math.Max(pa, PeakDesktop * 0.94f); PeakMic = Math.Max(pb, PeakMic * 0.94f);
    }

    public void Dispose() { Stop(); _loop?.Dispose(); _mic?.Dispose(); }
}
