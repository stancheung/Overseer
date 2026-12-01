using System.Text;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Renci.SshNet;
using SmbFleetBrowser.Models;
using SmbFleetBrowser.Services;

namespace SmbFleetBrowser.ViewModels;

/// <summary>
/// Interactive SSH shell for a fleet host. Output is shown as plain text with common
/// ANSI escape sequences stripped so the window stays readable without a full VT emulator.
/// </summary>
public partial class SshTerminalViewModel : ViewModelBase, IDisposable
{
    private static readonly Regex AnsiEscape = new(@"\x1B(?:[@-Z\\-_]|\[[0-?]*[ -/]*[@-~]|\][^\x07]*(?:\x07|\x1B\\))", RegexOptions.Compiled);

    private readonly HostRecord _host;
    private SshClient? _client;
    private ShellStream? _shell;
    private CancellationTokenSource? _readCts;
    private readonly StringBuilder _buffer = new();
    private readonly object _sync = new();

    public SshTerminalViewModel(HostRecord host)
    {
        _host = host;
        HostLabel = string.IsNullOrWhiteSpace(host.DisplayName)
            ? $"{host.EffectiveSshUsername}@{host.IpAddress}:{host.EffectiveSshPort}"
            : $"{host.DisplayName} — {host.EffectiveSshUsername}@{host.IpAddress}:{host.EffectiveSshPort}";
    }

    public string HostLabel { get; }

    [ObservableProperty]
    private string _outputText = string.Empty;

    [ObservableProperty]
    private string _statusMessage = "Connecting…";

    [ObservableProperty]
    private bool _isConnected;

    [ObservableProperty]
    private bool _isBusy = true;

    public event Action? RequestScrollToEnd;

    [RelayCommand]
    private async Task ConnectAsync()
    {
        IsBusy = true;
        StatusMessage = $"Connecting to {_host.IpAddress}:{_host.EffectiveSshPort}…";

        try
        {
            var reachable = await TcpPortProbe.IsPortOpenAsync(_host.IpAddress, _host.EffectiveSshPort, timeoutMs: 3000)
                .ConfigureAwait(true);
            if (!reachable)
            {
                throw new IOException($"{_host.IpAddress} is down. TCP port {_host.EffectiveSshPort} did not respond.");
            }

            await Task.Run(() =>
            {
                var client = SshSessionFactory.CreateClient(_host);
                client.Connect();
                var shell = client.CreateShellStream("xterm-256color", 120, 36, 1024, 768, 8192);
                _client = client;
                _shell = shell;
            }).ConfigureAwait(true);

            IsConnected = true;
            IsBusy = false;
            StatusMessage = "Connected. Type to interact with the remote shell.";
            StartReadLoop();
        }
        catch (Exception ex)
        {
            DisconnectInternal();
            IsBusy = false;
            IsConnected = false;
            StatusMessage = $"SSH failed: {ex.Message}";
            AppendOutput($"\n[Overseer] {ex.Message}\n");
        }
    }

    public void SendInput(string text)
    {
        if (_shell is null || !IsConnected || string.IsNullOrEmpty(text))
        {
            return;
        }

        try
        {
            _shell.Write(text);
            _shell.Flush();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Send failed: {ex.Message}";
        }
    }

    public void Resize(uint columns, uint rows)
    {
        // ShellStream is created with an initial size; many servers still work without a resize ioctl.
        // Keep the method for future PTY resize wiring without changing the public window API.
        _ = columns;
        _ = rows;
    }

    [RelayCommand]
    private void Disconnect()
    {
        DisconnectInternal();
        IsConnected = false;
        IsBusy = false;
        StatusMessage = "Disconnected.";
        AppendOutput("\n[Overseer] Session closed.\n");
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
            var buffer = new byte[4096];
            try
            {
                while (!token.IsCancellationRequested && shell.CanRead)
                {
                    var read = await shell.ReadAsync(buffer.AsMemory(0, buffer.Length), token).ConfigureAwait(false);
                    if (read <= 0)
                    {
                        await Task.Delay(20, token).ConfigureAwait(false);
                        continue;
                    }

                    var chunk = Encoding.UTF8.GetString(buffer, 0, read);
                    AppendOutput(StripAnsi(chunk));
                }
            }
            catch (OperationCanceledException)
            {
                // Expected on close.
            }
            catch (Exception ex)
            {
                AppendOutput($"\n[Overseer] Read ended: {ex.Message}\n");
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

    private void AppendOutput(string text)
    {
        lock (_sync)
        {
            _buffer.Append(text);
            if (_buffer.Length > 400_000)
            {
                _buffer.Remove(0, _buffer.Length - 300_000);
            }

            var snapshot = _buffer.ToString();
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                OutputText = snapshot;
                RequestScrollToEnd?.Invoke();
            });
        }
    }

    private static string StripAnsi(string text) => AnsiEscape.Replace(text, string.Empty);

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

        _readCts?.Dispose();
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

        _client?.Dispose();
        _client = null;
    }
}
