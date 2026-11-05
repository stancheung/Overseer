using SmbFleetBrowser.Models;

namespace SmbFleetBrowser.Services;

public interface ISmbConnectionService
{
    Task ConnectAsync(HostRecord host, CancellationToken cancellationToken = default);
    Task DisconnectAsync(CancellationToken cancellationToken = default);
    bool IsConnected { get; }
    string? ConnectedUncRoot { get; }
    Task<IReadOnlyList<SmbFileEntry>> ListDirectoryAsync(string directoryUncPath, CancellationToken cancellationToken = default);
}
