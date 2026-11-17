using System.IO;
using ByteRecorder.Fx;

namespace ByteRecorder.Core;

/// <summary>Como o vídeo preenche a saída quando a proporção da fonte é diferente (ex.: jogo 4:3 esticado).</summary>
public enum FitMode { Stretch = 0, Fit = 1, Crop = 2 }

public class RecorderSettings
{
    public int MonitorIndex { get; set; }
    public int Fps { get; set; } = 60;
    public int BitrateKbps { get; set; } = 12000;
    /// <summary>Altura da saída em pixels (0 = nativa). A largura segue a proporção da fonte.</summary>
    public int OutputHeight { get; set; } = 0;
    /// <summary>Modo de captura: 0 = tela inteira, 1 = janela.</summary>
    public int Mode { get; set; } = 0;
    public string? WindowTitle { get; set; }
    public FitMode Fit { get; set; } = FitMode.Stretch;
    /// <summary>Desliga ferramentas e sombra do mouse sozinho quando um jogo/tela cheia está em foco.</summary>
    public bool AutoGameMode { get; set; } = true;
    /// <summary>Selo na tela (fora da gravação) quando zoom ou marcador está ligado.</summary>
    public bool ShowToolBadge { get; set; } = true;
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
