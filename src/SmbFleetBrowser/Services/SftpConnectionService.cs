using System.Buffers;
using Renci.SshNet;
using Renci.SshNet.Sftp;
using SmbFleetBrowser.Models;

namespace SmbFleetBrowser.Services;

/// <summary>
/// Cross-platform SFTP browse/transfer/edit session backed by SSH.NET.
/// </summary>
public sealed class SftpConnectionService : ISftpConnectionService, IDisposable
{
    private SftpClient? _client;
    private HostRecord? _host;
    private string? _connectedRoot;

    public bool IsConnected => _client is { IsConnected: true };
    public string? ConnectedRoot => _connectedRoot;

    public async Task ConnectAsync(HostRecord host, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(host);
        cancellationToken.ThrowIfCancellationRequested();

        var port = host.EffectiveSshPort;
        var reachable = await TcpPortProbe.IsPortOpenAsync(host.IpAddress, port, timeoutMs: 2000, cancellationToken)
            .ConfigureAwait(false);
        if (!reachable)
        {
            throw new IOException($"{host.IpAddress} is down. TCP port {port} did not respond.");
        }

        await Task.Run(() => ConnectCore(host), cancellationToken).ConfigureAwait(false);
    }

    private void ConnectCore(HostRecord host)
    {
        DisconnectInternal();

        var client = SshSessionFactory.CreateSftpClient(host);
        try
        {
            client.Connect();
            if (!client.IsConnected)
            {
                throw new IOException("SFTP connected but the client reported it was not connected.");
            }

            _client = client;
            _host = host;

            var home = string.IsNullOrWhiteSpace(host.SftpHomePath)
                ? client.WorkingDirectory
                : host.SftpHomePath;
            _connectedRoot = SftpPathBuilder.Normalize(home);
        }
        catch
        {
            try
            {
                client.Dispose();
            }
            catch
            {
                // ignore dispose races after a failed handshake
            }

            DisconnectInternal();
            throw;
        }
    }

    public Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DisconnectInternal();
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<SmbFileEntry>> ListDirectoryAsync(string directoryPath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.Run(() => ListDirectoryCore(directoryPath, cancellationToken), cancellationToken);
    }

    private IReadOnlyList<SmbFileEntry> ListDirectoryCore(string directoryPath, CancellationToken cancellationToken)
    {
        var client = RequireClient();
        cancellationToken.ThrowIfCancellationRequested();

        var path = SftpPathBuilder.Normalize(directoryPath);
        if (!client.Exists(path))
        {
            throw new DirectoryNotFoundException($"Path not found: {path}");
        }

        var entries = new List<SmbFileEntry>();
        foreach (ISftpFile file in client.ListDirectory(path))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (file.Name is "." or "..")
            {
                continue;
            }

            entries.Add(new SmbFileEntry
            {
                Name = file.Name,
                FullPath = SftpPathBuilder.Combine(path, file.Name),
                IsDirectory = file.IsDirectory,
                SizeBytes = file.IsDirectory ? null : file.Length,
                ModifiedUtc = file.LastWriteTimeUtc
            });
        }

        return entries
            .OrderByDescending(e => e.IsDirectory)
            .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public Task UploadFileAsync(string localFilePath, string destinationDirectory, bool overwrite = false, CancellationToken cancellationToken = default)
        => UploadFileAsync(localFilePath, destinationDirectory, overwrite, progress: null, cancellationToken);

    public Task UploadFileAsync(string localFilePath, string destinationDirectory, bool overwrite, IProgress<TransferProgress>? progress, CancellationToken cancellationToken)
        => Task.Run(() => UploadFileCore(localFilePath, destinationDirectory, overwrite, progress, cancellationToken), cancellationToken);

    public Task UploadDirectoryAsync(string localDirectoryPath, string destinationDirectory, bool overwrite = false, CancellationToken cancellationToken = default)
        => UploadDirectoryAsync(localDirectoryPath, destinationDirectory, overwrite, progress: null, cancellationToken);

    public Task UploadDirectoryAsync(string localDirectoryPath, string destinationDirectory, bool overwrite, IProgress<TransferProgress>? progress, CancellationToken cancellationToken)
        => Task.Run(() => UploadDirectoryCore(localDirectoryPath, destinationDirectory, overwrite, progress, cancellationToken), cancellationToken);

