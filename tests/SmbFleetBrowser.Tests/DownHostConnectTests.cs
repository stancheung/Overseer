using Microsoft.Data.Sqlite;
using SmbFleetBrowser.Data;
using SmbFleetBrowser.Models;
using SmbFleetBrowser.Services;
using SmbFleetBrowser.ViewModels;
using Xunit;

namespace SmbFleetBrowser.Tests;

public class DownHostConnectTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), "smbfleet-down-" + Guid.NewGuid().ToString("N") + ".db");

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
    public async Task Selecting_a_down_host_stays_alive_and_marks_the_row_offline()
    {
        var repository = new HostRepository(_dbPath, new PlainTextPasswordProtector());
        repository.Insert(new HostUpsert
        {
            IpAddress = "192.0.2.10",
            Username = "fleet",
            Password = "secret",
            SharePath = "Data",
            DisplayName = "Down PC"
        });

        var smb = new DownHostService();
        var vm = new MainViewModel(repository, smb, new SftpConnectionService());
        vm.SelectedHost = vm.Hosts[0];
        await vm.ConnectTask;

        Assert.False(vm.ConnectTask.IsFaulted);
        Assert.False(vm.IsBusy);
        Assert.Equal(HostReachability.Offline, vm.Hosts[0].Reachability);
        Assert.Contains("is down", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(vm.Files);
    }

    private sealed class DownHostService : ISmbConnectionService
    {
        public bool IsConnected => false;
        public string? ConnectedUncRoot => null;
        public string? ConnectedServerUnc => null;

        public Task ConnectAsync(HostRecord host, CancellationToken cancellationToken = default) =>
            Task.FromException(new IOException($"{host.IpAddress} is down. TCP port 445 did not respond."));

        public Task ConnectShareAsync(string shareName, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DisconnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<IReadOnlyList<SmbFileEntry>> ListDirectoryAsync(string directoryUncPath, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SmbFileEntry>>([]);
        public Task UploadFileAsync(string localFilePath, string destinationDirectoryUnc, bool overwrite = false, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task UploadDirectoryAsync(string localDirectoryPath, string destinationDirectoryUnc, bool overwrite = false, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DownloadFileAsync(string remoteFileUnc, string localDestinationDirectory, bool overwrite = false, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DownloadDirectoryAsync(string remoteDirectoryUnc, string localDestinationDirectory, bool overwrite = false, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DeleteEntryAsync(SmbFileEntry entry, bool recursive = false, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<bool> ExistsAsync(string uncPath, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<RemoteTextDocument> ReadTextFileAsync(string filePath, CancellationToken cancellationToken = default) =>
            Task.FromResult(new RemoteTextDocument { FullPath = filePath, Text = string.Empty, EncodingName = "utf-8", LineEnding = "\n" });
        public Task WriteTextFileAsync(RemoteTextDocument document, string text, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
