using Avalonia.Input;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SmbFleetBrowser.Models;
using SmbFleetBrowser.Services.Vnc;

namespace SmbFleetBrowser.ViewModels;

/// <summary>
/// Drives an RFB session: connects, pumps framebuffer updates onto the UI thread and forwards pointer/keyboard input.
/// </summary>
public partial class VncViewerViewModel : ViewModelBase
{
    private readonly HostRecord _host;
    private RfbClient? _client;
    private CancellationTokenSource? _sessionCts;
    private Task? _pump;

    public VncViewerViewModel(HostRecord host)
    {
        _host = host;
    }

    public string HostLabel => string.IsNullOrWhiteSpace(_host.DisplayName)
        ? $"{_host.IpAddress}:{_host.EffectiveVncPort}"
        : $"{_host.DisplayName} ({_host.IpAddress}:{_host.EffectiveVncPort})";

    public string TargetAddress => _host.IpAddress;
    public int TargetPort => _host.EffectiveVncPort;
    public bool HasVncPassword => !string.IsNullOrEmpty(_host.VncPassword);

    [ObservableProperty]
    private string _statusMessage = "Not connected.";

    [ObservableProperty]
    private bool _isConnected;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string _serverName = string.Empty;

    [ObservableProperty]
    private int _frameWidth;

    [ObservableProperty]
    private int _frameHeight;

    public string ResolutionText => FrameWidth == 0 ? "—" : $"{FrameWidth} × {FrameHeight}";

    /// <summary>Raw BGRX pixels straight from the RFB client (stable while the pump waits for the next update).</summary>
    public byte[] Framebuffer => _client?.Framebuffer ?? [];

    public bool HasFrame => FrameWidth > 0 && FrameHeight > 0;

    /// <summary>Raised on the UI thread after each framebuffer update has been applied.</summary>
    public event Action? FrameReady;

    partial void OnFrameWidthChanged(int value) => OnPropertyChanged(nameof(ResolutionText));

    partial void OnFrameHeightChanged(int value) => OnPropertyChanged(nameof(ResolutionText));

    partial void OnIsConnectedChanged(bool value)
    {
        OnPropertyChanged(nameof(HasFrame));
        SwitchMonitorCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsBusyChanged(bool value) => SwitchMonitorCommand.NotifyCanExecuteChanged();

    [RelayCommand]
    private async Task ConnectAsync()
    {
        if (IsConnected || IsBusy)
        {
            return;
        }

        // A finished session disposes its client, so each connection gets a fresh one.
        await StopSessionAsync();

        _sessionCts = new CancellationTokenSource();
        var cancellationToken = _sessionCts.Token;

        var client = new RfbClient();
        _client = client;

        IsBusy = true;
        StatusMessage = $"Connecting to {HostLabel}…";

        try
        {
            await Task.Run(
                () => client.ConnectAsync(_host.IpAddress, _host.EffectiveVncPort, _host.VncPassword, cancellationToken),
                cancellationToken);

            FrameWidth = client.Width;
            FrameHeight = client.Height;
            ServerName = string.IsNullOrWhiteSpace(client.ServerName) ? HostLabel : client.ServerName;
            IsConnected = true;

            await client.RequestUpdateAsync(incremental: false, cancellationToken);
            _pump = Task.Run(() => PumpAsync(client, cancellationToken), cancellationToken);

            StatusMessage = $"Connected · {client.Width} × {client.Height} · raw encoding";
        }
        catch (Exception ex)
        {
            IsConnected = false;
            StatusMessage = ex.Message;
            client.Dispose();
            _client = null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task PumpAsync(RfbClient client, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested && IsConnected)
            {
                var sizeBefore = (client.Width, client.Height);
                await client.ReadMessageAsync(cancellationToken);
                var resized = client.Width != sizeBefore.Width || client.Height != sizeBefore.Height;

                // Render before asking for the next update: one frame in flight, and the buffer is never
                // overwritten while the UI thread is copying it.
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (resized)
                    {
                        FrameWidth = client.Width;
                        FrameHeight = client.Height;
                    }

                    FrameReady?.Invoke();
                });

                await client.RequestUpdateAsync(incremental: !resized, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Window closed or disconnect requested.
        }
        catch (Exception ex)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                IsConnected = false;
                StatusMessage = ex.Message;
            });
        }
    }

    [RelayCommand]
    private Task DisconnectAsync()
    {
        StatusMessage = "Disconnected.";
        return StopSessionAsync();
    }

    [RelayCommand(CanExecute = nameof(CanSwitchMonitor))]
    private Task SwitchMonitorAsync()
    {
        var client = _client;
        if (client is null || !IsConnected)
        {
            return Task.CompletedTask;
        }

        return SafeSend(client, async () =>
        {
            try
            {
                await client.SendUltraVncSwitchMonitorAsync();
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    StatusMessage = "Requested monitor switch (UltraVNC SetSW)…";
                });
            }
            catch (Exception ex) when (ex is not RfbException)
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    StatusMessage = "Switch monitor is not supported by this VNC server.";
                });
            }
        });
    }

    private bool CanSwitchMonitor() => IsConnected && !IsBusy;

    public async Task StopSessionAsync()
    {
        _sessionCts?.Cancel();

        if (_pump is not null)
        {
            try
            {
                await _pump;
            }
            catch
            {
                // The pump reports its own errors.
            }

            _pump = null;
        }

        IsConnected = false;
        _client?.Dispose();
        _client = null;
    }

    public void SendPointer(int x, int y, int buttonMask)
    {
        var client = _client;
        if (client is null || !IsConnected)
        {
            return;
        }

        _ = SafeSend(client, () => client.SendPointerAsync(x, y, buttonMask));
    }

    public void SendWheel(int x, int y, bool up)
    {
        var client = _client;
        if (client is null || !IsConnected)
        {
            return;
        }

        var mask = up ? 8 : 16;
        _ = SafeSend(client, async () =>
        {
            await client.SendPointerAsync(x, y, mask);
            await client.SendPointerAsync(x, y, 0);
        });
    }

    public void SendKey(Key key, bool pressed, KeyModifiers modifiers)
    {
        var client = _client;
        if (client is null || !IsConnected)
        {
            return;
        }

        var keysym = X11Keysyms.ToKeysym(key, modifiers);
        if (keysym == 0)
        {
            return;
        }

        _ = SafeSend(client, () => client.SendKeyAsync(keysym, pressed));
    }

    private async Task SafeSend(RfbClient client, Func<Task> send)
    {
        try
        {
            await send();
        }
        catch (RfbException ex)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                IsConnected = false;
                StatusMessage = ex.Message;
            });
            client.Dispose();
        }
    }
}
