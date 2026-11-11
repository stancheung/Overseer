using SmbFleetBrowser.Services.Vnc.Input;
using Xunit;

namespace SmbFleetBrowser.Tests;

public class KeyboardInterceptPolicyTests
{
    [Fact]
    public void Release_hotkey_is_never_intercepted()
    {
        var chord = new KeyboardModifiers(ctrl: true, alt: true, shift: true);
        Assert.False(KeyboardInterceptPolicy.ShouldIntercept(XtScancode.Escape, chord));
    }

    [Fact]
    public void Windows_key_and_Alt_Tab_are_intercepted()
    {
        Assert.True(KeyboardInterceptPolicy.ShouldIntercept(XtScancode.MetaLeft, default));
        Assert.True(KeyboardInterceptPolicy.ShouldIntercept(XtScancode.Tab, new KeyboardModifiers(alt: true)));
    }

    [Fact]
    public void Ordinary_typing_is_not_intercepted()
    {
        Assert.False(KeyboardInterceptPolicy.ShouldIntercept(0x1e, default)); // 'a'
        Assert.False(KeyboardInterceptPolicy.ShouldIntercept(0x2e, new KeyboardModifiers(ctrl: true))); // Ctrl+C scancode
        Assert.False(KeyboardInterceptPolicy.ShouldIntercept(XtScancode.Tab, default));
    }

    [Fact]
    public void Ctrl_Alt_Del_is_not_intercepted()
    {
        var ctrlAlt = new KeyboardModifiers(ctrl: true, alt: true);
        Assert.False(KeyboardInterceptPolicy.ShouldIntercept(XtScancode.Delete, ctrlAlt));
    }

    [Fact]
    public void F10_is_intercepted()
    {
        Assert.True(KeyboardInterceptPolicy.ShouldIntercept(XtScancode.F10, default));
    }

    [Fact]
    public void Held_keyup_is_still_intercepted_after_modifier_release()
    {
        var held = new HeldKeys();
        var alt = new KeyboardModifiers(alt: true);

        Assert.True(KeyboardInterceptPolicy.ShouldInterceptKey(XtScancode.Tab, down: true, alt, held));
        Assert.True(KeyboardInterceptPolicy.ShouldInterceptKey(XtScancode.Tab, down: false, default, held));
    }

    [Fact]
    public void Untracked_keyup_passes_through()
    {
        var held = new HeldKeys();
        Assert.False(KeyboardInterceptPolicy.ShouldInterceptKey(0xcb, down: false, new KeyboardModifiers(ctrl: true), held));
    }

    [Fact]
    public void Clearing_held_keys_stops_swallowing_late_keyups()
    {
        var held = new HeldKeys();
        var alt = new KeyboardModifiers(alt: true);
        Assert.True(KeyboardInterceptPolicy.ShouldInterceptKey(XtScancode.Tab, down: true, alt, held));

        held.Clear();

        Assert.False(KeyboardInterceptPolicy.ShouldInterceptKey(XtScancode.Tab, down: false, default, held));
    }
}
