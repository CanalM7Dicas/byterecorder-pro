using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ByteRecorder.Core;

/// <summary>Ajustes do Windows que evitam que o gravador seja atrasado quando um jogo usa CPU/GPU no limite.</summary>
public static class Win32Tuning
{
    [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint ms);
    [DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint ms);
    [DllImport("avrt.dll", CharSet = CharSet.Unicode)] private static extern IntPtr AvSetMmThreadCharacteristics(string task, ref uint index);
    [DllImport("avrt.dll")] private static extern bool AvRevertMmThreadCharacteristics(IntPtr handle);
    [DllImport("kernel32.dll")] private static extern bool SetProcessInformation(IntPtr process, int cls, ref PowerThrottling info, int size);

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerThrottling { public uint Version, ControlMask, StateMask; }

    private static ProcessPriorityClass _oldPriority;
    private static bool _applied;

    /// <summary>Liga: timer de 1 ms, prioridade acima do normal e sem "economia de energia" do Windows 11 para este processo.</summary>
    public static void Apply()
    {
        if (_applied) return;
        _applied = true;
        try { timeBeginPeriod(1); } catch { }
        try
        {
            var p = Process.GetCurrentProcess();
            _oldPriority = p.PriorityClass;
            p.PriorityClass = ProcessPriorityClass.AboveNormal;
        }
        catch { }
        SetThrottling(off: true);
    }

    public static void Restore()
    {
        if (!_applied) return;
        _applied = false;
        try { timeEndPeriod(1); } catch { }
        try { Process.GetCurrentProcess().PriorityClass = _oldPriority; } catch { }
        SetThrottling(off: false);
    }

    // ProcessPowerThrottling = 4; ControlMask=1 (execution speed): StateMask 0 = nunca limitar, ControlMask 0 = volta ao padrão do sistema
    private static void SetThrottling(bool off)
    {
        try
        {
            var st = new PowerThrottling { Version = 1, ControlMask = off ? 1u : 0u, StateMask = 0 };
            SetProcessInformation(Process.GetCurrentProcess().Handle, 4, ref st, Marshal.SizeOf<PowerThrottling>());
        }
        catch { }
    }

    /// <summary>Registra a thread atual no agendador multimídia (MMCSS), que protege threads de áudio/vídeo contra jogos.</summary>
    public static IntPtr EnterMultimediaMode(string task)
    {
        try { uint idx = 0; return AvSetMmThreadCharacteristics(task, ref idx); } catch { return IntPtr.Zero; }
    }

    public static void LeaveMultimediaMode(IntPtr h)
    {
        if (h != IntPtr.Zero) try { AvRevertMmThreadCharacteristics(h); } catch { }
    }
}
