using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ByteRecorder.Core;

/// <summary>Atalho = conjunto de teclas (códigos VK). Dispara quando o conjunto é pressionado e solto, sem outras teclas no meio ("toque").</summary>
public sealed class Binding
{
    public int[] Keys { get; set; } = Array.Empty<int>();
    [System.Text.Json.Serialization.JsonIgnore] public bool IsEmpty => Keys.Length == 0;
    [System.Text.Json.Serialization.JsonIgnore] public bool HasNonModifier => Keys.Any(k => !InputHooks.IsModifier(k));

    public static Binding Of(params int[] keys) => new() { Keys = keys };

    public override string ToString() => Keys.Length == 0 ? "(nenhuma)" : string.Join(" + ", Keys.Select(KeyName));

    public static string KeyName(int vk) => vk switch
    {
        0xA2 => "Ctrl esq.", 0xA3 => "Ctrl dir.", 0xA0 => "Shift esq.", 0xA1 => "Shift dir.",
        0xA4 => "Alt esq.", 0xA5 => "Alt dir.", 0x09 => "Tab", 0x14 => "Caps Lock", 0x20 => "Espaço",
        0x1B => "Esc", 0x0D => "Enter", 0x5B => "Win esq.", 0x5C => "Win dir.",
        >= 0x70 and <= 0x87 => "F" + (vk - 0x6F),
        >= 0x30 and <= 0x39 => ((char)vk).ToString(),
        >= 0x41 and <= 0x5A => ((char)vk).ToString(),
        _ => "Tecla " + vk
    };
}

/// <summary>Hooks globais de teclado/mouse numa thread própria. Detecta atalhos, e (opcional) bloqueia a tecla do marcador e o clique esquerdo enquanto se desenha.</summary>
public sealed class InputHooks : IDisposable
{
    public static bool IsModifier(int vk) => vk is 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5 or 0x5B or 0x5C or 0x10 or 0x11 or 0x12;

    // configuração (lida pela thread do hook)
    public Binding ZoomBinding { get; set; } = Binding.Of(0xA2);
    public Binding DrawBinding { get; set; } = Binding.Of(0x09);
    public bool BlockDrawKey { get; set; } = true;
    public volatile bool Enabled;

    // eventos de estado
    public event Action? ZoomToggle;
    public event Action? DrawToggle;
    public event Action<int, bool>? KeyCaptured; // usado pela tela de configuração (vk, isDown)
    public volatile bool DrawModeActive;     // setado pelo gravador; faz o hook bloquear o botão esquerdo
    public volatile bool LeftHeld;           // botão esquerdo pressionado (visto pelo hook)
    public long LeftClickTicks;              // Stopwatch ticks do último clique esquerdo

    public (Binding Binding, Action Fire)[] Extra = Array.Empty<(Binding, Action)>();
    public bool CaptureMode;                 // quando true, apenas repassa as teclas via KeyCaptured (sem disparar atalhos)

    private bool _lSwallowed;
    private readonly HashSet<int> _down = new();
    private readonly Dictionary<Binding, Candidate> _cand = new();
    private class Candidate { public bool Armed; public bool Dirty; }

