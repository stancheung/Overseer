using Microsoft.Data.Sqlite;
using SmbFleetBrowser.Data;
using SmbFleetBrowser.Models;
using SmbFleetBrowser.Services;
using SmbFleetBrowser.ViewModels;
using Xunit;

namespace SmbFleetBrowser.Tests;

public class NavigationViewModelTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), "smbfleet-nav-" + Guid.NewGuid().ToString("N") + ".db");

    public void Dispose()
    {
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
        }
    }

    [Fact]
    public async Task NavigateAddressBar_rejects_servers_not_in_the_fleet()
    {
        var repository = new HostRepository(_dbPath, new PlainTextPasswordProtector());
        repository.Insert(new HostUpsert { IpAddress = "10.0.0.1", Username = "u", Password = "p", SharePath = "Share" });

        var vm = new MainViewModel(repository, new InertSmbService(), new SftpConnectionService());
        vm.LoadHostsCommand.Execute(null);
        vm.AddressBar = @"\\203.0.113.9\Share";

        await vm.NavigateAddressBarCommand.ExecuteAsync(null);

        Assert.Contains("not in the fleet", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Share_list_view_disables_file_transfers()
    {
        var repository = new HostRepository(_dbPath, new PlainTextPasswordProtector());
        var vm = new MainViewModel(repository, new ConnectedInertSmbService(), new SftpConnectionService());

        var shareListField = typeof(MainViewModel).GetField("_currentDirectoryUnc", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        shareListField!.SetValue(vm, @"\\10.0.0.5");
        typeof(MainViewModel).GetField("_connectedHost", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .SetValue(vm, new HostRecord
            {
                Id = 1,
                IpAddress = "10.0.0.5",
                Username = "u",
                Password = "p",
                SharePath = string.Empty
            });

        vm.GetType().GetMethod("RaiseBrowseState", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(vm, null);

        Assert.True(vm.IsShareListView);
        Assert.False(vm.CanTransferFiles);
    }

    [Fact]
    public void Host_editor_accepts_empty_share_path()
    {
        var editor = new HostEditorViewModel
        {
            IpAddress = "10.0.0.1",
            Username = "user",
            Password = "pass",
            SharePath = string.Empty
        };

        Assert.True(editor.TryValidate(out var error));
        Assert.Null(error);
    }

    private sealed class InertSmbService : ISmbConnectionService
    {
        public bool IsConnected => false;
        public string? ConnectedUncRoot => null;
        public string? ConnectedServerUnc => null;

        public Task ConnectAsync(HostRecord host, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ConnectShareAsync(string shareName, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DisconnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<IReadOnlyList<SmbFileEntry>> ListDirectoryAsync(string directoryUncPath, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SmbFileEntry>>([]);
        public Task UploadFileAsync(string localFilePath, string destinationDirectoryUnc, bool overwrite = false, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
        public Task UploadDirectoryAsync(string localDirectoryPath, string destinationDirectoryUnc, bool overwrite = false, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
        public Task DownloadFileAsync(string remoteFileUnc, string localDestinationDirectory, bool overwrite = false, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
        public Task DownloadDirectoryAsync(string remoteDirectoryUnc, string localDestinationDirectory, bool overwrite = false, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
        public Task DeleteEntryAsync(SmbFileEntry entry, bool recursive = false, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
        public Task<bool> ExistsAsync(string uncPath, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<RemoteTextDocument> ReadTextFileAsync(string filePath, CancellationToken cancellationToken = default) =>
            Task.FromResult(new RemoteTextDocument { FullPath = filePath, Text = "", EncodingName = "utf-8", LineEnding = "\n" });
        public Task WriteTextFileAsync(RemoteTextDocument document, string text, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class ConnectedInertSmbService : ISmbConnectionService
    {
        public bool IsConnected => true;
        public string? ConnectedUncRoot => null;
        public string? ConnectedServerUnc => @"\\10.0.0.5";

        public Task ConnectAsync(HostRecord host, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ConnectShareAsync(string shareName, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DisconnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<IReadOnlyList<SmbFileEntry>> ListDirectoryAsync(string directoryUncPath, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SmbFileEntry>>([]);
        public Task UploadFileAsync(string localFilePath, string destinationDirectoryUnc, bool overwrite = false, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
        public Task UploadDirectoryAsync(string localDirectoryPath, string destinationDirectoryUnc, bool overwrite = false, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
        public Task DownloadFileAsync(string remoteFileUnc, string localDestinationDirectory, bool overwrite = false, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
        public Task DownloadDirectoryAsync(string remoteDirectoryUnc, string localDestinationDirectory, bool overwrite = false, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
        public Task DeleteEntryAsync(SmbFileEntry entry, bool recursive = false, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
        public Task<bool> ExistsAsync(string uncPath, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<RemoteTextDocument> ReadTextFileAsync(string filePath, CancellationToken cancellationToken = default) =>
            Task.FromResult(new RemoteTextDocument { FullPath = filePath, Text = "", EncodingName = "utf-8", LineEnding = "\n" });
        public Task WriteTextFileAsync(RemoteTextDocument document, string text, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }
}
