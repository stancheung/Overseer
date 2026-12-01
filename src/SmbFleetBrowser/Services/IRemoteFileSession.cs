using SmbFleetBrowser.Models;

namespace SmbFleetBrowser.Services;

/// <summary>
/// File browse/transfer/edit operations shared by SMB and SFTP sessions.
/// Paths are protocol-specific (UNC for SMB, POSIX for SFTP).
/// </summary>
public interface IRemoteFileSession
{
    bool IsConnected { get; }

    Task DisconnectAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SmbFileEntry>> ListDirectoryAsync(string directoryPath, CancellationToken cancellationToken = default);

    Task UploadFileAsync(string localFilePath, string destinationDirectory, bool overwrite = false, CancellationToken cancellationToken = default);

    Task UploadFileAsync(string localFilePath, string destinationDirectory, bool overwrite, IProgress<TransferProgress>? progress, CancellationToken cancellationToken)
        => UploadFileAsync(localFilePath, destinationDirectory, overwrite, cancellationToken);

    Task UploadDirectoryAsync(string localDirectoryPath, string destinationDirectory, bool overwrite = false, CancellationToken cancellationToken = default);

    Task UploadDirectoryAsync(string localDirectoryPath, string destinationDirectory, bool overwrite, IProgress<TransferProgress>? progress, CancellationToken cancellationToken)
        => UploadDirectoryAsync(localDirectoryPath, destinationDirectory, overwrite, cancellationToken);

    Task DownloadFileAsync(string remoteFilePath, string localDestinationDirectory, bool overwrite = false, CancellationToken cancellationToken = default);

    Task DownloadFileAsync(string remoteFilePath, string localDestinationDirectory, bool overwrite, IProgress<TransferProgress>? progress, CancellationToken cancellationToken)
        => DownloadFileAsync(remoteFilePath, localDestinationDirectory, overwrite, cancellationToken);

    Task DownloadDirectoryAsync(string remoteDirectoryPath, string localDestinationDirectory, bool overwrite = false, CancellationToken cancellationToken = default);

    Task DownloadDirectoryAsync(string remoteDirectoryPath, string localDestinationDirectory, bool overwrite, IProgress<TransferProgress>? progress, CancellationToken cancellationToken)
        => DownloadDirectoryAsync(remoteDirectoryPath, localDestinationDirectory, overwrite, cancellationToken);

    Task DeleteEntryAsync(SmbFileEntry entry, bool recursive = false, CancellationToken cancellationToken = default);

    Task<bool> ExistsAsync(string path, CancellationToken cancellationToken = default);

    Task<RemoteTextDocument> ReadTextFileAsync(string filePath, CancellationToken cancellationToken = default);

    Task WriteTextFileAsync(RemoteTextDocument document, string text, CancellationToken cancellationToken = default);
}
