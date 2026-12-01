using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Renci.SshNet;
using SmbFleetBrowser.Models;
using SmbFleetBrowser.Services;

namespace SmbFleetBrowser.ViewModels;

/// <summary>
/// Interactive SSH shell for a fleet host. Screen rendering is owned by the terminal
/// control in the window (a real VT emulator). This type only owns the SSH session:
/// raw PTY bytes in, raw keystroke bytes out, and window-size updates.
/// Connection and I/O failures are caught and shown in-window — they must not take down the app.
/// </summary>
public partial class SshTerminalViewModel : ViewModelBase, IDisposable
{
    private readonly HostRecord _host;
    private SshClient? _client;
    private ShellStream? _shell;
    private CancellationTokenSource? _readCts;
    private readonly object _sync = new();
    private int _columns = 120;
    private int _rows = 36;

    public SshTerminalViewModel(HostRecord host)
    {
        _host = host;
        HostLabel = string.IsNullOrWhiteSpace(host.DisplayName)
            ? $"{host.EffectiveSshUsername}@{host.IpAddress}:{host.EffectiveSshPort}"
            : $"{host.DisplayName} — {host.EffectiveSshUsername}@{host.IpAddress}:{host.EffectiveSshPort}";
    }

    public string HostLabel { get; }

    /// <summary>Raw bytes from the remote PTY. The terminal emulator consumes these.</summary>
    public event Action<ReadOnlyMemory<byte>>? RemoteOutput;

    [ObservableProperty]
    private string _statusMessage = "Connecting…";

    [ObservableProperty]
    private bool _isConnected;

    [ObservableProperty]
    private bool _isBusy = true;

    [RelayCommand]
    private async Task ConnectAsync()
    {
        IsBusy = true;
        IsConnected = false;
        StatusMessage = $"Connecting to {_host.IpAddress}:{_host.EffectiveSshPort}…";

        try
        {
            var reachable = await TcpPortProbe.IsPortOpenAsync(_host.IpAddress, _host.EffectiveSshPort, timeoutMs: 3000)
                .ConfigureAwait(true);
            if (!reachable)
            {
                FailConnection($"{_host.IpAddress} is down. TCP port {_host.EffectiveSshPort} did not respond.");
                return;
            }

            await Task.Run(ConnectCore).ConfigureAwait(true);

            IsConnected = true;
            IsBusy = false;
            StatusMessage = "Connected.";
            StartReadLoop();
            TryApplyWindowSize();
        }
        catch (Exception ex)
        {
            // Never rethrow — RelayCommand / async void window open must not crash the process.
            FailConnection(FormatException(ex));
        }
    }

    private void ConnectCore()
    {
        DisconnectInternal();

        var client = SshSessionFactory.CreateClient(_host);
        try
        {
            client.Connect();
            if (!client.IsConnected)
            {
                throw new IOException("SSH connected but the client reported it was not connected.");
            }

            int columns;
            int rows;
            lock (_sync)
            {
                columns = Math.Max(_columns, 20);
                rows = Math.Max(_rows, 5);
            }

            var shell = client.CreateShellStream("xterm-256color", (uint)columns, (uint)rows, 0, 0, 8192);
            _client = client;
            _shell = shell;
        }
        catch
        {
            try
            {
                client.Dispose();
            }
            catch
            {
                // ignore dispose races after a failed handshake
            }

            _client = null;
            _shell = null;
            throw;
        }
    }

    private void FailConnection(string message)
    {
        try
        {
            DisconnectInternal();
            IsBusy = false;
            IsConnected = false;
            StatusMessage = $"SSH failed: {message}";
            EmitLocal($"\r\n[Overseer] SSH failed: {message}\r\n");
        }
        catch
        {
            try
            {
                IsBusy = false;
                IsConnected = false;
                StatusMessage = $"SSH failed: {message}";
            }
            catch
            {
                // ignore
            }
        }
    }

    public void SendText(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        SendRaw(Encoding.UTF8.GetBytes(text));
    }

    public void SendRaw(ReadOnlySpan<byte> data)
    {
        if (_shell is null || !IsConnected || data.IsEmpty)
        {
            return;
        }

        try
        {
            var copy = data.ToArray();
            _shell.Write(copy, 0, copy.Length);
            _shell.Flush();
        }
        catch (Exception ex)
        {
            IsConnected = false;
            StatusMessage = $"Send failed: {FormatException(ex)}";
            EmitLocal($"\r\n[Overseer] Send failed: {FormatException(ex)}\r\n");
            DisconnectInternal();
        }
    }