    private Thread? _thread;
    private uint _threadId;
    private IntPtr _kbHook, _mouseHook;
    private HookProc? _kbProc, _mouseProc;
    private readonly ManualResetEventSlim _ready = new();

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);
    [StructLayout(LayoutKind.Sequential)] private struct KBDLL { public uint vk, scan, flags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Sequential)] private struct MSG { public IntPtr hwnd; public uint message; public IntPtr w, l; public uint time; public int x, y; }
    [DllImport("user32.dll")] private static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr mod, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr h);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern int GetMessage(out MSG m, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint tid, uint msg, IntPtr w, IntPtr l);
    [DllImport("kernel32.dll")] private static extern IntPtr GetModuleHandle(string? name);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();

    public void Start()
    {
        if (_thread != null) return;
        _thread = new Thread(Run) { Name = "input-hooks", IsBackground = true, Priority = ThreadPriority.Highest };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        _ready.Wait(2000);
    }

    private void Run()
    {
        _threadId = GetCurrentThreadId();
        _kbProc = KbProc; _mouseProc = MouseProc;
        var mod = GetModuleHandle(null);
        _kbHook = SetWindowsHookEx(13, _kbProc, mod, 0);
        _mouseHook = SetWindowsHookEx(14, _mouseProc, mod, 0);
        _ready.Set();
        while (GetMessage(out _, IntPtr.Zero, 0, 0) > 0) { }
        UnhookWindowsHookEx(_kbHook); UnhookWindowsHookEx(_mouseHook);
    }

    private IntPtr KbProc(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code < 0) return CallNextHookEx(_kbHook, code, wParam, lParam);
        var k = Marshal.PtrToStructure<KBDLL>(lParam);
        if ((k.flags & 0x10) != 0) return CallNextHookEx(_kbHook, code, wParam, lParam); // evento injetado
        int vk = (int)k.vk;
        bool down = wParam == 0x100 || wParam == 0x104;
        bool up = wParam == 0x101 || wParam == 0x105;
        bool swallow = false;

        if (CaptureMode)
        {
            KeyCaptured?.Invoke(vk, down);
            swallow = true; // não deixa a tecla vazar para outros programas durante a captura
        }
        else
        {
            if (down) _down.Add(vk); else if (up) _down.Remove(vk);   // mantém o estado mesmo desligado (modo jogo)
            if (Enabled)
            {
            swallow |= Process(ZoomBinding, vk, down, up, ZoomToggle, false);
            swallow |= Process(DrawBinding, vk, down, up, DrawToggle, BlockDrawKey);
            foreach (var ex in Extra) swallow |= Process(ex.Binding, vk, down, up, ex.Fire, true);
            }
        }
        return swallow ? (IntPtr)1 : CallNextHookEx(_kbHook, code, wParam, lParam);
    }

    /// <summary>Retorna true se o evento deve ser bloqueado.</summary>
    private bool Process(Binding b, int vk, bool down, bool up, Action? fire, bool block)
    {
        if (b.IsEmpty) return false;
        if (!_cand.TryGetValue(b, out var c)) _cand[b] = c = new Candidate();
        bool inCombo = b.Keys.Contains(vk) || (IsModifier(vk) && b.Keys.Any(x => Same(x, vk)));
        bool swallow = false;
        if (down)
        {
            if (!inCombo) { c.Dirty = true; c.Armed = false; }
            else
            {
                bool all = b.Keys.All(x => _down.Contains(x) || _down.Any(d => Same(x, d)));
                if (all && !c.Dirty) c.Armed = true;
                if (b.HasNonModifier && block) swallow = true;
            }
        }
        else if (up)
        {
            if (inCombo)
            {
                if (c.Armed) { c.Armed = false; fire?.Invoke(); if (b.HasNonModifier && block) swallow = true; }
                else if (b.HasNonModifier && block && !c.Dirty) swallow = true;
            }
            if (!b.Keys.Any(x => _down.Contains(x))) c.Dirty = false;
            if (_down.Count == 0) c.Dirty = false;
        }
        return swallow;
    }

    // Ctrl genérico (0x11) vs esquerdo/direito
    private static bool Same(int a, int b) => a == b || (a == 0x11 && b is 0xA2 or 0xA3) || (a == 0x10 && b is 0xA0 or 0xA1) || (a == 0x12 && b is 0xA4 or 0xA5);

    private IntPtr MouseProc(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            int msg = (int)wParam;
            if (msg == 0x201) // WM_LBUTTONDOWN
            {
                LeftHeld = true; LeftClickTicks = Stopwatch.GetTimestamp();
                _lSwallowed = DrawModeActive;
                if (_lSwallowed) return (IntPtr)1;
            }
            else if (msg == 0x202) // WM_LBUTTONUP
            {
                LeftHeld = false;
                // só bloqueia o "soltar" se o "apertar" correspondente também foi bloqueado
                if (_lSwallowed) { _lSwallowed = false; return (IntPtr)1; }
            }
        }
        return CallNextHookEx(_mouseHook, code, wParam, lParam);
    }

    public void Dispose()
    {
        if (_thread == null) return;
        PostThreadMessage(_threadId, 0x12, IntPtr.Zero, IntPtr.Zero); // WM_QUIT
        _thread.Join(1000);
        _thread = null;
    }
}