    public Task DownloadFileAsync(string remoteFilePath, string localDestinationDirectory, bool overwrite = false, CancellationToken cancellationToken = default)
        => DownloadFileAsync(remoteFilePath, localDestinationDirectory, overwrite, progress: null, cancellationToken);

    public Task DownloadFileAsync(string remoteFilePath, string localDestinationDirectory, bool overwrite, IProgress<TransferProgress>? progress, CancellationToken cancellationToken)
        => Task.Run(() => DownloadFileCore(remoteFilePath, localDestinationDirectory, overwrite, progress, cancellationToken), cancellationToken);

    public Task DownloadDirectoryAsync(string remoteDirectoryPath, string localDestinationDirectory, bool overwrite = false, CancellationToken cancellationToken = default)
        => DownloadDirectoryAsync(remoteDirectoryPath, localDestinationDirectory, overwrite, progress: null, cancellationToken);

    public Task DownloadDirectoryAsync(string remoteDirectoryPath, string localDestinationDirectory, bool overwrite, IProgress<TransferProgress>? progress, CancellationToken cancellationToken)
        => Task.Run(() => DownloadDirectoryCore(remoteDirectoryPath, localDestinationDirectory, overwrite, progress, cancellationToken), cancellationToken);

    private void UploadFileCore(string localFilePath, string destinationDirectory, bool overwrite, IProgress<TransferProgress>? progress, CancellationToken cancellationToken)
    {
        var client = RequireClient();
        cancellationToken.ThrowIfCancellationRequested();

        if (!File.Exists(localFilePath))
        {
            throw new FileNotFoundException($"Local file not found: {localFilePath}", localFilePath);
        }

        var directory = SftpPathBuilder.Normalize(destinationDirectory);
        if (!client.Exists(directory))
        {
            throw new DirectoryNotFoundException($"Destination folder not found: {directory}");
        }

        var name = Path.GetFileName(localFilePath);
        var remotePath = SftpPathBuilder.Combine(directory, name);
        if (client.Exists(remotePath) && !overwrite)
        {
            throw new IOException($"File already exists: {remotePath}");
        }

        var length = new FileInfo(localFilePath).Length;
        using var local = File.OpenRead(localFilePath);
        UploadStream(client, local, remotePath, name, length, progress, cancellationToken);
    }

