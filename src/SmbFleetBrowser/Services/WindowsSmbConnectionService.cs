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

    public Task ConnectAsync(HostRecord host, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DisconnectInternal();

        _host = host;
        _connectedServerUnc = UncPathBuilder.BuildServerUnc(host.IpAddress);

        var (shareName, _) = UncPathBuilder.ParseSharePath(host.SharePath);
        if (string.IsNullOrEmpty(shareName))
        {
            AddConnection(UncPathBuilder.BuildUncRoot(host.IpAddress, "IPC$"), host);
            _connectedShareRoot = null;
            return Task.CompletedTask;
        }

        var uncRoot = UncPathBuilder.BuildUncRoot(host.IpAddress, shareName);
        AddConnection(uncRoot, host);
        _connectedShareRoot = uncRoot;
        return Task.CompletedTask;
    }

    public Task ConnectShareAsync(string shareName, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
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
        return Task.CompletedTask;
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

            return Task.FromResult<IReadOnlyList<SmbFileEntry>>(EnumerateDiskShares(parsed.Server));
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

        return Task.FromResult<IReadOnlyList<SmbFileEntry>>(entries.OrderByDescending(e => e.IsDirectory).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList());
    }

    public Task UploadFileAsync(string localFilePath, string destinationDirectoryUnc, bool overwrite = false, CancellationToken cancellationToken = default)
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

        var destination = Path.Combine(destinationDirectoryUnc, Path.GetFileName(localFilePath));
        File.Copy(localFilePath, destination, overwrite);
        return Task.CompletedTask;
    }

    public Task UploadDirectoryAsync(string localDirectoryPath, string destinationDirectoryUnc, bool overwrite = false, CancellationToken cancellationToken = default)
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

        CopyDirectoryToRemote(source.FullName, target, cancellationToken);
        return Task.CompletedTask;
    }

    public Task DownloadFileAsync(string remoteFileUnc, string localDestinationDirectory, bool overwrite = false, CancellationToken cancellationToken = default)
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
        File.Copy(remoteFileUnc, destination, overwrite);
        return Task.CompletedTask;
    }

    public Task DownloadDirectoryAsync(string remoteDirectoryUnc, string localDestinationDirectory, bool overwrite = false, CancellationToken cancellationToken = default)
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

        CopyDirectoryToLocal(remoteDirectoryUnc, target, cancellationToken);
        return Task.CompletedTask;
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
        return Task.FromResult(File.Exists(uncPath) || Directory.Exists(uncPath));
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

    private static void CopyDirectoryToRemote(string sourceDir, string targetDir, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(targetDir);

        foreach (var file in Directory.EnumerateFiles(sourceDir))
        {
            cancellationToken.ThrowIfCancellationRequested();
            File.Copy(file, Path.Combine(targetDir, Path.GetFileName(file)), overwrite: true);
        }

        foreach (var directory in Directory.EnumerateDirectories(sourceDir))
        {
            cancellationToken.ThrowIfCancellationRequested();
            CopyDirectoryToRemote(directory, Path.Combine(targetDir, Path.GetFileName(directory)), cancellationToken);
        }
    }

    private static void CopyDirectoryToLocal(string sourceDir, string targetDir, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(targetDir);

        foreach (var file in Directory.EnumerateFiles(sourceDir))
        {
            cancellationToken.ThrowIfCancellationRequested();
            File.Copy(file, Path.Combine(targetDir, Path.GetFileName(file)), overwrite: true);
        }

        foreach (var directory in Directory.EnumerateDirectories(sourceDir))
        {
            cancellationToken.ThrowIfCancellationRequested();
            CopyDirectoryToLocal(directory, Path.Combine(targetDir, Path.GetFileName(directory)), cancellationToken);
        }
    }

    private IReadOnlyList<SmbFileEntry> EnumerateDiskShares(string server)
    {
        var serverUnc = UncPathBuilder.BuildServerUnc(server);
        var entries = new List<SmbFileEntry>();

        var resumeHandle = 0;
        var result = NetShareEnum(serverUnc, 1, out var buffer, -1, out var entriesRead, out _, ref resumeHandle);
        if (result is not 0 and not 234)
        {
            throw new Win32Exception(result, $"NetShareEnum failed for {serverUnc} (error {result}).");
        }

        try
        {
            var itemSize = Marshal.SizeOf<ShareInfo1>();
            for (var i = 0; i < entriesRead; i++)
            {
                var ptr = IntPtr.Add(buffer, i * itemSize);
                var info = Marshal.PtrToStructure<ShareInfo1>(ptr);
                if (!IsBrowsableDiskShare(info.shi1_type, info.shi1_netname))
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
            NetApiBufferFree(buffer);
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
        out IntPtr bufPtr,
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
