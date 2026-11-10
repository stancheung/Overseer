namespace SmbFleetBrowser.Services.Vnc.Input;

public readonly struct KeyboardModifiers(
    bool shift = false,
    bool ctrl = false,
    bool alt = false,
    bool meta = false)
{
    public bool Shift { get; } = shift;
    public bool Ctrl { get; } = ctrl;
    public bool Alt { get; } = alt;
    public bool Meta { get; } = meta;

    public bool IsReleaseHotkey(uint scancode) =>
        Ctrl && Alt && Shift && scancode == XtScancode.Escape;
}
