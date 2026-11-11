using Microsoft.Data.Sqlite;
using SmbFleetBrowser.Data;
using SmbFleetBrowser.Models;
using SmbFleetBrowser.Services;
using SmbFleetBrowser.ViewModels;
using Xunit;

namespace SmbFleetBrowser.Tests;

public class DeleteEntryViewModelTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), "smbfleet-vm-" + Guid.NewGuid().ToString("N") + ".db");
    private readonly FakeSmbService _smb = new();

    private MainViewModel CreateViewModel()
    {
        var repository = new HostRepository(_dbPath, new PlainTextPasswordProtector());
        return new MainViewModel(repository, _smb);
    }

    public void Dispose()
    {
        // Microsoft.Data.Sqlite pools handles; release them before deleting the temp database.
        SqliteConnection.ClearAllPools();

        try
        {
            if (File.Exists(_dbPath))
            {
                File.Delete(_dbPath);
            }
        }
        catch (IOException)
        {
            // A leftover temp file must not fail the test.
        }
    }

    [Fact]
    public async Task Delete_non_empty_folder_deletes_recursively_after_warning()
    {
        var vm = CreateViewModel();
        var folder = new SmbFileItemViewModel { Name = "Teams", FullPath = @"\\10.0.0.1\Share\Teams", IsDirectory = true };
        _smb.Children.Add(new SmbFileEntry { Name = "a.txt", FullPath = @"\\10.0.0.1\Share\Teams\a.txt", IsDirectory = false });
        _smb.Children.Add(new SmbFileEntry { Name = "b.txt", FullPath = @"\\10.0.0.1\Share\Teams\b.txt", IsDirectory = false });

        string? confirmedTitle = null;
        string? confirmedMessage = null;
        vm.RequestConfirm += (title, message) =>
        {
            confirmedTitle = title;
            confirmedMessage = message;
            return Task.FromResult(true);
        };

        vm.SelectedFile = folder;
        await vm.DeleteSelectedEntryCommand.ExecuteAsync(null);

        Assert.Equal("Delete folder?", confirmedTitle);
        Assert.Contains("2 item(s)", confirmedMessage);
        Assert.NotNull(_smb.Deleted);
        Assert.True(_smb.Deleted!.Value.Recursive);
        Assert.Contains("and its contents", vm.StatusMessage);
    }

    [Fact]
    public async Task Delete_empty_folder_is_not_recursive()
    {
        var vm = CreateViewModel();
        string? confirmedMessage = null;
        vm.RequestConfirm += (_, message) =>
        {
            confirmedMessage = message;
            return Task.FromResult(true);
        };

        vm.SelectedFile = new SmbFileItemViewModel { Name = "Empty", FullPath = @"\\10.0.0.1\Share\Empty", IsDirectory = true };
        await vm.DeleteSelectedEntryCommand.ExecuteAsync(null);

        Assert.Contains("empty folder", confirmedMessage);
        Assert.NotNull(_smb.Deleted);
        Assert.False(_smb.Deleted!.Value.Recursive);
    }

    [Fact]
    public async Task Delete_is_cancelled_when_confirmation_is_declined()
    {
        var vm = CreateViewModel();
        vm.RequestConfirm += (_, _) => Task.FromResult(false);

        vm.SelectedFile = new SmbFileItemViewModel { Name = "keep.txt", FullPath = @"\\10.0.0.1\Share\keep.txt", IsDirectory = false };
        await vm.DeleteSelectedEntryCommand.ExecuteAsync(null);

        Assert.Null(_smb.Deleted);
        Assert.Equal("Delete cancelled.", vm.StatusMessage);
    }

    [Fact]
    public async Task Delete_file_does_not_inspect_a_folder()
    {
        var vm = CreateViewModel();
        vm.RequestConfirm += (title, _) =>
        {
            Assert.Equal("Delete file?", title);
            return Task.FromResult(true);
        };

        vm.SelectedFile = new SmbFileItemViewModel { Name = "old.txt", FullPath = @"\\10.0.0.1\Share\old.txt", IsDirectory = false };
        await vm.DeleteSelectedEntryCommand.ExecuteAsync(null);

        Assert.Equal(0, _smb.ListCalls);
        Assert.NotNull(_smb.Deleted);
        Assert.False(_smb.Deleted!.Value.Recursive);
    }

    [Fact]
    public async Task Delete_without_selection_reports_a_status_message()
    {
        var vm = CreateViewModel();
        await vm.DeleteSelectedEntryCommand.ExecuteAsync(null);

        Assert.Equal("Select a file or folder to delete.", vm.StatusMessage);
        Assert.Null(_smb.Deleted);
    }

    private sealed class FakeSmbService : ISmbConnectionService
    {
        public List<SmbFileEntry> Children { get; } = [];
        public int ListCalls { get; private set; }
        public (SmbFileEntry Entry, bool Recursive)? Deleted { get; private set; }

        public bool IsConnected => true;
        public string? ConnectedUncRoot => @"\\10.0.0.1\Share";
        public string? ConnectedServerUnc => @"\\10.0.0.1";

        public Task ConnectAsync(HostRecord host, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task ConnectShareAsync(string shareName, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task DisconnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<IReadOnlyList<SmbFileEntry>> ListDirectoryAsync(string directoryUncPath, CancellationToken cancellationToken = default)
        {
            ListCalls++;
            return Task.FromResult<IReadOnlyList<SmbFileEntry>>(Children);
        }

        public Task UploadFileAsync(string localFilePath, string destinationDirectoryUnc, bool overwrite = false, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task UploadDirectoryAsync(string localDirectoryPath, string destinationDirectoryUnc, bool overwrite = false, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task DownloadFileAsync(string remoteFileUnc, string localDestinationDirectory, bool overwrite = false, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task DownloadDirectoryAsync(string remoteDirectoryUnc, string localDestinationDirectory, bool overwrite = false, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task DeleteEntryAsync(SmbFileEntry entry, bool recursive = false, CancellationToken cancellationToken = default)
        {
            Deleted = (entry, recursive);
            return Task.CompletedTask;
        }

        public Task<bool> ExistsAsync(string uncPath, CancellationToken cancellationToken = default) => Task.FromResult(false);

        public Task<RemoteTextDocument> ReadTextFileAsync(string filePath, CancellationToken cancellationToken = default) =>
            Task.FromResult(new RemoteTextDocument
            {
                FullPath = filePath,
                Text = string.Empty,
                EncodingName = "utf-8",
                LineEnding = "\r\n"
            });

        public Task WriteTextFileAsync(RemoteTextDocument document, string text, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }
}
