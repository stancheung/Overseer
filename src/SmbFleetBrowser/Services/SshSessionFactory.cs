using Renci.SshNet;
using SmbFleetBrowser.Models;

namespace SmbFleetBrowser.Services;

/// <summary>Creates SSH.NET clients for terminal sessions using a host's effective SSH credentials.</summary>
public static class SshSessionFactory
{
    public static SshClient CreateClient(HostRecord host)
    {
        ArgumentNullException.ThrowIfNull(host);
        var client = new SshClient(host.IpAddress, host.EffectiveSshPort, host.EffectiveSshUsername, host.EffectiveSshPassword);
        client.ConnectionInfo.Timeout = TimeSpan.FromSeconds(15);
        return client;
    }
}
