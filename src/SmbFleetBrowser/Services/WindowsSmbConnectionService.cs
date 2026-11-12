using System.Buffers;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using SmbFleetBrowser.Models;

namespace SmbFleetBrowser.Services;

/// <summary>
/// Uses the Windows MPR APIs (WNetAddConnection2) to authenticate an SMB session, then standard UNC I/O for listing.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsSmbConnectionService : ISmbConnectionService
{
    private const int ConnectTemporary = 0x00000004;
    private const uint StypeDiskTree = 0;
    private const uint StypePrintQ = 1;
    private const uint StypeDevice = 2;
    private const uint StypeIpc = 3;
    private const uint StypeSpecial = 0x80000000;

    private HostRecord? _host;
    private string? _connectedShareRoot;
    private string? _connectedServerUnc;
    private readonly HashSet<string> _connectedResources = new(StringComparer.OrdinalIgnoreCase);

    public bool IsConnected => _host is not null;
    public string? ConnectedUncRoot => _connectedShareRoot;
    public string? ConnectedServerUnc => _connectedServerUnc;

    public async Task ConnectAsync(HostRecord host, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // WNet and NetShareEnum against a host that is not listening can fault inside mpr/netapi32
        // and take down the process. A closed port 445 means the host is down, so stop here.
        var reachable = await SmbPortProbe.IsPort445OpenAsync(host.IpAddress, timeoutMs: 2000, cancellationToken)
            .ConfigureAwait(false);
        if (!reachable)
        {
            throw new IOException($"{host.IpAddress} is down. TCP port 445 did not respond.");
        }

        await Task.Run(() => ConnectCore(host, cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    private void ConnectCore(HostRecord host, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            DisconnectInternal();
            _host = host;
            _connectedServerUnc = UncPathBuilder.BuildServerUnc(host.IpAddress);

            var (shareName, _) = UncPathBuilder.ParseSharePath(host.SharePath);
            if (string.IsNullOrEmpty(shareName))
            {
                AddConnection(UncPathBuilder.BuildUncRoot(host.IpAddress, "IPC$"), host);
                _connectedShareRoot = null;
                return;
            }

            var uncRoot = UncPathBuilder.BuildUncRoot(host.IpAddress, shareName);
            AddConnection(uncRoot, host);
            _connectedShareRoot = uncRoot;
        }
        catch
        {
            DisconnectInternal();
            throw;
        }
    }

    public Task ConnectShareAsync(string shareName, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.Run(() =>
        {
            if (_host is null)
            {
                throw new InvalidOperationException("Connect to a host before opening a share.");
            }

            var uncRoot = UncPathBuilder.BuildUncRoot(_host.IpAddress, shareName);
            if (!IsResourceConnected(uncRoot))
            {
                AddConnection(uncRoot, _host);
            }

            _connectedShareRoot = uncRoot;
        }, cancellationToken);
    }

    public Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DisconnectInternal();
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<SmbFileEntry>> ListDirectoryAsync(string directoryUncPath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.Run(() => ListDirectoryCore(directoryUncPath, cancellationToken), cancellationToken);
    }

    private IReadOnlyList<SmbFileEntry> ListDirectoryCore(string directoryUncPath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (UncPathBuilder.IsServerUnc(directoryUncPath))
        {
            if (_host is null)
            {
                throw new InvalidOperationException("Not connected.");
            }

            if (!UncPathBuilder.TryParseUnc(directoryUncPath, out var parsed))
            {
                throw new ArgumentException("Invalid UNC path.", nameof(directoryUncPath));
            }

            return EnumerateDiskShares(parsed.Server);
        }

        if (!Directory.Exists(directoryUncPath))
        {
            throw new DirectoryNotFoundException($"Path not found: {directoryUncPath}");
        }

        var entries = new List<SmbFileEntry>();
        foreach (var dir in Directory.EnumerateDirectories(directoryUncPath))
        {
            var info = new DirectoryInfo(dir);
            entries.Add(new SmbFileEntry
            {
                Name = info.Name,
                FullPath = info.FullName,
                IsDirectory = true,
                SizeBytes = null,
                ModifiedUtc = info.LastWriteTimeUtc
            });
        }

        foreach (var file in Directory.EnumerateFiles(directoryUncPath))
        {
            var info = new FileInfo(file);
            entries.Add(new SmbFileEntry
            {
                Name = info.Name,
                FullPath = info.FullName,
                IsDirectory = false,
                SizeBytes = info.Length,
                ModifiedUtc = info.LastWriteTimeUtc
            });
        }

        return entries.OrderByDescending(e => e.IsDirectory).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public Task UploadFileAsync(string localFilePath, string destinationDirectoryUnc, bool overwrite = false, CancellationToken cancellationToken = default)
        => UploadFileAsync(localFilePath, destinationDirectoryUnc, overwrite, progress: null, cancellationToken);

    public Task UploadFileAsync(string localFilePath, string destinationDirectoryUnc, bool overwrite, IProgress<TransferProgress>? progress, CancellationToken cancellationToken)
    {
        return Task.Run(() => UploadFileCoreAsync(localFilePath, destinationDirectoryUnc, overwrite, progress, cancellationToken), cancellationToken);
    }

    public Task UploadDirectoryAsync(string localDirectoryPath, string destinationDirectoryUnc, bool overwrite = false, CancellationToken cancellationToken = default)
        => UploadDirectoryAsync(localDirectoryPath, destinationDirectoryUnc, overwrite, progress: null, cancellationToken);

    public Task UploadDirectoryAsync(string localDirectoryPath, string destinationDirectoryUnc, bool overwrite, IProgress<TransferProgress>? progress, CancellationToken cancellationToken)
    {
        return Task.Run(() => UploadDirectoryCoreAsync(localDirectoryPath, destinationDirectoryUnc, overwrite, progress, cancellationToken), cancellationToken);
    }

    public Task DownloadFileAsync(string remoteFileUnc, string localDestinationDirectory, bool overwrite = false, CancellationToken cancellationToken = default)
        => DownloadFileAsync(remoteFileUnc, localDestinationDirectory, overwrite, progress: null, cancellationToken);

    public Task DownloadFileAsync(string remoteFileUnc, string localDestinationDirectory, bool overwrite, IProgress<TransferProgress>? progress, CancellationToken cancellationToken)
    {
        return Task.Run(() => DownloadFileCoreAsync(remoteFileUnc, localDestinationDirectory, overwrite, progress, cancellationToken), cancellationToken);
    }

    public Task DownloadDirectoryAsync(string remoteDirectoryUnc, string localDestinationDirectory, bool overwrite = false, CancellationToken cancellationToken = default)
        => DownloadDirectoryAsync(remoteDirectoryUnc, localDestinationDirectory, overwrite, progress: null, cancellationToken);

    public Task DownloadDirectoryAsync(string remoteDirectoryUnc, string localDestinationDirectory, bool overwrite, IProgress<TransferProgress>? progress, CancellationToken cancellationToken)
    {
        return Task.Run(() => DownloadDirectoryCoreAsync(remoteDirectoryUnc, localDestinationDirectory, overwrite, progress, cancellationToken), cancellationToken);
    }

    private static async Task UploadFileCoreAsync(string localFilePath, string destinationDirectoryUnc, bool overwrite, IProgress<TransferProgress>? progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!File.Exists(localFilePath))
        {
            throw new FileNotFoundException($"Local file not found: {localFilePath}", localFilePath);
        }

        if (!Directory.Exists(destinationDirectoryUnc))
        {
            throw new DirectoryNotFoundException($"Destination folder not found: {destinationDirectoryUnc}");
        }

        var name = Path.GetFileName(localFilePath);
        var destination = Path.Combine(destinationDirectoryUnc, name);
        var length = new FileInfo(localFilePath).Length;
        await CopyFileWithProgressAsync(localFilePath, destination, overwrite, name, 0, length, progress, cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task UploadDirectoryCoreAsync(string localDirectoryPath, string destinationDirectoryUnc, bool overwrite, IProgress<TransferProgress>? progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var source = new DirectoryInfo(localDirectoryPath);
        if (!source.Exists)
        {
            throw new DirectoryNotFoundException($"Local folder not found: {localDirectoryPath}");
        }

        if (!Directory.Exists(destinationDirectoryUnc))
        {
            throw new DirectoryNotFoundException($"Destination folder not found: {destinationDirectoryUnc}");
        }

        var target = Path.Combine(destinationDirectoryUnc, source.Name);
        if (Directory.Exists(target) && !overwrite)
        {
            throw new IOException($"Folder already exists: {target}");
        }

        await CopyTreeWithProgressAsync(source.FullName, target, progress, cancellationToken).ConfigureAwait(false);
    }

    private static async Task DownloadFileCoreAsync(string remoteFileUnc, string localDestinationDirectory, bool overwrite, IProgress<TransferProgress>? progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!File.Exists(remoteFileUnc))
        {
            throw new FileNotFoundException($"Remote file not found: {remoteFileUnc}", remoteFileUnc);
        }

        if (!Directory.Exists(localDestinationDirectory))
        {
            throw new DirectoryNotFoundException($"Local folder not found: {localDestinationDirectory}");
        }

        var destination = UncPathBuilder.CombineDownloadFile(localDestinationDirectory, remoteFileUnc);
        var name = Path.GetFileName(destination);
        var length = new FileInfo(remoteFileUnc).Length;
        await CopyFileWithProgressAsync(remoteFileUnc, destination, overwrite, name, 0, length, progress, cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task DownloadDirectoryCoreAsync(string remoteDirectoryUnc, string localDestinationDirectory, bool overwrite, IProgress<TransferProgress>? progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Directory.Exists(remoteDirectoryUnc))
        {
            throw new DirectoryNotFoundException($"Remote folder not found: {remoteDirectoryUnc}");
        }

        if (!Directory.Exists(localDestinationDirectory))
        {
            throw new DirectoryNotFoundException($"Local folder not found: {localDestinationDirectory}");
        }

        var target = UncPathBuilder.CombineDownloadDirectory(localDestinationDirectory, remoteDirectoryUnc);
        if (Directory.Exists(target) && !overwrite)
        {
            throw new IOException($"Folder already exists: {target}");
        }

        await CopyTreeWithProgressAsync(remoteDirectoryUnc, target, progress, cancellationToken).ConfigureAwait(false);
    }

    public Task DeleteEntryAsync(SmbFileEntry entry, bool recursive = false, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (entry.IsShare)
        {
            throw new InvalidOperationException("Shares cannot be deleted from the share list.");
        }

        if (entry.IsDirectory)
        {
            if (!Directory.Exists(entry.FullPath))
            {
                throw new DirectoryNotFoundException($"Folder not found: {entry.FullPath}");
            }

            Directory.Delete(entry.FullPath, recursive: recursive);
        }
        else
        {
            if (!File.Exists(entry.FullPath))
            {
                throw new FileNotFoundException($"File not found: {entry.FullPath}", entry.FullPath);
            }

            File.Delete(entry.FullPath);
        }

        return Task.CompletedTask;
    }

    public Task<bool> ExistsAsync(string uncPath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.Run(() => File.Exists(uncPath) || Directory.Exists(uncPath), cancellationToken);
    }

    public Task<RemoteTextDocument> ReadTextFileAsync(string filePath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var info = new FileInfo(filePath);
        if (!info.Exists)
        {
            throw new FileNotFoundException($"File not found: {filePath}", filePath);
        }

        if (info.Length > TextFileCodec.MaxEditableBytes)
        {
            throw new InvalidOperationException(
                $"\"{info.Name}\" is {info.Length / (1024.0 * 1024.0):0.#} MB. The editor opens text files up to 2 MB.");
        }

        var bytes = File.ReadAllBytes(filePath);
        return Task.FromResult(TextFileCodec.Decode(filePath, bytes, info.LastWriteTimeUtc));
    }

    public Task WriteTextFileAsync(RemoteTextDocument document, string text, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var bytes = TextFileCodec.Encode(document, text);
        File.WriteAllBytes(document.FullPath, bytes);
        return Task.CompletedTask;
    }

    private const int CopyBufferSize = 128 * 1024;

    private static async Task CopyTreeWithProgressAsync(string sourceRoot, string targetRoot, IProgress<TransferProgress>? progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(targetRoot);
        foreach (var directory in Directory.EnumerateDirectories(sourceRoot, "*", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            Directory.CreateDirectory(Path.Combine(targetRoot, Path.GetRelativePath(sourceRoot, directory)));
        }

        var files = Directory.EnumerateFiles(sourceRoot, "*", SearchOption.AllDirectories)
            .Select(path => (Path: path, Length: new FileInfo(path).Length))
            .ToList();
        var total = files.Sum(file => file.Length);
        long completed = 0;
        if (files.Count == 0)
        {
            progress?.Report(new TransferProgress(Path.GetFileName(targetRoot), 0, 0));
            return;
        }

        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relative = Path.GetRelativePath(sourceRoot, file.Path);
            var destination = Path.Combine(targetRoot, relative);
            var name = Path.GetFileName(file.Path);
            await CopyFileWithProgressAsync(file.Path, destination, overwrite: true, name, completed, total, progress, cancellationToken)
                .ConfigureAwait(false);
            completed += file.Length;
        }
    }

    private static async Task CopyFileWithProgressAsync(
        string source,
        string destination,
        bool overwrite,
        string displayName,
        long alreadyCompleted,
        long grandTotal,
        IProgress<TransferProgress>? progress,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!overwrite && File.Exists(destination))
        {
            throw new IOException($"The file '{destination}' already exists.");
        }

        var directory = Path.GetDirectoryName(destination);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var length = new FileInfo(source).Length;
        var mode = overwrite ? FileMode.Create : FileMode.CreateNew;
        var completedThisFile = false;
        var startedWriting = false;
        var buffer = ArrayPool<byte>.Shared.Rent(CopyBufferSize);
        try
        {
            await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
            await using var output = new FileStream(destination, mode, FileAccess.Write, FileShare.None, CopyBufferSize, FileOptions.Asynchronous);
            startedWriting = true;
            long copied = 0;
            long lastReported = -1;
            while (true)
            {
                var read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                copied += read;
                var transferred = alreadyCompleted + copied;
                if (lastReported < 0 || transferred - lastReported >= CopyBufferSize * 2 || copied == length)
                {
                    lastReported = transferred;
                    progress?.Report(new TransferProgress(displayName, transferred, grandTotal));
                }
            }

            progress?.Report(new TransferProgress(displayName, alreadyCompleted + length, grandTotal));
            completedThisFile = true;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
            if (startedWriting && !completedThisFile)
            {
                try
                {
                    if (File.Exists(destination))
                    {
                        File.Delete(destination);
                    }
                }
                catch (IOException)
                {
                }
            }
        }
    }

    private IReadOnlyList<SmbFileEntry> EnumerateDiskShares(string server)
    {
        var serverUnc = UncPathBuilder.BuildServerUnc(server);
        var entries = new List<SmbFileEntry>();

        var resumeHandle = 0;
        var buffer = IntPtr.Zero;
        try
        {
            var result = NetShareEnum(serverUnc, 1, ref buffer, -1, out var entriesRead, out _, ref resumeHandle);
            if (result is not 0 and not 234)
            {
                throw new IOException($"Could not list shares on {serverUnc}. The host may be down (error {result}).");
            }

            if (buffer == IntPtr.Zero || entriesRead <= 0)
            {
                return [];
            }

            if (entriesRead > 100_000)
            {
                throw new IOException($"Share list from {serverUnc} was unreadable.");
            }

            var itemSize = Marshal.SizeOf<ShareInfo1>();
            for (var i = 0; i < entriesRead; i++)
            {
                var ptr = IntPtr.Add(buffer, i * itemSize);
                var info = Marshal.PtrToStructure<ShareInfo1>(ptr);
                if (string.IsNullOrEmpty(info.shi1_netname) || !IsBrowsableDiskShare(info.shi1_type, info.shi1_netname))
                {
                    continue;
                }

                entries.Add(new SmbFileEntry
                {
                    Name = info.shi1_netname,
                    FullPath = UncPathBuilder.BuildUncRoot(server, info.shi1_netname),
                    IsDirectory = true,
                    IsShare = true,
                    SizeBytes = null,
                    ModifiedUtc = null
                });
            }
        }
        finally
        {
            if (buffer != IntPtr.Zero)
            {
                NetApiBufferFree(buffer);
            }
        }

        return entries.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static bool IsBrowsableDiskShare(uint type, string name)
    {
        if (string.Equals(name, "IPC$", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var baseType = type & 0xFFFF;
        if (baseType is StypePrintQ or StypeDevice or StypeIpc)
        {
            return false;
        }

        return baseType == StypeDiskTree || (type & StypeSpecial) != 0;
    }

    private void AddConnection(string uncRoot, HostRecord host)
    {
        if (IsResourceConnected(uncRoot))
        {
            return;
        }

        var username = BuildUsername(host.Domain, host.Username);
        var netResource = new NetResource
        {
            Scope = ResourceScope.GlobalNetwork,
            ResourceType = ResourceType.Disk,
            DisplayType = ResourceDisplaytype.Share,
            RemoteName = uncRoot
        };

        var result = WNetAddConnection2(ref netResource, host.Password, username, ConnectTemporary);
        if (result != 0)
        {
            throw new Win32Exception(result, DescribeWNetError(result, uncRoot));
        }

        _connectedResources.Add(uncRoot);
    }

    private bool IsResourceConnected(string uncRoot) => _connectedResources.Contains(uncRoot);

    private void DisconnectInternal()
    {
        foreach (var resource in _connectedResources.ToList())
        {
            _ = WNetCancelConnection2(resource, ConnectTemporary, true);
        }

        _connectedResources.Clear();
        _connectedShareRoot = null;
        _connectedServerUnc = null;
        _host = null;
    }

    private static string BuildUsername(string? domain, string username)
    {
        if (string.IsNullOrWhiteSpace(domain))
        {
            return username.Trim();
        }

        return $@"{domain.Trim()}\{username.Trim()}";
    }

    private static string DescribeWNetError(int code, string unc) => code switch
    {
        5 => $"Access denied connecting to {unc}. Check username, password, and domain.",
        53 => $"Network path not found: {unc}. Verify IP, share name, and TCP port 445.",
        67 => $"Network name not found: {unc}.",
        86 => $"Invalid password for {unc}.",
        1219 => $"Multiple connections to {unc} with different credentials. Disconnect other sessions and retry.",
        1326 => $"Logon failure (bad username or password) for {unc}.",
        _ => $"WNetAddConnection2 failed with error {code} for {unc}."
    };

    [DllImport("mpr.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int WNetAddConnection2(ref NetResource netResource, string password, string username, int flags);

    [DllImport("mpr.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int WNetCancelConnection2(string name, int flags, bool force);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetShareEnum(
        string serverName,
        int level,
        ref IntPtr bufPtr,
        int prefMaxLen,
        out int entriesRead,
        out int totalEntries,
        ref int resumeHandle);

    [DllImport("netapi32.dll")]
    private static extern int NetApiBufferFree(IntPtr buffer);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShareInfo1
    {
        [MarshalAs(UnmanagedType.LPWStr)]
        public string shi1_netname;

        public uint shi1_type;

        [MarshalAs(UnmanagedType.LPWStr)]
        public string shi1_remark;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NetResource
    {
        public ResourceScope Scope;
        public ResourceType ResourceType;
        public ResourceDisplaytype DisplayType;
        public int Usage;
        public string LocalName;
        public string RemoteName;
        public string Comment;
        public string Provider;
    }

    private enum ResourceScope
    {
        Connected = 1,
        GlobalNetwork = 2,
        Remembered = 3,
        Recent = 4,
        Context = 5
    }

    private enum ResourceType
    {
        Any = 0,
        Disk = 1,
        Print = 2
    }

    private enum ResourceDisplaytype
    {
        Generic = 0x0,
        Domain = 0x01,
        Server = 0x02,
        Share = 0x03
    }
}
