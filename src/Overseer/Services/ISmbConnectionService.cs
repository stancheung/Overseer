using Overseer.Models;

namespace Overseer.Services;

public interface ISmbConnectionService : IRemoteFileSession
{
    Task ConnectAsync(HostRecord host, CancellationToken cancellationToken = default);
    string? ConnectedUncRoot { get; }
    string? ConnectedServerUnc { get; }

    Task ConnectShareAsync(string shareName, CancellationToken cancellationToken = default);
}
