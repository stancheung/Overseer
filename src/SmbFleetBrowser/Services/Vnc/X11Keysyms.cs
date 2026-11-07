using Avalonia.Input;

namespace SmbFleetBrowser.Services.Vnc;

/// <summary>
/// Maps Avalonia keys onto X11 keysyms, the wire format RFB KeyEvent uses. Shifted characters are sent as the
/// shifted keysym (for example 'A' rather than shift+a) which is what mainstream VNC servers expect.
/// </summary>
public static class X11Keysyms
{
    private const uint KsBackspace = 0xFF08;
    private const uint KsTab = 0xFF09;
    private const uint KsReturn = 0xFF0D;
    private const uint KsPause = 0xFF13;
    private const uint KsScrollLock = 0xFF14;
    private const uint KsEscape = 0xFF1B;
    private const uint KsHome = 0xFF50;
    private const uint KsLeft = 0xFF51;
    private const uint KsUp = 0xFF52;
    private const uint KsRight = 0xFF53;
    private const uint KsDown = 0xFF54;
    private const uint KsPageUp = 0xFF55;
    private const uint KsPageDown = 0xFF56;
    private const uint KsEnd = 0xFF57;
    private const uint KsPrintScreen = 0xFF61;
    private const uint KsInsert = 0xFF63;
    private const uint KsMenu = 0xFF67;
    private const uint KsNumLock = 0xFF7F;
    private const uint KsMultiply = 0xFFAA;
    private const uint KsAdd = 0xFFAB;
    private const uint KsSubtract = 0xFFAD;
    private const uint KsDecimal = 0xFFAE;
    private const uint KsDivide = 0xFFAF;
    private const uint KsF1 = 0xFFBE;
    private const uint KsShiftLeft = 0xFFE1;
    private const uint KsShiftRight = 0xFFE2;
    private const uint KsControlLeft = 0xFFE3;
    private const uint KsControlRight = 0xFFE4;
    private const uint KsCapsLock = 0xFFE5;
    private const uint KsAltLeft = 0xFFE9;
    private const uint KsAltRight = 0xFFEA;
    private const uint KsSuperLeft = 0xFFEB;
    private const uint KsSuperRight = 0xFFEC;
    private const uint KsDelete = 0xFFFF;

    /// <summary>Returns 0 when the key has no keysym (the caller should drop the event).</summary>
    public static uint ToKeysym(Key key, KeyModifiers modifiers)
    {
        var shift = modifiers.HasFlag(KeyModifiers.Shift);

        if (key is >= Key.A and <= Key.Z)
        {
            var letter = (uint)('a' + (key - Key.A));
            return shift ? letter - 32 : letter;
        }

        if (key is >= Key.D0 and <= Key.D9)
        {
            var digit = key - Key.D0;
            if (!shift)
            {
                return (uint)('0' + digit);
            }

            return (uint)(digit switch
            {
                0 => 0x29, // )
                1 => 0x21, // !
                2 => 0x40, // @
                3 => 0x23, // #
                4 => 0x24, // $
                5 => 0x25, // %
                6 => 0x5E, // ^
                7 => 0x26, // &
                8 => 0x2A, // *
                _ => 0x28  // (
            });
        }

        if (key is >= Key.NumPad0 and <= Key.NumPad9)
        {
            return (uint)(0xFFB0 + (key - Key.NumPad0));
        }

        if (key is >= Key.F1 and <= Key.F12)
        {
            return KsF1 + (uint)(key - Key.F1);
        }

        return key switch
        {
            Key.Space => 0x20,
            Key.Tab => KsTab,
            Key.Enter => KsReturn,
            Key.Back => KsBackspace,
            Key.Escape => KsEscape,
            Key.Delete => KsDelete,
            Key.Insert => KsInsert,
            Key.Home => KsHome,
            Key.End => KsEnd,
            Key.PageUp => KsPageUp,
            Key.PageDown => KsPageDown,
            Key.Left => KsLeft,
            Key.Up => KsUp,
            Key.Right => KsRight,
            Key.Down => KsDown,

            Key.LeftShift => KsShiftLeft,
            Key.RightShift => KsShiftRight,
            Key.LeftCtrl => KsControlLeft,
            Key.RightCtrl => KsControlRight,
            Key.LeftAlt => KsAltLeft,
            Key.RightAlt => KsAltRight,
            Key.LWin => KsSuperLeft,
            Key.RWin => KsSuperRight,
            Key.CapsLock => KsCapsLock,
            Key.NumLock => KsNumLock,
            Key.Scroll => KsScrollLock,
            Key.Pause => KsPause,
            Key.PrintScreen => KsPrintScreen,
            Key.Apps => KsMenu,

            Key.Multiply => KsMultiply,
            Key.Add => KsAdd,
            Key.Subtract => KsSubtract,
            Key.Decimal => KsDecimal,
            Key.Divide => KsDivide,

            Key.OemComma => (uint)(shift ? 0x3C : 0x2C),       // < ,
            Key.OemPeriod => (uint)(shift ? 0x3E : 0x2E),      // > .
            Key.OemMinus => (uint)(shift ? 0x5F : 0x2D),       // _ -
            Key.OemPlus => (uint)(shift ? 0x2B : 0x3D),        // + =
            Key.OemQuestion => (uint)(shift ? 0x3F : 0x2F),    // ? /
            Key.OemSemicolon => (uint)(shift ? 0x3A : 0x3B),   // : ;
            Key.OemQuotes => (uint)(shift ? 0x22 : 0x27),      // " '
            Key.OemOpenBrackets => (uint)(shift ? 0x7B : 0x5B),  // { [
            Key.OemCloseBrackets => (uint)(shift ? 0x7D : 0x5D), // } ]
            Key.OemPipe => (uint)(shift ? 0x7C : 0x5C),        // | \
            Key.OemTilde => (uint)(shift ? 0x7E : 0x60),       // ~ `
            _ => 0u
        };
    }
}
