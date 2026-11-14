using System.IO;
using System.Text.Json;

namespace ByteRecorder.Core;

/// <summary>Guarda as configurações em %LOCALAPPDATA%\ByteRecorder\settings.json (nenhuma instalação necessária).</summary>
public static class SettingsStore
{
    private static string PathFile => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ByteRecorder", "settings.json");

    private static readonly JsonSerializerOptions Opt = new() { WriteIndented = true };

    public static RecorderSettings Load()
    {
        try
        {
            if (File.Exists(PathFile))
                return JsonSerializer.Deserialize<RecorderSettings>(File.ReadAllText(PathFile), Opt) ?? new RecorderSettings();
        }
        catch { /* arquivo corrompido: volta ao padrão */ }
        return new RecorderSettings();
    }

    public static void Save(RecorderSettings s)
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(PathFile)!);
            File.WriteAllText(PathFile, JsonSerializer.Serialize(s, Opt));
        }
        catch { }
    }
}
