using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using SmbFleetBrowser.Services;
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
        DataContextChanged += OnDataContextChanged;

        // Tunnel before any child can swallow Enter / Ctrl+C / Ctrl+D (TextBox used to).
        TerminalSurface.AddHandler(KeyDownEvent, OnTerminalKeyDown, RoutingStrategies.Tunnel);
        TerminalSurface.AddHandler(TextInputEvent, OnTerminalTextInput, RoutingStrategies.Tunnel);
        TerminalSurface.PointerPressed += OnTerminalPointerPressed;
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
            TerminalSurface.Focus();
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

    private void OnTerminalPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        TerminalSurface.Focus();
    }

    private void OnTerminalKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not SshTerminalViewModel vm || !vm.IsConnected)
        {
            return;
        }

        var text = SshTerminalKeyMap.MapKey(e.Key, e.KeyModifiers);
        if (text is null)
        {
            return;
        }

        e.Handled = true;
        SendToShell(vm, text);
    }

    private void OnTerminalTextInput(object? sender, TextInputEventArgs e)
    {
        if (DataContext is not SshTerminalViewModel vm || !vm.IsConnected)
        {
            return;
        }

        var text = SshTerminalKeyMap.MapTextInput(e.Text);
        if (text is null)
        {
            return;
        }

        e.Handled = true;
        SendToShell(vm, text);
    }

    private static void SendToShell(SshTerminalViewModel vm, string text)
    {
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
            }
            catch
            {
                // Window may already be closing.
            }
        }, DispatcherPriority.Background);
    }
}
