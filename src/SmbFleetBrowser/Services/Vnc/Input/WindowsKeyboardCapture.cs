using System.Runtime.InteropServices;

namespace SmbFleetBrowser.Services.Vnc.Input;

/// <summary>
/// In-process <c>WH_KEYBOARD_LL</c> hook on a dedicated message-pump thread.
/// If hooks ever fail to fire while this Avalonia window is focused (similar to WebView2 in DeskVNC),
/// a separate helper process could be added as a fallback.
/// </summary>
internal sealed class WindowsKeyboardCapture : IVncKeyboardCapture
{
    private const int WhKeyboardLl = 13;
    private const int WmKeydown = 0x0100;
    private const int WmKeyup = 0x0101;
    private const int WmSyskeydown = 0x0104;
    private const int WmSyskeyup = 0x0105;
    private const int WmQuit = 0x0012;
    private const int GaRoot = 2;
    private const uint LlkhfExtended = 0x01;

    private const uint VkShift = 0x10;
    private const uint VkControl = 0x11;
    private const uint VkMenu = 0x12;
    private const uint VkLShift = 0xa0;
    private const uint VkRShift = 0xa1;
    private const uint VkLControl = 0xa2;
    private const uint VkRControl = 0xa3;
    private const uint VkLMenu = 0xa4;
    private const uint VkRMenu = 0xa5;
    private const uint VkLWin = 0x5b;
    private const uint VkRWin = 0x5c;

    private const uint ModShift = 1 << 0;
    private const uint ModCtrl = 1 << 1;
    private const uint ModAlt = 1 << 2;
    private const uint ModMeta = 1 << 3;

    private readonly object _stateLock = new();
    private readonly HeldKeys _held = new();

    private volatile bool _running;
    private volatile IntPtr _targetRoot;
    private Thread? _hookThread;
    private uint _hookThreadId;
    private IntPtr _hookHandle;
    private uint _modifierBits;
    private LowLevelKeyboardProc? _hookProc;

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    public bool IsSupported => true;

    public bool IsActive { get; private set; }

    public event Action<uint, bool>? KeyCaptured;

    public event Action? ReleaseCaptureRequested;

    public void SetTargetWindow(IntPtr hwndRoot) => _targetRoot = hwndRoot;

    public bool Start()
    {
        lock (_stateLock)
        {
            if (IsActive || _hookThread is not null)
            {
                return IsActive;
            }

            _running = true;
            _modifierBits = 0;
            _held.Clear();

            var started = new ManualResetEventSlim(false);
            var installFailed = false;

            _hookThread = new Thread(() => HookThreadBody(started, () => installFailed = true))
            {
                IsBackground = true,
                Name = "vnc-keyboard-capture",
            };
            if (OperatingSystem.IsWindows())
            {
                _hookThread.SetApartmentState(ApartmentState.STA);
            }

            _hookThread.Start();

            if (!started.Wait(TimeSpan.FromSeconds(2)))
            {
                installFailed = true;
            }

            if (installFailed)
            {
                StopInternal();
                return false;
            }

            IsActive = true;
            return true;
        }
    }

    public void Stop()
    {
        lock (_stateLock)
        {
            StopInternal();
        }
    }

    private void StopInternal()
    {
        _running = false;

        var threadId = _hookThreadId;
        if (threadId != 0)
        {
            _ = PostThreadMessageW(threadId, WmQuit, IntPtr.Zero, IntPtr.Zero);
        }

        if (_hookThread is not null)
        {
            if (!_hookThread.Join(TimeSpan.FromSeconds(3)))
            {
                // Best-effort teardown; the hook guard on the worker thread will unhook on exit.
            }

            _hookThread = null;
        }

        ReleaseHeldRemoteKeys();

        _hookThreadId = 0;
        _modifierBits = 0;
        _held.Clear();

        IsActive = false;
    }

    private void ReleaseHeldRemoteKeys()
    {
        foreach (var scancode in _held.Snapshot)
        {
            var keysym = XtKeysyms.ToKeysym(scancode, shift: false);
            if (keysym != 0)
            {
                try
                {
                    KeyCaptured?.Invoke(keysym, false);
                }
                catch
                {
                    // Never throw from teardown.
                }
            }
        }
    }