    /// <summary>
    /// Records the emulator's cell grid and tells the remote PTY (SIGWINCH / window-change).
    /// Safe to call before the session exists; the size is applied once the shell is up.
    /// </summary>
    public void ResizeTerminal(int columns, int rows)
    {
        if (columns < 2 || rows < 2)
        {
            return;
        }

        lock (_sync)
        {
            _columns = columns;
            _rows = rows;
        }

        TryApplyWindowSize();
    }

    private void TryApplyWindowSize()
    {
        ShellStream? shell;
        int columns;
        int rows;
        lock (_sync)
        {
            shell = _shell;
            columns = _columns;
            rows = _rows;
        }

        if (shell is null)
        {
            return;
        }

        try
        {
            shell.ChangeWindowSize((uint)columns, (uint)rows, 0, 0);
        }
        catch
        {
            // Resize after disconnect is harmless.
        }
    }

    [RelayCommand]
    private void Disconnect()
    {
        DisconnectInternal();
        IsConnected = false;
        IsBusy = false;
        StatusMessage = "Disconnected.";
        EmitLocal("\r\n[Overseer] Session closed.\r\n");
    }

    public void Dispose()
    {
        DisconnectInternal();
        GC.SuppressFinalize(this);
    }

    private void StartReadLoop()
    {
        _readCts = new CancellationTokenSource();
        var token = _readCts.Token;
        var shell = _shell;
        if (shell is null)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            var buffer = new byte[8192];
            try
            {
                while (!token.IsCancellationRequested)
                {
                    int read;
                    try
                    {
                        if (!shell.CanRead)
                        {
                            break;
                        }

                        read = await shell.ReadAsync(buffer.AsMemory(0, buffer.Length), token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        EmitLocal($"\r\n[Overseer] Read ended: {FormatException(ex)}\r\n");
                        break;
                    }

                    if (read <= 0)
                    {
                        await Task.Delay(20, token).ConfigureAwait(false);
                        continue;
                    }

                    var chunk = new byte[read];
                    Buffer.BlockCopy(buffer, 0, chunk, 0, read);
                    try
                    {
                        RemoteOutput?.Invoke(chunk);
                    }
                    catch
                    {
                        // The window may be closing.
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Expected on close.
            }
            catch (Exception ex)
            {
                EmitLocal($"\r\n[Overseer] Read ended: {FormatException(ex)}\r\n");
            }
            finally
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (IsConnected)
                    {
                        IsConnected = false;
                        StatusMessage = "Remote closed the session.";
                    }
                });
            }
        }, token);
    }

    private void EmitLocal(string text)
    {
        try
        {
            RemoteOutput?.Invoke(Encoding.UTF8.GetBytes(text));
        }
        catch
        {
            // No terminal attached, or it is already gone.
        }
    }

    internal static string FormatException(Exception ex)
    {
        if (ex is AggregateException aggregate)
        {
            var inner = aggregate.Flatten().InnerExceptions.FirstOrDefault() ?? aggregate;
            return string.IsNullOrWhiteSpace(inner.Message) ? inner.GetType().Name : inner.Message;
        }

        var current = ex;
        while (current.InnerException is not null && string.IsNullOrWhiteSpace(current.Message))
        {
            current = current.InnerException;
        }

        return string.IsNullOrWhiteSpace(current.Message) ? current.GetType().Name : current.Message;
    }

    private void DisconnectInternal()
    {
        try
        {
            _readCts?.Cancel();
        }
        catch
        {
            // ignore
        }

        try
        {
            _readCts?.Dispose();
        }
        catch
        {
            // ignore
        }

        _readCts = null;

        try
        {
            _shell?.Dispose();
        }
        catch
        {
            // ignore
        }

        _shell = null;

        try
        {
            if (_client?.IsConnected == true)
            {
                _client.Disconnect();
            }
        }
        catch
        {
            // ignore
        }

        try
        {
            _client?.Dispose();
        }
        catch
        {
            // ignore
        }

        _client = null;
    }
}
