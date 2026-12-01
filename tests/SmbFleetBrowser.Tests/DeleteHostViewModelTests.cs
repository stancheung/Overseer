using Microsoft.Data.Sqlite;
using SmbFleetBrowser.Data;
using SmbFleetBrowser.Models;
using SmbFleetBrowser.Services;
using SmbFleetBrowser.ViewModels;
using Xunit;

namespace SmbFleetBrowser.Tests;

public class DeleteHostViewModelTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), "smbfleet-hosts-" + Guid.NewGuid().ToString("N") + ".db");
    private readonly FakeSmbService _smb = new();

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

    private (MainViewModel Vm, HostRepository Repo) CreateVm()
    {
        var repository = new HostRepository(_dbPath, new PlainTextPasswordProtector());
        return (new MainViewModel(repository, _smb, new SftpConnectionService()), repository);
    }

  private static HostListItemViewModel MakeItem(long id, string ip, string? displayName = null) =>
        new()
        {
            Id = id,
            IpAddress = ip,
            DisplayName = displayName ?? string.Empty,
            SharePath = "Share"
        };

    [Fact]
    public async Task Delete_multiple_hosts_removes_every_selected_row()
    {
        var (vm, repo) = CreateVm();
        var id1 = repo.Insert(new HostUpsert { IpAddress = "10.0.0.1", Username = "u", Password = "p", SharePath = "S" });
        var id2 = repo.Insert(new HostUpsert { IpAddress = "10.0.0.2", Username = "u", Password = "p", SharePath = "S" });
        var id3 = repo.Insert(new HostUpsert { IpAddress = "10.0.0.3", Username = "u", Password = "p", SharePath = "S" });
        vm.LoadHostsCommand.Execute(null);

        var targets = vm.Hosts.Where(h => h.Id is var id && (id == id1 || id == id2)).ToList();
        vm.SyncHostSelection(targets);
        vm.SelectedHost = targets[^1];

        vm.RequestConfirm += (_, _) => Task.FromResult(true);
        await vm.DeleteHostCommand.ExecuteAsync(null);

        Assert.Single(vm.Hosts);
        Assert.Equal(id3, vm.Hosts[0].Id);
        Assert.Single(repo.GetAll());
    }

    [Fact]
    public async Task Delete_with_connected_host_in_selection_disconnects_smb()
    {
        var (vm, repo) = CreateVm();
        var id = repo.Insert(new HostUpsert { IpAddress = "10.0.0.9", Username = "u", Password = "p", SharePath = "S" });
        vm.LoadHostsCommand.Execute(null);
        var item = vm.Hosts.Single(h => h.Id == id);
        vm.SelectedHost = item;

        await vm.RefreshAllCommand.ExecuteAsync(null);
        await Task.Delay(100);

        vm.SyncHostSelection([item]);
        vm.RequestConfirm += (_, _) => Task.FromResult(true);
        await vm.DeleteHostCommand.ExecuteAsync(null);

        Assert.True(_smb.DisconnectCalled);
        Assert.Empty(vm.Hosts);
    }

    [Fact]
    public async Task Delete_cancel_does_not_remove_hosts()
    {
        var (vm, repo) = CreateVm();
        repo.Insert(new HostUpsert { IpAddress = "10.0.0.4", Username = "u", Password = "p", SharePath = "S" });
        vm.LoadHostsCommand.Execute(null);
        vm.SyncHostSelection(vm.Hosts.ToList());
        vm.RequestConfirm += (_, _) => Task.FromResult(false);

        await vm.DeleteHostCommand.ExecuteAsync(null);

        Assert.Single(vm.Hosts);
        Assert.Equal("Delete cancelled.", vm.StatusMessage);
    }

    [Fact]
    public async Task Delete_confirm_names_a_single_host()
    {
        var (vm, repo) = CreateVm();
        var id = repo.Insert(new HostUpsert
        {
            IpAddress = "10.0.0.5",
            Username = "u",
            Password = "p",
            SharePath = "S",
            DisplayName = "Lab-PC"
        });
        vm.LoadHostsCommand.Execute(null);
        var item = vm.Hosts.Single(h => h.Id == id);
        vm.SelectedHost = item;

        string? message = null;
        vm.RequestConfirm += (_, msg) =>
        {
            message = msg;
            return Task.FromResult(true);
        };

        await vm.DeleteHostCommand.ExecuteAsync(null);

        Assert.Contains("Lab-PC", message);
        Assert.Contains("10.0.0.5", message);
    }

    [Fact]
    public async Task Delete_confirm_summarizes_multiple_hosts()
    {
        var vm = CreateVm().Vm;
        vm.SyncHostSelection(
        [
            MakeItem(1, "10.0.0.1", "A"),
            MakeItem(2, "10.0.0.2"),
            MakeItem(3, "10.0.0.3", "C")
        ]);

        string? title = null;
        string? message = null;
        vm.RequestConfirm += (t, msg) =>
        {
            title = t;
            message = msg;
            return Task.FromResult(false);
        };

        await vm.DeleteHostCommand.ExecuteAsync(null);

        Assert.Equal("Delete 3 hosts?", title);
        Assert.Contains("3 hosts", message);
        Assert.Contains("A", message);
    }

    private sealed class FakeSmbService : ISmbConnectionService
    {
        public bool DisconnectCalled { get; private set; }

        public bool IsConnected => true;
        public string? ConnectedUncRoot => @"\\10.0.0.9\Share";
        public string? ConnectedServerUnc => @"\\10.0.0.9";

        public Task ConnectAsync(HostRecord host, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task ConnectShareAsync(string shareName, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task DisconnectAsync(CancellationToken cancellationToken = default)
        {
            DisconnectCalled = true;
            return Task.CompletedTask;
        }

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
