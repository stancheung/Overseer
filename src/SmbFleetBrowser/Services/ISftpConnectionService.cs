using SmbFleetBrowser.Models;

namespace SmbFleetBrowser.Services;

public interface ISftpConnectionService : IRemoteFileSession
{
    string? ConnectedRoot { get; }

    Task ConnectAsync(HostRecord host, CancellationToken cancellationToken = default);
}
