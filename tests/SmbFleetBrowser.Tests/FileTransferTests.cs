using System.Runtime.Versioning;
using SmbFleetBrowser.Models;
using SmbFleetBrowser.Services;
using Xunit;

namespace SmbFleetBrowser.Tests;

[SupportedOSPlatform("windows")]
public class FileTransferTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "smbfleet-tests-" + Guid.NewGuid().ToString("N"));

    public FileTransferTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void CombineFile_joins_folder_and_file_name()
    {
        var result = UncPathBuilder.CombineFile(@"\\10.0.0.5\Data\Reports", @"C:\temp\q1.xlsx");

        Assert.Equal(@"\\10.0.0.5\Data\Reports\q1.xlsx", result);
    }

    [Fact]
    public async Task UploadFile_copies_source_into_destination_folder()
    {
        var source = Path.Combine(_root, "source.txt");
        await File.WriteAllTextAsync(source, "payload");
        var destination = Path.Combine(_root, "share");
        Directory.CreateDirectory(destination);

        var service = new WindowsSmbConnectionService();
        await service.UploadFileAsync(source, destination);

        var copied = Path.Combine(destination, "source.txt");
        Assert.True(File.Exists(copied));
        Assert.Equal("payload", await File.ReadAllTextAsync(copied));
    }

    [Fact]
    public async Task UploadFile_refuses_to_overwrite_without_permission()
    {
        var source = Path.Combine(_root, "source.txt");
        await File.WriteAllTextAsync(source, "new");
        var destination = Path.Combine(_root, "share");
        Directory.CreateDirectory(destination);
        await File.WriteAllTextAsync(Path.Combine(destination, "source.txt"), "existing");

        var service = new WindowsSmbConnectionService();

        await Assert.ThrowsAsync<IOException>(() => service.UploadFileAsync(source, destination));
        Assert.Equal("existing", await File.ReadAllTextAsync(Path.Combine(destination, "source.txt")));
    }

    [Fact]
    public async Task UploadFile_overwrites_when_requested()
    {
        var source = Path.Combine(_root, "source.txt");
        await File.WriteAllTextAsync(source, "new");
        var destination = Path.Combine(_root, "share");
        Directory.CreateDirectory(destination);
        await File.WriteAllTextAsync(Path.Combine(destination, "source.txt"), "existing");

        var service = new WindowsSmbConnectionService();
        await service.UploadFileAsync(source, destination, overwrite: true);

        Assert.Equal("new", await File.ReadAllTextAsync(Path.Combine(destination, "source.txt")));
    }

    [Fact]
    public async Task DeleteEntry_removes_file()
    {
        var path = Path.Combine(_root, "doomed.txt");
        await File.WriteAllTextAsync(path, "x");

        var service = new WindowsSmbConnectionService();
        await service.DeleteEntryAsync(new SmbFileEntry { Name = "doomed.txt", FullPath = path, IsDirectory = false });

        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task DeleteEntry_refuses_non_empty_directory()
    {
        var dir = Path.Combine(_root, "folder");
        Directory.CreateDirectory(dir);
        await File.WriteAllTextAsync(Path.Combine(dir, "inside.txt"), "x");

        var service = new WindowsSmbConnectionService();

        await Assert.ThrowsAnyAsync<IOException>(() =>
            service.DeleteEntryAsync(new SmbFileEntry { Name = "folder", FullPath = dir, IsDirectory = true }));

        Assert.True(File.Exists(Path.Combine(dir, "inside.txt")));
    }

    [Fact]
    public async Task DeleteEntry_removes_folder_recursively_when_requested()
    {
        var dir = Path.Combine(_root, "folder");
        var nested = Path.Combine(dir, "nested");
        Directory.CreateDirectory(nested);
        await File.WriteAllTextAsync(Path.Combine(dir, "a.txt"), "x");
        await File.WriteAllTextAsync(Path.Combine(nested, "b.txt"), "x");

        var service = new WindowsSmbConnectionService();
        await service.DeleteEntryAsync(
            new SmbFileEntry { Name = "folder", FullPath = dir, IsDirectory = true },
            recursive: true);

        Assert.False(Directory.Exists(dir));
    }

    [Fact]
    public async Task UploadDirectory_copies_tree_under_the_folder_name()
    {
        var source = Path.Combine(_root, "Photos");
        var nested = Path.Combine(source, "2026");
        Directory.CreateDirectory(nested);
        await File.WriteAllTextAsync(Path.Combine(source, "cover.txt"), "top");
        await File.WriteAllTextAsync(Path.Combine(nested, "shot.txt"), "nested");

        var destination = Path.Combine(_root, "share");
        Directory.CreateDirectory(destination);

        var service = new WindowsSmbConnectionService();
        await service.UploadDirectoryAsync(source, destination);

        Assert.Equal("top", await File.ReadAllTextAsync(Path.Combine(destination, "Photos", "cover.txt")));
        Assert.Equal("nested", await File.ReadAllTextAsync(Path.Combine(destination, "Photos", "2026", "shot.txt")));
    }

    [Fact]
    public async Task UploadDirectory_refuses_existing_folder_without_overwrite()
    {
        var source = Path.Combine(_root, "Photos");
        Directory.CreateDirectory(source);
        await File.WriteAllTextAsync(Path.Combine(source, "new.txt"), "new");

        var destination = Path.Combine(_root, "share");
        Directory.CreateDirectory(Path.Combine(destination, "Photos"));
        await File.WriteAllTextAsync(Path.Combine(destination, "Photos", "existing.txt"), "keep");

        var service = new WindowsSmbConnectionService();

        await Assert.ThrowsAsync<IOException>(() => service.UploadDirectoryAsync(source, destination));
        Assert.False(File.Exists(Path.Combine(destination, "Photos", "new.txt")));
    }

    [Fact]
    public async Task UploadDirectory_merges_when_overwrite_requested()
    {
        var source = Path.Combine(_root, "Photos");
        Directory.CreateDirectory(source);
        await File.WriteAllTextAsync(Path.Combine(source, "new.txt"), "new");

        var destination = Path.Combine(_root, "share");
        Directory.CreateDirectory(Path.Combine(destination, "Photos"));
        await File.WriteAllTextAsync(Path.Combine(destination, "Photos", "existing.txt"), "keep");

        var service = new WindowsSmbConnectionService();
        await service.UploadDirectoryAsync(source, destination, overwrite: true);

        Assert.Equal("new", await File.ReadAllTextAsync(Path.Combine(destination, "Photos", "new.txt")));
        Assert.Equal("keep", await File.ReadAllTextAsync(Path.Combine(destination, "Photos", "existing.txt")));
    }

    [Fact]
    public async Task Exists_reports_files_and_directories()
    {
        var file = Path.Combine(_root, "present.txt");
        await File.WriteAllTextAsync(file, "x");
        var dir = Path.Combine(_root, "present-dir");
        Directory.CreateDirectory(dir);

        var service = new WindowsSmbConnectionService();

        Assert.True(await service.ExistsAsync(file));
        Assert.True(await service.ExistsAsync(dir));
        Assert.False(await service.ExistsAsync(Path.Combine(_root, "missing.txt")));
    }

    [Fact]
    public async Task UploadFile_reports_progress_until_the_file_is_copied()
    {
        var length = 1024 * 1024;
        var source = Path.Combine(_root, "payload.bin");
        await File.WriteAllBytesAsync(source, new byte[length]);
        var destination = Path.Combine(_root, "share");
        Directory.CreateDirectory(destination);

        var reports = new List<TransferProgress>();
        var service = new WindowsSmbConnectionService();
        var task = service.UploadFileAsync(source, destination, overwrite: true, new CollectProgress(reports), CancellationToken.None);
        Assert.False(task.IsCompleted);
        await task;

        Assert.Equal(length, new FileInfo(Path.Combine(destination, "payload.bin")).Length);
        Assert.Contains(reports, report => report.BytesTransferred == length && report.TotalBytes == length);
        Assert.True(reports.Count >= 2);
        Assert.Equal("payload.bin", reports[^1].Name);
    }

    [Fact]
    public async Task DownloadFile_reports_progress_until_the_file_is_copied()
    {
        var length = 768 * 1024;
        var remote = Path.Combine(_root, "remote.bin");
        await File.WriteAllBytesAsync(remote, new byte[length]);
        var destination = Path.Combine(_root, "local");
        Directory.CreateDirectory(destination);

        var reports = new List<TransferProgress>();
        var service = new WindowsSmbConnectionService();
        await service.DownloadFileAsync(remote, destination, overwrite: true, new CollectProgress(reports), CancellationToken.None);

        Assert.Equal(length, new FileInfo(Path.Combine(destination, "remote.bin")).Length);
        Assert.Contains(reports, report => report.BytesTransferred == length);
        Assert.True(reports.Count >= 2);
    }

    [Fact]
    public async Task Connect_to_a_closed_port_fails_without_calling_native_smb()
    {
        var service = new WindowsSmbConnectionService();
        var ex = await Assert.ThrowsAsync<IOException>(() => service.ConnectAsync(new HostRecord
        {
            IpAddress = "127.0.0.1",
            Username = "fleet",
            Password = "secret",
            SharePath = "Data"
        }));

        Assert.Contains("is down", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("445", ex.Message);
        Assert.False(service.IsConnected);
    }

    private sealed class CollectProgress(List<TransferProgress> reports) : IProgress<TransferProgress>
    {
        public void Report(TransferProgress value) => reports.Add(value);
    }
}
