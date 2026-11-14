using System.Runtime.InteropServices;

namespace ByteRecorder.Capture;

public record MonitorInfo(IntPtr Handle, int Left, int Top, int Width, int Height, bool Primary, int Index)
{
    public override string ToString() => $"Monitor {Index + 1}{(Primary ? " (principal)" : "")} - {Width}x{Height}";
}

public static class Monitors
{
    private delegate bool EnumProc(IntPtr hMon, IntPtr hdc, ref RECT rc, IntPtr data);
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX { public int cbSize; public RECT rcMonitor, rcWork; public uint flags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string name; }
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, EnumProc proc, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr hMon, ref MONITORINFOEX mi);

    public static List<MonitorInfo> List()
    {
        var list = new List<MonitorInfo>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr h, IntPtr dc, ref RECT rc, IntPtr d) =>
        {
            var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            GetMonitorInfo(h, ref mi);
            list.Add(new MonitorInfo(h, mi.rcMonitor.L, mi.rcMonitor.T, mi.rcMonitor.R - mi.rcMonitor.L,
                mi.rcMonitor.B - mi.rcMonitor.T, (mi.flags & 1) != 0, list.Count));
            return true;
        }, IntPtr.Zero);
        return list.OrderByDescending(m => m.Primary).Select((m, i) => m with { Index = i }).ToList();
    }
}
