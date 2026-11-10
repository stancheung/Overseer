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

    public Task UploadFileAsync(string localFilePath, string destinationDirectoryUnc, bool overwrite = false, CancellationToken cancellationToken = default) =>
        Task.FromException(new PlatformNotSupportedException("SMB uploads require Windows."));

    public Task UploadDirectoryAsync(string localDirectoryPath, string destinationDirectoryUnc, bool overwrite = false, CancellationToken cancellationToken = default) =>
        Task.FromException(new PlatformNotSupportedException("SMB uploads require Windows."));

    public Task DeleteEntryAsync(SmbFileEntry entry, bool recursive = false, CancellationToken cancellationToken = default) =>
        Task.FromException(new PlatformNotSupportedException("SMB deletes require Windows."));

    public Task<bool> ExistsAsync(string uncPath, CancellationToken cancellationToken = default) =>
        Task.FromException<bool>(new PlatformNotSupportedException("SMB access requires Windows."));

    public Task<RemoteTextDocument> ReadTextFileAsync(string filePath, CancellationToken cancellationToken = default) =>
        Task.FromException<RemoteTextDocument>(new PlatformNotSupportedException("Remote file editing requires Windows."));

    public Task WriteTextFileAsync(RemoteTextDocument document, string text, CancellationToken cancellationToken = default) =>
        Task.FromException(new PlatformNotSupportedException("Remote file editing requires Windows."));
}
