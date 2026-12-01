using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using SmbFleetBrowser.ViewModels;

namespace SmbFleetBrowser.Views;

public partial class SshTerminalWindow : Window
{
    private SshTerminalViewModel? _vm;

    public SshTerminalWindow()
    {
        InitializeComponent();
        Opened += OnOpened;
        Closed += OnClosed;
        KeyDown += OnWindowKeyDown;
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_vm is not null)
        {
            _vm.RequestScrollToEnd -= ScrollToEnd;
        }

        _vm = DataContext as SshTerminalViewModel;
        if (_vm is not null)
        {
            _vm.RequestScrollToEnd += ScrollToEnd;
        }
    }

    private async void OnOpened(object? sender, EventArgs e)
    {
        // async void: every failure path must be caught or Avalonia can terminate the process.
        try
        {
            if (DataContext is not SshTerminalViewModel vm)
            {
                return;
            }

            await vm.ConnectCommand.ExecuteAsync(null);
            OutputBox.Focus();
        }
        catch (Exception ex)
        {
            if (DataContext is SshTerminalViewModel vm)
            {
                vm.StatusMessage = $"SSH failed: {SshTerminalViewModel.FormatException(ex)}";
            }
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        if (_vm is not null)
        {
            _vm.RequestScrollToEnd -= ScrollToEnd;
            _vm.Dispose();
            _vm = null;
        }
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not SshTerminalViewModel vm || !vm.IsConnected)
        {
            return;
        }

        var text = KeyToShellText(e);
        if (text is null)
        {
            return;
        }

        e.Handled = true;
        try
        {
            vm.SendInput(text);
        }
        catch (Exception ex)
        {
            vm.StatusMessage = $"Send failed: {SshTerminalViewModel.FormatException(ex)}";
        }
    }

    private void ScrollToEnd()
    {
        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                OutputScroller.ScrollToEnd();
                OutputBox.CaretIndex = OutputBox.Text?.Length ?? 0;
            }
            catch
            {
                // Window may already be closing.
            }
        }, DispatcherPriority.Background);
    }

    private static string? KeyToShellText(KeyEventArgs e)
    {
        var modifiers = e.KeyModifiers;
        var ctrl = modifiers.HasFlag(KeyModifiers.Control);
        var alt = modifiers.HasFlag(KeyModifiers.Alt);
        var meta = modifiers.HasFlag(KeyModifiers.Meta);

        if (ctrl && !alt && !meta)
        {
            return e.Key switch
            {
                Key.C => "\x03",
                Key.D => "\x04",
                Key.L => "\x0c",
                Key.U => "\x15",
                Key.W => "\x17",
                Key.Z => "\x1a",
                _ => null
            };
        }

        if (modifiers.HasFlag(KeyModifiers.Alt) || modifiers.HasFlag(KeyModifiers.Meta))
        {
            return null;
        }

        return e.Key switch
        {
            Key.Enter => "\r",
            Key.Back => "\b",
            Key.Tab => "\t",
            Key.Escape => "\x1b",
            Key.Up => "\x1b[A",
            Key.Down => "\x1b[B",
            Key.Right => "\x1b[C",
            Key.Left => "\x1b[D",
            Key.Home => "\x1b[H",
            Key.End => "\x1b[F",
            Key.Delete => "\x1b[3~",
            Key.Space => " ",
            _ => e.KeySymbol is { Length: > 0 } symbol ? symbol : null
        };
    }
}
