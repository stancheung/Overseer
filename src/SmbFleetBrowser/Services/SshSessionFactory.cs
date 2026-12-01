using Renci.SshNet;
using Renci.SshNet.Common;
using SmbFleetBrowser.Models;

namespace SmbFleetBrowser.Services;

/// <summary>Creates SSH.NET clients for terminal and SFTP sessions using a host's effective SSH credentials.</summary>
public static class SshSessionFactory
{
    public static SshClient CreateClient(HostRecord host)
    {
        ArgumentNullException.ThrowIfNull(host);
        var client = new SshClient(host.IpAddress, host.EffectiveSshPort, host.EffectiveSshUsername, host.EffectiveSshPassword);
        Configure(client);
        return client;
    }

    public static SftpClient CreateSftpClient(HostRecord host)
    {
        ArgumentNullException.ThrowIfNull(host);
        var client = new SftpClient(host.IpAddress, host.EffectiveSshPort, host.EffectiveSshUsername, host.EffectiveSshPassword);
        Configure(client);
        return client;
    }

    /// <summary>
    /// SSH.NET raises socket/protocol faults on background threads via <see cref="BaseClient.ErrorOccurred"/>.
    /// Leaving those unhandled can tear down the process; LAN fleet hosts also present changing host keys,
    /// so trust decisions are accepted here and connection failures are surfaced through Connect() exceptions.
    /// </summary>
    public static void Configure(BaseClient client)
    {
        client.ConnectionInfo.Timeout = TimeSpan.FromSeconds(15);
        client.KeepAliveInterval = TimeSpan.FromSeconds(30);
        client.ErrorOccurred += OnErrorOccurred;
        client.HostKeyReceived += OnHostKeyReceived;
    }

    private static void OnErrorOccurred(object? sender, ExceptionEventArgs e)
    {
        // Intentionally swallow: Connect()/Read()/Write() already surface failures to callers.
        _ = e.Exception;
    }

    private static void OnHostKeyReceived(object? sender, HostKeyEventArgs e)
    {
        // Fleet tool on a trusted LAN: accept the presented key so unknown-host prompts cannot abort Connect.
        e.CanTrust = true;
    }
}
