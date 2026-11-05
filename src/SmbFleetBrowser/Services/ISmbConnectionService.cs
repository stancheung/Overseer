using SmbFleetBrowser.Models;

namespace SmbFleetBrowser.Services;

public interface ISmbConnectionService
{
    Task ConnectAsync(HostRecord host, CancellationToken cancellationToken = default);
    Task DisconnectAsync(CancellationToken cancellationToken = default);
    bool IsConnected { get; }
    string? ConnectedUncRoot { get; }
    Task<IReadOnlyList<SmbFileEntry>> ListDirectoryAsync(string directoryUncPath, CancellationToken cancellationToken = default);

    /// <summary>Copies a local file into a folder on the connected share.</summary>
    Task UploadFileAsync(string localFilePath, string destinationDirectoryUnc, bool overwrite = false, CancellationToken cancellationToken = default);

    /// <summary>Copies a local folder tree into a folder on the connected share, under the folder's own name.</summary>
    Task UploadDirectoryAsync(string localDirectoryPath, string destinationDirectoryUnc, bool overwrite = false, CancellationToken cancellationToken = default);

    /// <summary>Deletes a file, or a folder. Folders require <paramref name="recursive"/> when not empty.</summary>
    Task DeleteEntryAsync(SmbFileEntry entry, bool recursive = false, CancellationToken cancellationToken = default);

    /// <summary>True when the UNC path exists on the connected share.</summary>
    Task<bool> ExistsAsync(string uncPath, CancellationToken cancellationToken = default);
}
