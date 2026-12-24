using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using Overseer.Models;
using Overseer.Services;
using Renci.SshNet;

namespace Overseer.Monitor;

public interface IFleetProbeRunner
{
    Task<ProbePayload> ProbeAsync(HostRecord host, FleetSettings settings, CancellationToken cancellationToken);
    Task<byte[]?> FetchLhmAsync(string host, bool local, CancellationToken cancellationToken);
}

/// <summary>
/// Runs the embedded PowerShell probe over SSH stdin (<c>powershell -Command -</c>),
/// never <c>-EncodedCommand</c>. Local mode runs the same script on this machine.
/// </summary>
public sealed class FleetProbeRunner : IFleetProbeRunner
{
    public const string ProbeCommand = "powershell -NoProfile -ExecutionPolicy Bypass -Command -";

    private static readonly HttpClient LhmHttp = CreateLhmClient();
    private static readonly Lazy<string> Script = new(LoadScript);

    public async Task<ProbePayload> ProbeAsync(HostRecord host, FleetSettings settings, CancellationToken cancellationToken)
    {
        if (settings.LocalMode)
        {
            return await RunLocalAsync(cancellationToken).ConfigureAwait(false);
        }

        return await RunSshAsync(host, settings, cancellationToken).ConfigureAwait(false);
    }

    public async Task<byte[]?> FetchLhmAsync(string host, bool local, CancellationToken cancellationToken)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(LhmParser.Timeout);
            using var response = await LhmHttp.GetAsync(LhmParser.Url(host, local), cts.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var bytes = await response.Content.ReadAsByteArrayAsync(cts.Token).ConfigureAwait(false);
            return bytes.Length > 8 << 20 ? bytes[..(8 << 20)] : bytes;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<ProbePayload> RunSshAsync(HostRecord host, FleetSettings settings, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var client = SshSessionFactory.CreateClient(host);
        SshCommand? command = null;
        using var cancel = cancellationToken.Register(() =>
        {
            try
            {
                client.Disconnect();
            }
            catch
            {
                // Closing the monitor should abort the probe; a disconnect race is fine.
            }

            try
            {
                // Connect() ignores Disconnect during the handshake, so dispose to close the socket.
                client.Dispose();
            }
            catch
            {
                // Dispose after a cancelled connect is best-effort.
            }
        });
        try
        {
            client.ConnectionInfo.Timeout = TimeSpan.FromSeconds(settings.TimeoutSec);
            await client.ConnectAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return await Task.Run(() =>
            {
                command = client.CreateCommand(ProbeCommand);
                command.CommandTimeout = TimeSpan.FromSeconds(Math.Max(settings.TimeoutSec + 90, 90));
                var async = command.BeginExecute();
                using (var stdin = command.CreateInputStream())
                using (var writer = new StreamWriter(stdin, new UTF8Encoding(false)))
                {
                    writer.Write(Script.Value);
                    writer.Flush();
                }

                WaitForExecute(async, cancellationToken);
                command.EndExecute(async);
                cancellationToken.ThrowIfCancellationRequested();
                return ParseOutput(command.Result, command.Error, host.IpAddress);
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }
        finally
        {
            command?.Dispose();
        }
    }

    private static void WaitForExecute(IAsyncResult async, CancellationToken cancellationToken)
    {
        while (!async.IsCompleted)
        {
            cancellationToken.ThrowIfCancellationRequested();
            async.AsyncWaitHandle.WaitOne(TimeSpan.FromMilliseconds(50));
        }

        cancellationToken.ThrowIfCancellationRequested();
    }

    private static async Task<ProbePayload> RunLocalAsync(CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo
        {
            FileName = OperatingSystem.IsWindows() ? "powershell" : "pwsh",
            Arguments = "-NoProfile -ExecutionPolicy Bypass -Command -",
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using var process = new Process { StartInfo = psi };
        if (!process.Start())
        {
            throw new InvalidOperationException("Could not start the local PowerShell probe.");
        }

        await using var cancel = cancellationToken.Register(() =>
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch
            {
                // The process may already have exited.
            }
        });

        await process.StandardInput.WriteAsync(Script.Value.AsMemory(), cancellationToken).ConfigureAwait(false);
        process.StandardInput.Close();
        var stdout = await process.StandardOutput.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        var stderr = await process.StandardError.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        return ParseOutput(stdout, stderr, "localhost");
    }

    private static ProbePayload ParseOutput(string stdout, string stderr, string address)
    {
        var line = ProbeJson.LastJsonLine(stdout);
        if (line is null)
        {
            var msg = string.IsNullOrWhiteSpace(stderr) ? stdout.Trim() : stderr.Trim();
            if (msg.Length > 220)
            {
                msg = msg[..220];
            }

            throw new InvalidOperationException($"no JSON from {address}. {msg}");
        }

        var payload = ProbeJson.Parse(line);
        if (!payload.Ok)
        {
            throw new InvalidOperationException($"{address}: {(string.IsNullOrWhiteSpace(payload.Error) ? "probe reported failure" : payload.Error)}");
        }

        return payload;
    }

    private static string LoadScript()
    {
        var asm = typeof(FleetProbeRunner).Assembly;
        using var stream = asm.GetManifestResourceStream("Overseer.Assets.fleet-probe.ps1")
                           ?? throw new InvalidOperationException("Embedded fleet-probe.ps1 is missing.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static HttpClient CreateLhmClient()
    {
        var handler = new HttpClientHandler { UseProxy = false, Proxy = null };
        var client = new HttpClient(handler) { Timeout = LhmParser.Timeout };
        client.DefaultRequestHeaders.CacheControl = new CacheControlHeaderValue { NoCache = true };
        return client;
    }
}
