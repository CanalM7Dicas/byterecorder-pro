using System.IO;
using ByteRecorder.Fx;

namespace ByteRecorder.Core;

public class RecorderSettings
{
    public int MonitorIndex { get; set; }
    public int Fps { get; set; } = 60;
    public int BitrateKbps { get; set; } = 12000;
    /// <summary>Escala da resolução de saída (1.0 = nativa).</summary>
    public double Scale { get; set; } = 1.0;
    public bool CaptureCursor { get; set; } = true;
    public bool DesktopAudio { get; set; } = true;
    public string? MicDeviceId { get; set; } = "default"; // null = sem microfone
    public double DesktopGainDb { get; set; } = 0;
    public double MicGainDb { get; set; } = 0;
    public string OutputFolder { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "ByteRecorder");

    // caixa de ferramentas
    public FxSettings Fx { get; set; } = new();
    public Binding ZoomBinding { get; set; } = Binding.Of(0xA2); // Ctrl esquerdo
    public Binding DrawBinding { get; set; } = Binding.Of(0x09); // Tab
    public Binding StartBinding { get; set; } = Binding.Of(0x78); // F9
    public Binding PauseBinding { get; set; } = Binding.Of(0x79); // F10
    public Binding StopBinding { get; set; } = Binding.Of(0x7A);  // F11
    public bool MinimizeOnRecord { get; set; } = true;
    public bool BlockDrawKey { get; set; } = true;
    public bool MicMuted { get; set; }
    public bool DesktopMuted { get; set; }
}
