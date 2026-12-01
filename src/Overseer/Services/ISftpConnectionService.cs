using Overseer.Models;

namespace Overseer.Services;

public interface ISftpConnectionService : IRemoteFileSession
{
    string? ConnectedRoot { get; }

    Task ConnectAsync(HostRecord host, CancellationToken cancellationToken = default);
}
