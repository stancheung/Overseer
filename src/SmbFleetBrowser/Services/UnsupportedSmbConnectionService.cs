using SmbFleetBrowser.Models;

namespace SmbFleetBrowser.Services;

/// <summary>
/// Allows building and running the UI on non-Windows CI agents; SMB operations are unavailable.
/// </summary>
public sealed class UnsupportedSmbConnectionService : ISmbConnectionService
{
    public bool IsConnected => false;
    public string? ConnectedUncRoot => null;

    public Task ConnectAsync(HostRecord host, CancellationToken cancellationToken = default) =>
        Task.FromException(new PlatformNotSupportedException("SMB browsing requires Windows (WNetAddConnection2 + UNC)."));

    public Task DisconnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task<IReadOnlyList<SmbFileEntry>> ListDirectoryAsync(string directoryUncPath, CancellationToken cancellationToken = default) =>
        Task.FromException<IReadOnlyList<SmbFileEntry>>(new PlatformNotSupportedException("SMB browsing requires Windows."));
}
