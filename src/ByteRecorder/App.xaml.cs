using System.IO;
using System.Windows;
using ByteRecorder.Core;

namespace ByteRecorder;

public partial class App : Application
{
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern void mouse_event(uint f, int dx, int dy, uint d, nint e);
    protected override void OnStartup(StartupEventArgs e)
    {
        var args = e.Args;
        int i = Array.IndexOf(args, "--test");
        if (i >= 0)
        {
            // modo de teste sem interface: ByteRecorder.exe --test <segundos> [fps] [pasta]
            int secs = i + 1 < args.Length ? int.Parse(args[i + 1]) : 5;
            var s = new RecorderSettings();
            if (i + 2 < args.Length) s.Fps = int.Parse(args[i + 2]);
            if (i + 3 < args.Length) s.OutputFolder = args[i + 3];
            if (i + 4 < args.Length) s.OutputHeight = int.Parse(args[i + 4]);
            if (i + 5 < args.Length) s.Fit = (FitMode)int.Parse(args[i + 5]);
            var log = Path.Combine(s.OutputFolder, "test.log");
            Directory.CreateDirectory(s.OutputFolder);
            try
            {
                using var r = new Recorder(s);
                r.Start(); SetCursorPos(1100, 420);
                if (Environment.GetEnvironmentVariable("BR_OVERLAY") == "1")
                {
                    var th = new Thread(() => { var o = new ToolOverlay(0, 0, 1920); o.SetState(true, true); System.Windows.Threading.Dispatcher.Run(); }); th.SetApartmentState(ApartmentState.STA); th.IsBackground = true; th.Start();
                }
                Thread.Sleep(2000); r.Pause(); Thread.Sleep(1500); r.Resume(); r.ToggleZoom(); Thread.Sleep(2500); r.ToggleZoom(); Thread.Sleep(500); r.ToggleDraw(); mouse_event(2,0,0,0,0); for (int k = 0; k < 30; k++) { SetCursorPos(1500 + k * 7, 300 + k * 2); Thread.Sleep(20); } mouse_event(4,0,0,0,0); Thread.Sleep(1200);
                var path = r.Stop();
                File.WriteAllLines(log, new[] { "ok", "file=" + path, "hardware=" + r.UsingHardware, "tuned=" + r.Tuned, "out=" + r.OutWidth + "x" + r.OutHeight, "frames=" + r.FramesWritten, "dropped=" + r.DroppedFrames, "cap=" + r.CapInfo, "error=" + r.Error });
            }
            catch (Exception ex) { File.WriteAllText(log, "FAIL\n" + ex); }
            Shutdown();
            return;
        }
        base.OnStartup(e);
    }
}
