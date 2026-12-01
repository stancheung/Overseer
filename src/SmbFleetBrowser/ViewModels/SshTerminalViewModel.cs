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
/// Connection and I/O failures are caught and shown in-window — they must not take down the app.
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
            StatusMessage = "Connected. Type to interact with the remote shell.";
            StartReadLoop();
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

            var shell = client.CreateShellStream("xterm-256color", 120, 36, 1024, 768, 8192);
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
            AppendOutput($"\n[Overseer] SSH failed: {message}\n");
        }
        catch
        {
            // Last-resort: status fields are enough; never let cleanup crash ConnectAsync.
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

    public void SendInput(string text)
    {
        if (_shell is null || !IsConnected || string.IsNullOrEmpty(text))
        {
            return;
        }

        try
        {
            // Write raw UTF-8 bytes so control chars (ETX/EOT/CR) are not mangled.
            var bytes = Encoding.UTF8.GetBytes(text);
            _shell.Write(bytes, 0, bytes.Length);
            _shell.Flush();
        }
        catch (Exception ex)
        {
            IsConnected = false;
            StatusMessage = $"Send failed: {FormatException(ex)}";
            AppendOutput($"\n[Overseer] Send failed: {FormatException(ex)}\n");
            DisconnectInternal();
        }
    }

    public void Resize(uint columns, uint rows)
    {
        // ShellStream is created with an initial size; many servers still work without a resize ioctl.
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
                        AppendOutput($"\n[Overseer] Read ended: {FormatException(ex)}\n");
                        break;
                    }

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
                AppendOutput($"\n[Overseer] Read ended: {FormatException(ex)}\n");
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
        string snapshot;
        lock (_sync)
        {
            _buffer.Append(text);
            if (_buffer.Length > 400_000)
            {
                _buffer.Remove(0, _buffer.Length - 300_000);
            }

            snapshot = _buffer.ToString();
        }

        void Apply()
        {
            OutputText = snapshot;
            RequestScrollToEnd?.Invoke();
        }

        try
        {
            if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
            {
                Apply();
            }
            else
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(Apply);
            }
        }
        catch
        {
            // Headless tests / teardown may have no dispatcher — still keep the buffer.
            try
            {
                Apply();
            }
            catch
            {
                // ignore
            }
        }
    }

    private static string StripAnsi(string text) => AnsiEscape.Replace(text, string.Empty);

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