    private void HookThreadBody(ManualResetEventSlim started, Action onInstallFailed)
    {
        _hookThreadId = GetCurrentThreadId();

        _hookProc = KeyboardHookProc;
        _hookHandle = SetWindowsHookExW(WhKeyboardLl, _hookProc, GetModuleHandleW(null), 0);
        if (_hookHandle == IntPtr.Zero)
        {
            onInstallFailed();
            started.Set();
            return;
        }

        try
        {
            started.Set();

            while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                _ = TranslateMessage(ref msg);
                DispatchMessageW(ref msg);
            }
        }
        finally
        {
            if (_hookHandle != IntPtr.Zero)
            {
                _ = UnhookWindowsHookEx(_hookHandle);
                _hookHandle = IntPtr.Zero;
            }
        }
    }

    private IntPtr KeyboardHookProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode < 0)
        {
            return CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
        }

        try
        {
            if (ProcessHookMessage((uint)wParam, lParam))
            {
                return (IntPtr)1;
            }
        }
        catch
        {
            // Never fault inside the hook; Windows evicts slow or throwing hooks.
        }

        return CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
    }

    private bool ProcessHookMessage(uint message, IntPtr lParam)
    {
        var down = message is WmKeydown or WmSyskeydown;
        var up = message is WmKeyup or WmSyskeyup;
        if (!down && !up)
        {
            return false;
        }

        var info = Marshal.PtrToStructure<KbdLlHookStruct>(lParam);
        var vkCode = info.vkCode;
        var extended = (info.flags & LlkhfExtended) != 0;

        if (!_running)
        {
            return false;
        }

        var foreground = TargetIsForeground(_targetRoot);
        UpdateModifierBits(vkCode, down, foreground);

        var mods = ModifiersFromBits(_modifierBits & 0xffff);
        var scancode = WindowsScancodeMapper.ToXtScancode(vkCode, info.scanCode, extended);
        if (scancode is null)
        {
            return false;
        }

        if (down && mods.IsReleaseHotkey(scancode.Value))
        {
            TryRaiseReleaseCapture();
            return false;
        }

        var held = _held;
        var repeatOfOurs = down && held.Contains(scancode.Value);
        if (repeatOfOurs && !foreground)
        {
            return true;
        }

        if (down && !repeatOfOurs && !foreground)
        {
            return false;
        }

        if (!repeatOfOurs && !KeyboardInterceptPolicy.ShouldInterceptKey(scancode.Value, down, mods, held))
        {
            return false;
        }

        var keysym = XtKeysyms.ToKeysym(scancode.Value, mods.Shift);
        if (keysym != 0)
        {
            try
            {
                KeyCaptured?.Invoke(keysym, down);
            }
            catch
            {
                // Swallow without blocking the hook chain.
            }
        }

        return true;
    }

    private void TryRaiseReleaseCapture()
    {
        try
        {
            ReleaseCaptureRequested?.Invoke();
        }
        catch
        {
        }
    }

    private static bool TargetIsForeground(IntPtr targetRoot)
    {
        if (targetRoot == IntPtr.Zero)
        {
            return true;
        }

        var foreground = GetForegroundWindow();
        if (foreground == IntPtr.Zero)
        {
            return false;
        }

        var root = GetAncestor(foreground, GaRoot);
        return root == targetRoot;
    }

    private void UpdateModifierBits(uint vkCode, bool down, bool foreground)
    {
        var (counts, physical) = (_modifierBits & 0xffff, _modifierBits >> 16);
        if (!foreground)
        {
            counts = 0;
        }

        var bit = ModifierBit(vkCode);
        if (bit is null)
        {
            _modifierBits = counts | (physical << 16);
            return;
        }

        if (!down)
        {
            counts &= ~bit.Value;
            physical &= ~bit.Value;
        }
        else
        {
            if ((physical & bit) == 0 && foreground)
            {
                counts |= bit.Value;
            }

            physical |= bit.Value;
        }

        _modifierBits = counts | (physical << 16);
    }

    private static uint? ModifierBit(uint vkCode) =>
        vkCode switch
        {
            VkShift or VkLShift => ModShift,
            VkRShift => ModShift << 8,
            VkControl or VkLControl => ModCtrl,
            VkRControl => ModCtrl << 8,
            VkMenu or VkLMenu => ModAlt,
            VkRMenu => ModAlt << 8,
            VkLWin => ModMeta,
            VkRWin => ModMeta << 8,
            _ => null,
        };

    private static KeyboardModifiers ModifiersFromBits(uint bits)
    {
        var either = bits | (bits >> 8);
        return new KeyboardModifiers(
            shift: (either & ModShift) != 0,
            ctrl: (either & ModCtrl) != 0,
            alt: (either & ModAlt) != 0,
            meta: (either & ModMeta) != 0);
    }

    public void Dispose() => Stop();

    [StructLayout(LayoutKind.Sequential)]
    private struct KbdLlHookStruct
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public UIntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookExW(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern int GetMessageW(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref MSG lpMsg);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessageW(ref MSG lpMsg);

    [DllImport("user32.dll")]
    private static extern bool PostThreadMessageW(uint idThread, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, int gaFlags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int pt_x;
        public int pt_y;
    }
}
