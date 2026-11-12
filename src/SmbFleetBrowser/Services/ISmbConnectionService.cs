using SmbFleetBrowser.Models;

namespace SmbFleetBrowser.Services;

public interface ISmbConnectionService
{
    Task ConnectAsync(HostRecord host, CancellationToken cancellationToken = default);
    Task DisconnectAsync(CancellationToken cancellationToken = default);
    bool IsConnected { get; }
    string? ConnectedUncRoot { get; }
    string? ConnectedServerUnc { get; }

    Task ConnectShareAsync(string shareName, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SmbFileEntry>> ListDirectoryAsync(string directoryUncPath, CancellationToken cancellationToken = default);

    /// <summary>Copies a local file into a folder on the connected share.</summary>
    Task UploadFileAsync(string localFilePath, string destinationDirectoryUnc, bool overwrite = false, CancellationToken cancellationToken = default);

    /// <summary>Copies a local file and reports byte progress. Default falls back to the copy without progress.</summary>
    Task UploadFileAsync(string localFilePath, string destinationDirectoryUnc, bool overwrite, IProgress<TransferProgress>? progress, CancellationToken cancellationToken)
        => UploadFileAsync(localFilePath, destinationDirectoryUnc, overwrite, cancellationToken);

    /// <summary>Copies a local folder tree into a folder on the connected share, under the folder's own name.</summary>
    Task UploadDirectoryAsync(string localDirectoryPath, string destinationDirectoryUnc, bool overwrite = false, CancellationToken cancellationToken = default);

    /// <summary>Copies a local folder tree and reports byte progress across the whole tree.</summary>
    Task UploadDirectoryAsync(string localDirectoryPath, string destinationDirectoryUnc, bool overwrite, IProgress<TransferProgress>? progress, CancellationToken cancellationToken)
        => UploadDirectoryAsync(localDirectoryPath, destinationDirectoryUnc, overwrite, cancellationToken);

    /// <summary>Copies a remote file into a local folder.</summary>
    Task DownloadFileAsync(string remoteFileUnc, string localDestinationDirectory, bool overwrite = false, CancellationToken cancellationToken = default);

    /// <summary>Copies a remote file and reports byte progress.</summary>
    Task DownloadFileAsync(string remoteFileUnc, string localDestinationDirectory, bool overwrite, IProgress<TransferProgress>? progress, CancellationToken cancellationToken)
        => DownloadFileAsync(remoteFileUnc, localDestinationDirectory, overwrite, cancellationToken);

    /// <summary>Copies a remote folder tree into a local folder, under the folder's own name.</summary>
    Task DownloadDirectoryAsync(string remoteDirectoryUnc, string localDestinationDirectory, bool overwrite = false, CancellationToken cancellationToken = default);

    /// <summary>Copies a remote folder tree and reports byte progress across the whole tree.</summary>
    Task DownloadDirectoryAsync(string remoteDirectoryUnc, string localDestinationDirectory, bool overwrite, IProgress<TransferProgress>? progress, CancellationToken cancellationToken)
        => DownloadDirectoryAsync(remoteDirectoryUnc, localDestinationDirectory, overwrite, cancellationToken);

    /// <summary>Deletes a file, or a folder. Folders require <paramref name="recursive"/> when not empty.</summary>
    Task DeleteEntryAsync(SmbFileEntry entry, bool recursive = false, CancellationToken cancellationToken = default);

    /// <summary>True when the UNC path exists on the connected share.</summary>
    Task<bool> ExistsAsync(string uncPath, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads a small text file (for example a config file) together with the encoding details needed to write it back.
    /// </summary>
    Task<RemoteTextDocument> ReadTextFileAsync(string filePath, CancellationToken cancellationToken = default);

    /// <summary>
    /// Writes edited text back to the file using the encoding, BOM and line endings of the document that was read.
    /// </summary>
    Task WriteTextFileAsync(RemoteTextDocument document, string text, CancellationToken cancellationToken = default);
}
