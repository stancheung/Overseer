using Avalonia.Input;

namespace SmbFleetBrowser.Services;

/// <summary>
/// Maps Avalonia key events to bytes/sequences a remote PTY expects.
/// Kept UI-framework-light so unit tests can cover Enter / Ctrl+C / Ctrl+D without a window.
/// </summary>
public static class SshTerminalKeyMap
{
    /// <summary>
    /// Maps special keys and control chords. Printable characters should come from
    /// <see cref="TextInput"/> instead so IME composition is preserved.
    /// </summary>
    public static string? MapKey(Key key, KeyModifiers modifiers)
    {
        var ctrl = modifiers.HasFlag(KeyModifiers.Control);
        var alt = modifiers.HasFlag(KeyModifiers.Alt);
        var meta = modifiers.HasFlag(KeyModifiers.Meta);

        if (ctrl && !alt && !meta)
        {
            return key switch
            {
                Key.C => "\x03",
                Key.D => "\x04",
                Key.L => "\x0c",
                Key.U => "\x15",
                Key.W => "\x17",
                Key.Z => "\x1a",
                Key.Back => "\x7f",
                Key.H => "\x08",
                _ => null
            };
        }

        if (alt || meta)
        {
            return null;
        }

        return key switch
        {
            // PTY Enter is carriage return, not LF.
            Key.Enter => "\r",
            Key.Back => "\x7f",
            Key.Tab => "\t",
            Key.Escape => "\x1b",
            Key.Up => "\x1b[A",
            Key.Down => "\x1b[B",
            Key.Right => "\x1b[C",
            Key.Left => "\x1b[D",
            Key.Home => "\x1b[H",
            Key.End => "\x1b[F",
            Key.Delete => "\x1b[3~",
            Key.Insert => "\x1b[2~",
            Key.PageUp => "\x1b[5~",
            Key.PageDown => "\x1b[6~",
            Key.F1 => "\x1bOP",
            Key.F2 => "\x1bOQ",
            Key.F3 => "\x1bOR",
            Key.F4 => "\x1bOS",
            Key.F5 => "\x1b[15~",
            Key.F6 => "\x1b[17~",
            Key.F7 => "\x1b[18~",
            Key.F8 => "\x1b[19~",
            Key.F9 => "\x1b[20~",
            Key.F10 => "\x1b[21~",
            Key.F11 => "\x1b[23~",
            Key.F12 => "\x1b[24~",
            _ => null
        };
    }

    /// <summary>
    /// Accepts TextInput text for the shell. Drops empty / control-only payloads
    /// (those are owned by <see cref="MapKey"/>).
    /// </summary>
    public static string? MapTextInput(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        // Ignore lone control chars that may arrive via TextInput on some platforms.
        if (text.Length == 1 && char.IsControl(text[0]) && text[0] != '\t')
        {
            return null;
        }

        return text;
    }
}
