namespace SmbFleetBrowser.Services.Vnc.Input;

/// <summary>
/// Decides which key events a low-level Windows hook should swallow and forward to the remote.
/// Only OS-stolen shortcuts are taken; ordinary typing stays on the Avalonia KeyDown/KeyUp path.
/// </summary>
public static class KeyboardInterceptPolicy
{
    public static bool ShouldIntercept(uint scancode, KeyboardModifiers mods)
    {
        if (mods.IsReleaseHotkey(scancode))
        {
            return false;
        }

        return InterceptWindows(scancode, mods);
    }

    public static bool ShouldInterceptKey(
        uint scancode,
        bool down,
        KeyboardModifiers mods,
        HeldKeys held)
    {
        if (!down)
        {
            return held.TryRemove(scancode);
        }

        var intercept = ShouldIntercept(scancode, mods);
        if (intercept)
        {
            held.Add(scancode);
        }

        return intercept;
    }

    private static bool InterceptWindows(uint scancode, KeyboardModifiers mods)
    {
        if (scancode is XtScancode.MetaLeft or XtScancode.MetaRight)
        {
            return true;
        }

        if (IsModifier(scancode))
        {
            return false;
        }

        if (mods.Meta)
        {
            return true;
        }

        if (mods.Alt && scancode is XtScancode.Tab or XtScancode.Escape or XtScancode.Space or XtScancode.F4)
        {
            return true;
        }

        if (mods.Ctrl && scancode == XtScancode.Escape)
        {
            return true;
        }

        return scancode == XtScancode.F10;
    }

    public static bool IsModifier(uint scancode) =>
        scancode is XtScancode.ControlLeft or XtScancode.ControlRight
            or XtScancode.ShiftLeft or XtScancode.ShiftRight
            or XtScancode.AltLeft or XtScancode.AltRight
            or XtScancode.MetaLeft or XtScancode.MetaRight
            or XtScancode.CapsLock;
}