    private void UploadDirectoryCore(string localDirectoryPath, string destinationDirectory, bool overwrite, IProgress<TransferProgress>? progress, CancellationToken cancellationToken)
    {
        var client = RequireClient();
        cancellationToken.ThrowIfCancellationRequested();

        var source = new DirectoryInfo(localDirectoryPath);
        if (!source.Exists)
        {
            throw new DirectoryNotFoundException($"Local folder not found: {localDirectoryPath}");
        }

        var directory = SftpPathBuilder.Normalize(destinationDirectory);
        if (!client.Exists(directory))
        {
            throw new DirectoryNotFoundException($"Destination folder not found: {directory}");
        }

        var remoteRoot = SftpPathBuilder.Combine(directory, source.Name);
        if (client.Exists(remoteRoot) && !overwrite)
        {
            throw new IOException($"Folder already exists: {remoteRoot}");
        }

        var files = source.GetFiles("*", SearchOption.AllDirectories);
        var totalBytes = files.Sum(f => f.Length);
        long transferred = 0;

        EnsureRemoteDirectory(client, remoteRoot);
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relative = Path.GetRelativePath(source.FullName, file.FullName).Replace('\\', '/');
            var remoteFile = SftpPathBuilder.Combine(remoteRoot, relative);
            EnsureRemoteDirectory(client, SftpPathBuilder.GetParent(remoteFile));
            using var local = file.OpenRead();
            UploadStream(client, local, remoteFile, file.Name, file.Length, progress, cancellationToken, transferred, totalBytes);
            transferred += file.Length;
        }
    }

    private void DownloadFileCore(string remoteFilePath, string localDestinationDirectory, bool overwrite, IProgress<TransferProgress>? progress, CancellationToken cancellationToken)
    {
        var client = RequireClient();
        cancellationToken.ThrowIfCancellationRequested();

        var remotePath = SftpPathBuilder.Normalize(remoteFilePath);
        if (!client.Exists(remotePath))
        {
            throw new FileNotFoundException($"Remote file not found: {remotePath}", remotePath);
        }

        if (!Directory.Exists(localDestinationDirectory))
        {
            throw new DirectoryNotFoundException($"Local folder not found: {localDestinationDirectory}");
        }

        var destination = SftpPathBuilder.CombineDownloadFile(localDestinationDirectory, remotePath);
        if (File.Exists(destination) && !overwrite)
        {
            throw new IOException($"File already exists: {destination}");
        }

        var attrs = client.GetAttributes(remotePath);
        var name = SftpPathBuilder.GetFileName(remotePath);
        using var remote = client.OpenRead(remotePath);
        DownloadStream(remote, destination, name, attrs.Size, progress, cancellationToken);
    }

    private void DownloadDirectoryCore(string remoteDirectoryPath, string localDestinationDirectory, bool overwrite, IProgress<TransferProgress>? progress, CancellationToken cancellationToken)
    {
        var client = RequireClient();
        cancellationToken.ThrowIfCancellationRequested();

        var remoteRoot = SftpPathBuilder.Normalize(remoteDirectoryPath);
        if (!client.Exists(remoteRoot))
        {
            throw new DirectoryNotFoundException($"Remote folder not found: {remoteRoot}");
        }

        if (!Directory.Exists(localDestinationDirectory))
        {
            throw new DirectoryNotFoundException($"Local folder not found: {localDestinationDirectory}");
        }

        var localRoot = SftpPathBuilder.CombineDownloadDirectory(localDestinationDirectory, remoteRoot);
        if (Directory.Exists(localRoot) && !overwrite)
        {
            throw new IOException($"Folder already exists: {localRoot}");
        }

        Directory.CreateDirectory(localRoot);
        DownloadTree(client, remoteRoot, localRoot, progress, cancellationToken, transferred: 0, totalBytes: EstimateTreeBytes(client, remoteRoot));
    }

    public Task DeleteEntryAsync(SmbFileEntry entry, bool recursive = false, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.Run(() =>
        {
            var client = RequireClient();
            var path = SftpPathBuilder.Normalize(entry.FullPath);

            if (entry.IsDirectory)
            {
                if (!client.Exists(path))
                {
                    throw new DirectoryNotFoundException($"Folder not found: {path}");
                }

                if (recursive)
                {
                    DeleteTree(client, path);
                }
                else
                {
                    client.DeleteDirectory(path);
                }
            }
            else
            {
                if (!client.Exists(path))
                {
                    throw new FileNotFoundException($"File not found: {path}", path);
                }

                client.DeleteFile(path);
            }
        }, cancellationToken);
    }

    public Task<bool> ExistsAsync(string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.Run(() =>
        {
            var client = RequireClient();
            return client.Exists(SftpPathBuilder.Normalize(path));
        }, cancellationToken);
    }

    public Task<RemoteTextDocument> ReadTextFileAsync(string filePath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.Run(() =>
        {
            var client = RequireClient();
            var path = SftpPathBuilder.Normalize(filePath);
            if (!client.Exists(path))
            {
                throw new FileNotFoundException($"File not found: {path}", path);
            }

            var attrs = client.GetAttributes(path);
            if (attrs.Size > TextFileCodec.MaxEditableBytes)
            {
                throw new InvalidOperationException(
                    $"\"{SftpPathBuilder.GetFileName(path)}\" is {attrs.Size / (1024.0 * 1024.0):0.#} MB. The editor opens text files up to 2 MB.");
            }

            using var stream = client.OpenRead(path);
            using var memory = new MemoryStream((int)Math.Min(attrs.Size, TextFileCodec.MaxEditableBytes));
            stream.CopyTo(memory);
            return TextFileCodec.Decode(path, memory.ToArray(), attrs.LastWriteTimeUtc);
        }, cancellationToken);
    }

    public Task WriteTextFileAsync(RemoteTextDocument document, string text, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.Run(() =>
        {
            var client = RequireClient();
            var path = SftpPathBuilder.Normalize(document.FullPath);
            var bytes = TextFileCodec.Encode(document, text);
            using var stream = client.Open(path, FileMode.Create, FileAccess.Write);
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush();
        }, cancellationToken);
    }

    public void Dispose() => DisconnectInternal();

    private SftpClient RequireClient()
    {
        if (_client is not { IsConnected: true })
        {
            throw new InvalidOperationException("Not connected over SFTP.");
        }

        return _client;
    }

    private void DisconnectInternal()
    {
        try
        {
            _client?.Disconnect();
        }
        catch
        {
            // Ignore disconnect races.
        }

        _client?.Dispose();
        _client = null;
        _host = null;
        _connectedRoot = null;
    }

    private static void EnsureRemoteDirectory(SftpClient client, string path)
    {
        var normalized = SftpPathBuilder.Normalize(path);
        if (normalized is "/" || client.Exists(normalized))
        {
            return;
        }

        EnsureRemoteDirectory(client, SftpPathBuilder.GetParent(normalized));
        client.CreateDirectory(normalized);
    }

    private static void DeleteTree(SftpClient client, string path)
    {
        foreach (ISftpFile entry in client.ListDirectory(path))
        {
            if (entry.Name is "." or "..")
            {
                continue;
            }

            var child = SftpPathBuilder.Combine(path, entry.Name);
            if (entry.IsDirectory)
            {
                DeleteTree(client, child);
            }
            else
            {
                client.DeleteFile(child);
            }
        }

        client.DeleteDirectory(path);
    }

    private static long EstimateTreeBytes(SftpClient client, string path)
    {
        long total = 0;
        foreach (ISftpFile entry in client.ListDirectory(path))
        {
            if (entry.Name is "." or "..")
            {
                continue;
            }

            if (entry.IsDirectory)
            {
                total += EstimateTreeBytes(client, SftpPathBuilder.Combine(path, entry.Name));
            }
            else
            {
                total += entry.Attributes.Size;
            }
        }

        return total;
    }

    private long DownloadTree(SftpClient client, string remotePath, string localPath, IProgress<TransferProgress>? progress, CancellationToken cancellationToken, long transferred, long totalBytes)
    {
        Directory.CreateDirectory(localPath);
        foreach (ISftpFile entry in client.ListDirectory(remotePath))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.Name is "." or "..")
            {
                continue;
            }

            var remoteChild = SftpPathBuilder.Combine(remotePath, entry.Name);
            var localChild = Path.Combine(localPath, entry.Name);
            if (entry.IsDirectory)
            {
                transferred = DownloadTree(client, remoteChild, localChild, progress, cancellationToken, transferred, totalBytes);
            }
            else
            {
                using var remote = client.OpenRead(remoteChild);
                DownloadStream(remote, localChild, entry.Name, entry.Attributes.Size, progress, cancellationToken, transferred, totalBytes);
                transferred += entry.Attributes.Size;
            }
        }

        return transferred;
    }

    private static void UploadStream(
        SftpClient client,
        Stream local,
        string remotePath,
        string name,
        long length,
        IProgress<TransferProgress>? progress,
        CancellationToken cancellationToken,
        long alreadyTransferred = 0,
        long? totalBytes = null)
    {
        var total = totalBytes ?? length;
        using var remote = client.OpenWrite(remotePath);
        var buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
        try
        {
            long fileTransferred = 0;
            int read;
            while ((read = local.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                remote.Write(buffer, 0, read);
                fileTransferred += read;
                progress?.Report(new TransferProgress(name, alreadyTransferred + fileTransferred, total));
            }

            remote.Flush();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static void DownloadStream(
        Stream remote,
        string localPath,
        string name,
        long length,
        IProgress<TransferProgress>? progress,
        CancellationToken cancellationToken,
        long alreadyTransferred = 0,
        long? totalBytes = null)
    {
        var directory = Path.GetDirectoryName(localPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var total = totalBytes ?? length;
        using var local = File.Create(localPath);
        var buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
        try
        {
            long fileTransferred = 0;
            int read;
            while ((read = remote.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                local.Write(buffer, 0, read);
                fileTransferred += read;
                progress?.Report(new TransferProgress(name, alreadyTransferred + fileTransferred, total));
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
