using System.Runtime.InteropServices;
using System.Text;

namespace ByteRecorder.Capture;

public record WindowInfo(IntPtr Handle, string Title, string Process)
{
    public override string ToString() => $"{Title}  ·  {Process}";
}

public static class WindowList
{
    private delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc p, IntPtr l);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr h, StringBuilder sb, int max);
    [DllImport("user32.dll")] private static extern int GetWindowTextLength(IntPtr h);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr h, int idx);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int val, int size);

    /// <summary>Janelas abertas que podem ser gravadas (visíveis, com título, fora da própria janela do app).</summary>
    public static List<WindowInfo> List(IntPtr exclude)
    {
        var list = new List<WindowInfo>();
        uint self = (uint)Environment.ProcessId;
        EnumWindows((h, _) =>
        {
            if (h == exclude || !IsWindowVisible(h) || IsIconic(h)) return true;
            if ((GetWindowLong(h, -20) & 0x80) != 0) return true;                       // WS_EX_TOOLWINDOW
            if (DwmGetWindowAttribute(h, 14, out int cloaked, 4) == 0 && cloaked != 0) return true; // janelas "escondidas" do UWP
            int len = GetWindowTextLength(h); if (len == 0) return true;
            var sb = new StringBuilder(len + 1); GetWindowText(h, sb, sb.Capacity);
            GetWindowThreadProcessId(h, out var pid);
            if (pid == self) return true;
            string proc = "";
            try { proc = System.Diagnostics.Process.GetProcessById((int)pid).ProcessName; } catch { }
            list.Add(new WindowInfo(h, sb.ToString(), proc));
            return true;
        }, IntPtr.Zero);
        return list;
    }
}
