using Avalonia.Input;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SmbFleetBrowser.Data;
using SmbFleetBrowser.Models;
using SmbFleetBrowser.Services.Vnc;

namespace SmbFleetBrowser.ViewModels;

/// <summary>
/// Drives an RFB session: connects, pumps framebuffer updates onto the UI thread and forwards pointer/keyboard input.
/// </summary>
public partial class VncViewerViewModel : ViewModelBase
{
  private const uint KsControlLeft = 0xFFE3;
  private const uint KsAltLeft = 0xFFE9;
  private const uint KsShiftLeft = 0xFFE1;
  private const uint KsDelete = 0xFFFF;

  private readonly HostRecord _host;
  private RfbClient? _client;
  private CancellationTokenSource? _sessionCts;
  private Task? _pump;

  public VncViewerViewModel(HostRecord host)
  {
    _host = host;
    _sendSystemShortcuts = ViewerSettings.Load().SendSystemShortcuts;
  }

  public string HostLabel => string.IsNullOrWhiteSpace(_host.DisplayName)
      ? $"{_host.IpAddress}:{_host.EffectiveVncPort}"
      : $"{_host.DisplayName} ({_host.IpAddress}:{_host.EffectiveVncPort})";

  public string TargetAddress => _host.IpAddress;
  public int TargetPort => _host.EffectiveVncPort;
  public bool HasVncPassword => !string.IsNullOrEmpty(_host.VncPassword);

  public bool IsKeyboardCaptureSupported { get; } = OperatingSystem.IsWindows();

