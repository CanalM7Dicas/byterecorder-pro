using Vortice.Direct3D11;
using Vortice.MediaFoundation;

namespace ByteRecorder.Encode;

/// <summary>Grava MP4 (H.264 + AAC) via Media Foundation. Usa encoder de hardware quando existe, senão software.</summary>
public sealed class MfEncoder : IDisposable
{
    public bool UsingHardware { get; private set; }
    private IMFSinkWriter _writer = null!;
    private IMFDXGIDeviceManager? _dxgiManager;
    private int _videoStream, _audioStream = -1;
    private readonly int _w, _h, _fps;
    private readonly ID3D11Device _device;
    private bool _finalized;

    public const int SampleRate = 48000, Channels = 2;

    public MfEncoder(string path, ID3D11Device device, int width, int height, int fps, int videoBitrateKbps, bool withAudio, int audioKbps = 192)
    {
        _device = device; _w = width & ~1; _h = height & ~1; _fps = fps;
        MediaFactory.MFStartup();
        try { Init(path, videoBitrateKbps, withAudio, audioKbps, hardware: true); UsingHardware = true; }
        catch
        {
            try { _writer?.Dispose(); } catch { }
            Init(path, videoBitrateKbps, withAudio, audioKbps, hardware: false);
            UsingHardware = false;
        }
    }

    private void Init(string path, int vKbps, bool withAudio, int aKbps, bool hardware)
    {
        using var attrs = MediaFactory.MFCreateAttributes(4);
        attrs.Set(SinkWriterAttributeKeys.ReadwriteEnableHardwareTransforms, hardware ? 1u : 0u);
        attrs.Set(SinkWriterAttributeKeys.DisableThrottling, 1u);
        if (hardware)
        {
            _dxgiManager = MediaFactory.MFCreateDXGIDeviceManager();
            _dxgiManager.ResetDevice(_device);
            attrs.Set(SinkWriterAttributeKeys.D3DManager, _dxgiManager);
        }
        _writer = MediaFactory.MFCreateSinkWriterFromURL(path, null, attrs);

        // saida: H.264
        using var vOut = MediaFactory.MFCreateMediaType();
        vOut.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
        vOut.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.H264);
        vOut.Set(MediaTypeAttributeKeys.AvgBitrate, (uint)(vKbps * 1000));
        vOut.Set(MediaTypeAttributeKeys.InterlaceMode, (uint)VideoInterlaceMode.Progressive);
        vOut.Set(MediaTypeAttributeKeys.FrameSize, Pack(_w, _h));
        vOut.Set(MediaTypeAttributeKeys.FrameRate, Pack(_fps, 1));
        vOut.Set(MediaTypeAttributeKeys.PixelAspectRatio, Pack(1, 1));
        _videoStream = _writer.AddStream(vOut);

        using var vIn = MediaFactory.MFCreateMediaType();
        vIn.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
        vIn.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.Argb32);
        vIn.Set(MediaTypeAttributeKeys.InterlaceMode, (uint)VideoInterlaceMode.Progressive);
        vIn.Set(MediaTypeAttributeKeys.FrameSize, Pack(_w, _h));
        vIn.Set(MediaTypeAttributeKeys.FrameRate, Pack(_fps, 1));
        vIn.Set(MediaTypeAttributeKeys.PixelAspectRatio, Pack(1, 1));
        _writer.SetInputMediaType(_videoStream, vIn, null);

        if (withAudio)
        {
            using var aOut = MediaFactory.MFCreateMediaType();
            aOut.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Audio);
            aOut.Set(MediaTypeAttributeKeys.Subtype, AudioFormatGuids.Aac);
            aOut.Set(MediaTypeAttributeKeys.AudioBitsPerSample, 16u);
            aOut.Set(MediaTypeAttributeKeys.AudioSamplesPerSecond, (uint)SampleRate);
            aOut.Set(MediaTypeAttributeKeys.AudioNumChannels, (uint)Channels);
            aOut.Set(MediaTypeAttributeKeys.AudioAvgBytesPerSecond, (uint)(aKbps * 1000 / 8));
            _audioStream = _writer.AddStream(aOut);

            using var aIn = MediaFactory.MFCreateMediaType();
            aIn.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Audio);
            aIn.Set(MediaTypeAttributeKeys.Subtype, AudioFormatGuids.Pcm);
            aIn.Set(MediaTypeAttributeKeys.AudioBitsPerSample, 16u);
            aIn.Set(MediaTypeAttributeKeys.AudioSamplesPerSecond, (uint)SampleRate);
            aIn.Set(MediaTypeAttributeKeys.AudioNumChannels, (uint)Channels);
            aIn.Set(MediaTypeAttributeKeys.AudioBlockAlignment, (uint)(Channels * 2));
            aIn.Set(MediaTypeAttributeKeys.AudioAvgBytesPerSecond, (uint)(SampleRate * Channels * 2));
            _writer.SetInputMediaType(_audioStream, aIn, null);
        }
        _writer.BeginWriting();
    }

    private static ulong Pack(int hi, int lo) => ((ulong)(uint)hi << 32) | (uint)lo;

    public void WriteVideo(ID3D11Texture2D texture, long timeHns, long durationHns)
    {
        using var buffer = MediaFactory.MFCreateDXGISurfaceBuffer(typeof(ID3D11Texture2D).GUID, texture, 0, false);
        buffer.CurrentLength = _w * _h * 4;
        using var sample = MediaFactory.MFCreateSample();
        sample.AddBuffer(buffer);
        sample.SampleTime = timeHns;
        sample.SampleDuration = durationHns;
        _writer.WriteSample(_videoStream, sample);
    }

    public void WriteAudio(byte[] pcm16, int count, long timeHns, long durationHns)
    {
        if (_audioStream < 0) return;
        using var buffer = MediaFactory.MFCreateMemoryBuffer(count);
        buffer.Lock(out var ptr, out _, out _);
        System.Runtime.InteropServices.Marshal.Copy(pcm16, 0, ptr, count);
        buffer.Unlock();
        buffer.CurrentLength = count;
        using var sample = MediaFactory.MFCreateSample();
        sample.AddBuffer(buffer);
        sample.SampleTime = timeHns;
        sample.SampleDuration = durationHns;
        _writer.WriteSample(_audioStream, sample);
    }

    public void Finish()
    {
        if (_finalized) return;
        _finalized = true;
        _writer.Finalize();
    }

    public void Dispose()
    {
        try { Finish(); } catch { }
        _writer?.Dispose();
        _dxgiManager?.Dispose();
        MediaFactory.MFShutdown();
    }
}
