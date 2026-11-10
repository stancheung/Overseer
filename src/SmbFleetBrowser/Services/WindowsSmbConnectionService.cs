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
    private string? _connectedUncRoot;
    private string? _connectedResource;

    public bool IsConnected => _connectedUncRoot is not null;
    public string? ConnectedUncRoot => _connectedUncRoot;

    public Task ConnectAsync(HostRecord host, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DisconnectInternal();

        var (shareName, _) = UncPathBuilder.ParseSharePath(host.SharePath);
        var uncRoot = UncPathBuilder.BuildUncRoot(host.IpAddress, shareName);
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

        _connectedUncRoot = uncRoot;
        _connectedResource = uncRoot;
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

        CopyDirectory(source.FullName, target, cancellationToken);
        return Task.CompletedTask;
    }

    private static void CopyDirectory(string sourceDir, string targetDir, CancellationToken cancellationToken)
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
            CopyDirectory(directory, Path.Combine(targetDir, Path.GetFileName(directory)), cancellationToken);
        }
    }

    public Task DeleteEntryAsync(SmbFileEntry entry, bool recursive = false, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (entry.IsDirectory)
        {
            if (!Directory.Exists(entry.FullPath))
            {
                throw new DirectoryNotFoundException($"Folder not found: {entry.FullPath}");
            }

            // Recursive only when the caller has explicitly confirmed deleting the contents.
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

    private void DisconnectInternal()
    {
        if (_connectedResource is null)
        {
            return;
        }

        _ = WNetCancelConnection2(_connectedResource, ConnectTemporary, true);
        _connectedResource = null;
        _connectedUncRoot = null;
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
