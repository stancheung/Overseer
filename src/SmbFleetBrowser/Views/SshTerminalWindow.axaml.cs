using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Exclr8.Terminal;
using Exclr8.Terminal.Render;
using SmbFleetBrowser.ViewModels;

namespace SmbFleetBrowser.Views;

public partial class SshTerminalWindow : Window
{
    private SshTerminalViewModel? _vm;

    public SshTerminalWindow()
    {
        InitializeComponent();
        Terminal.ColorScheme = new TerminalTheme
        {
            Background = Colors.Black,
            Foreground = Color.FromRgb(0xCC, 0xCC, 0xCC),
            Cursor = Color.FromRgb(0xCC, 0xCC, 0xCC)
        };
        Terminal.FontFamily = "Cascadia Mono, Consolas, DejaVu Sans Mono, monospace";
        Terminal.FontSize = 14;
        Terminal.PrepareForNewSession();
        Terminal.Input += OnTerminalBytes;
        Terminal.Output += OnTerminalBytes;
        Terminal.Resized += OnTerminalResized;

        Opened += OnOpened;
        Closed += OnClosed;
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_vm is not null)
        {
            _vm.RemoteOutput -= OnRemoteOutput;
        }

        _vm = DataContext as SshTerminalViewModel;
        if (_vm is not null)
        {
            _vm.RemoteOutput += OnRemoteOutput;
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
            Terminal.Focus();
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
        Terminal.Input -= OnTerminalBytes;
        Terminal.Output -= OnTerminalBytes;
        Terminal.Resized -= OnTerminalResized;

        if (_vm is not null)
        {
            _vm.RemoteOutput -= OnRemoteOutput;
            _vm.Dispose();
            _vm = null;
        }
    }

    private void OnRemoteOutput(ReadOnlyMemory<byte> data)
    {
        if (data.IsEmpty)
        {
            return;
        }

        var copy = data.ToArray();
        if (Dispatcher.UIThread.CheckAccess())
        {
            Terminal.Write(copy);
        }
        else
        {
            Dispatcher.UIThread.Post(() => Terminal.Write(copy));
        }
    }

    private void OnTerminalBytes(object? sender, ReadOnlyMemory<byte> data)
    {
        if (_vm is null || data.IsEmpty)
        {
            return;
        }

        try
        {
            _vm.SendRaw(data.Span);
        }
        catch (Exception ex)
        {
            _vm.StatusMessage = $"Send failed: {SshTerminalViewModel.FormatException(ex)}";
        }
    }

    private void OnTerminalResized(object? sender, (int, int) size)
    {
        // Exclr8 reports the cell grid as (columns, rows).
        _vm?.ResizeTerminal(size.Item1, size.Item2);
    }
}