  public string SendSystemShortcutsTooltip => IsKeyboardCaptureSupported
      ? "Forward Windows, Alt+Tab, and other OS-stolen shortcuts to the remote. Ctrl+Alt+Shift+Esc releases capture. Ctrl+Alt+Del, Win+L, and Ctrl+Shift+Esc cannot be captured — use Send Ctrl+Alt+Del."
      : "System-shortcut capture is available on Windows only.";

  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(IsCaptureBadgeVisible))]
  private string _statusMessage = "Not connected.";

  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(CanArmSystemShortcutCapture))]
  [NotifyPropertyChangedFor(nameof(IsCaptureBadgeVisible))]
  private bool _isConnected;

  [ObservableProperty]
  private bool _isBusy;

  [ObservableProperty]
  private string _serverName = string.Empty;

  [ObservableProperty]
  private int _frameWidth;

  [ObservableProperty]
  private int _frameHeight;

  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(IsCaptureBadgeVisible))]
  private bool _isSystemShortcutCaptureActive;

  [ObservableProperty]
  [NotifyCanExecuteChangedFor(nameof(ToggleSendSystemShortcutsCommand))]
  [NotifyPropertyChangedFor(nameof(CanArmSystemShortcutCapture))]
  private bool _isVncWindowActive;

  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(IsCaptureBadgeVisible))]
  [NotifyCanExecuteChangedFor(nameof(ToggleSendSystemShortcutsCommand))]
  private bool _sendSystemShortcuts;

  public bool CanArmSystemShortcutCapture =>
      IsKeyboardCaptureSupported && SendSystemShortcuts && IsConnected && IsVncWindowActive;

  public bool IsCaptureBadgeVisible =>
      IsKeyboardCaptureSupported && SendSystemShortcuts && IsSystemShortcutCaptureActive;

  public string ResolutionText => FrameWidth == 0 ? "—" : $"{FrameWidth} × {FrameHeight}";

  /// <summary>Raw BGRX pixels straight from the RFB client (stable while the pump waits for the next update).</summary>
  public byte[] Framebuffer => _client?.Framebuffer ?? [];

  public bool HasFrame => FrameWidth > 0 && FrameHeight > 0;

  /// <summary>Raised on the UI thread after each framebuffer update has been applied.</summary>
  public event Action? FrameReady;

  /// <summary>Signaled when capture should start or stop according to connection and window focus.</summary>
  public event Action? CaptureArmingChanged;

  partial void OnFrameWidthChanged(int value) => OnPropertyChanged(nameof(ResolutionText));

  partial void OnFrameHeightChanged(int value) => OnPropertyChanged(nameof(ResolutionText));

  partial void OnIsConnectedChanged(bool value)
  {
    OnPropertyChanged(nameof(HasFrame));
    OnPropertyChanged(nameof(CanArmSystemShortcutCapture));
    SwitchMonitorCommand.NotifyCanExecuteChanged();
    SendCtrlAltDelCommand.NotifyCanExecuteChanged();
    ToggleSendSystemShortcutsCommand.NotifyCanExecuteChanged();
    NotifyCaptureArming();
  }

  partial void OnIsBusyChanged(bool value)
  {
    SwitchMonitorCommand.NotifyCanExecuteChanged();
    SendCtrlAltDelCommand.NotifyCanExecuteChanged();
  }

  partial void OnSendSystemShortcutsChanged(bool value)
  {
    PersistSendSystemShortcuts(value);
    NotifyCaptureArming();
  }

  partial void OnIsVncWindowActiveChanged(bool value) => NotifyCaptureArming();

  partial void OnIsSystemShortcutCaptureActiveChanged(bool value) =>
      OnPropertyChanged(nameof(IsCaptureBadgeVisible));

  private static void PersistSendSystemShortcuts(bool enabled)
  {
    var settings = ViewerSettings.Load();
    settings.SendSystemShortcuts = enabled;
    settings.Save();
  }

  public void NotifyVncWindowActive(bool active)
  {
    if (IsVncWindowActive == active)
    {
      return;
    }

    IsVncWindowActive = active;
  }

  public void NotifyCaptureHookActive(bool active)
  {
    if (IsSystemShortcutCaptureActive == active)
    {
      return;
    }

    IsSystemShortcutCaptureActive = active;
  }

  private void NotifyCaptureArming() => CaptureArmingChanged?.Invoke();

  [RelayCommand(CanExecute = nameof(CanToggleSendSystemShortcuts))]
  private void ToggleSendSystemShortcuts()
  {
    SendSystemShortcuts = !SendSystemShortcuts;
  }

  private bool CanToggleSendSystemShortcuts() => IsKeyboardCaptureSupported;

  [RelayCommand]
  private async Task ConnectAsync()
  {
    if (IsConnected || IsBusy)
    {
      return;
    }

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
      NotifyCaptureArming();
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
    }
    catch (Exception ex)
    {
      await Dispatcher.UIThread.InvokeAsync(() =>
      {
        IsConnected = false;
        StatusMessage = ex.Message;
        NotifyCaptureArming();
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

  [RelayCommand(CanExecute = nameof(CanSendCtrlAltDel))]
  private Task SendCtrlAltDelAsync()
  {
    var client = _client;
    if (client is null || !IsConnected)
    {
      return Task.CompletedTask;
    }

    return SafeSend(client, async () =>
    {
      await client.SendKeyAsync(KsControlLeft, pressed: true);
      await client.SendKeyAsync(KsAltLeft, pressed: true);
      await client.SendKeyAsync(KsDelete, pressed: true);
      await client.SendKeyAsync(KsDelete, pressed: false);
      await client.SendKeyAsync(KsAltLeft, pressed: false);
      await client.SendKeyAsync(KsControlLeft, pressed: false);
    });
  }

  private bool CanSendCtrlAltDel() => IsConnected && !IsBusy;

  public void ForceReleaseSystemShortcutCapture()
  {
    if (!SendSystemShortcuts)
    {
      return;
    }

    SendSystemShortcuts = false;
  }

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
      }

      _pump = null;
    }

    IsConnected = false;
    _client?.Dispose();
    _client = null;
    NotifyCaptureArming();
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

    if (IsReleaseHotkey(key, modifiers, pressed))
    {
      ForceReleaseSystemShortcutCapture();
      return;
    }

    var keysym = X11Keysyms.ToKeysym(key, modifiers);
    if (keysym == 0)
    {
      return;
    }

    _ = SafeSend(client, () => client.SendKeyAsync(keysym, pressed));
  }

  public void SendKeysym(uint keysym, bool pressed)
  {
    var client = _client;
    if (client is null || !IsConnected || keysym == 0)
    {
      return;
    }

    _ = SafeSend(client, () => client.SendKeyAsync(keysym, pressed));
  }

  private static bool IsReleaseHotkey(Key key, KeyModifiers modifiers, bool pressed)
  {
    if (!pressed || key != Key.Escape)
    {
      return false;
    }

    return modifiers.HasFlag(KeyModifiers.Control)
        && modifiers.HasFlag(KeyModifiers.Alt)
        && modifiers.HasFlag(KeyModifiers.Shift);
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
        NotifyCaptureArming();
      });
      client.Dispose();
    }
  }
}
