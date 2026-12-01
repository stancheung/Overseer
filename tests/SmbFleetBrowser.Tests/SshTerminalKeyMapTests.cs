using Avalonia.Input;
using SmbFleetBrowser.Services;
using Xunit;

namespace SmbFleetBrowser.Tests;

public class SshTerminalKeyMapTests
{
    [Fact]
    public void Enter_maps_to_carriage_return()
    {
        Assert.Equal("\r", SshTerminalKeyMap.MapKey(Key.Enter, KeyModifiers.None));
    }

    [Fact]
    public void Ctrl_C_maps_to_ETX()
    {
        Assert.Equal("\x03", SshTerminalKeyMap.MapKey(Key.C, KeyModifiers.Control));
    }

    [Fact]
    public void Ctrl_D_maps_to_EOT()
    {
        Assert.Equal("\x04", SshTerminalKeyMap.MapKey(Key.D, KeyModifiers.Control));
    }

    [Fact]
    public void Plain_letter_keys_are_left_to_TextInput()
    {
        Assert.Null(SshTerminalKeyMap.MapKey(Key.A, KeyModifiers.None));
        Assert.Null(SshTerminalKeyMap.MapKey(Key.C, KeyModifiers.None));
    }

    [Fact]
    public void TextInput_passes_printable_text()
    {
        Assert.Equal("ls", SshTerminalKeyMap.MapTextInput("ls"));
        Assert.Equal(" ", SshTerminalKeyMap.MapTextInput(" "));
    }

    [Fact]
    public void TextInput_drops_control_chars()
    {
        Assert.Null(SshTerminalKeyMap.MapTextInput("\r"));
        Assert.Null(SshTerminalKeyMap.MapTextInput("\x03"));
        Assert.Null(SshTerminalKeyMap.MapTextInput(string.Empty));
        Assert.Null(SshTerminalKeyMap.MapTextInput(null));
    }

    [Fact]
    public void Arrow_keys_map_to_ansi_sequences()
    {
        Assert.Equal("\x1b[A", SshTerminalKeyMap.MapKey(Key.Up, KeyModifiers.None));
        Assert.Equal("\x1b[B", SshTerminalKeyMap.MapKey(Key.Down, KeyModifiers.None));
        Assert.Equal("\x1b[C", SshTerminalKeyMap.MapKey(Key.Right, KeyModifiers.None));
        Assert.Equal("\x1b[D", SshTerminalKeyMap.MapKey(Key.Left, KeyModifiers.None));
    }

    [Fact]
    public void Backspace_maps_to_DEL()
    {
        Assert.Equal("\x7f", SshTerminalKeyMap.MapKey(Key.Back, KeyModifiers.None));
    }
}
