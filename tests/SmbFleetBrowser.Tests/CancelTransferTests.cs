using System.Reflection;
using Microsoft.Data.Sqlite;
using SmbFleetBrowser.Data;
using SmbFleetBrowser.Models;
using SmbFleetBrowser.Services;
using SmbFleetBrowser.ViewModels;
using Xunit;

namespace SmbFleetBrowser.Tests;

public class CancelTransferTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), "smbfleet-cancel-" + Guid.NewGuid().ToString("N") + ".db");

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
    public async Task Cancel_stops_an_upload_that_is_still_copying()
    {
        var repository = new HostRepository(_dbPath, new PlainTextPasswordProtector());
        var smb = new HoldUntilCancelled();
        var vm = new MainViewModel(repository, smb, new SftpConnectionService());
        typeof(MainViewModel).GetField("_currentDirectoryUnc", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(vm, @"\\10.0.0.5\Data");

        var path = Path.Combine(Path.GetTempPath(), "smbfleet-cancel-file-" + Guid.NewGuid().ToString("N") + ".txt");
        await File.WriteAllTextAsync(path, "payload");
        try
        {
            var upload = InvokeUpload(vm, path);
            await smb.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.True(vm.IsTransferring);
            Assert.True(vm.CancelTransferCommand.CanExecute(null));

            vm.CancelTransferCommand.Execute(null);
            await upload.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.True(smb.WasCancelled);
            Assert.Contains("cancelled", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
            Assert.False(vm.IsTransferring);
            Assert.Equal(1, smb.ListDirectoryCalls);
            Assert.False(vm.CancelTransferCommand.CanExecute(null));
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Fact]
    public async Task Completed_uploads_appear_before_the_batch_finishes()
    {
        var repository = new HostRepository(_dbPath, new PlainTextPasswordProtector());
        var smb = new HoldUntilCancelled(completeFirstUpload: true);
        var vm = new MainViewModel(repository, smb, new SftpConnectionService());
        typeof(MainViewModel).GetField("_currentDirectoryUnc", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(vm, @"\\10.0.0.5\Data");

        var firstPath = Path.Combine(Path.GetTempPath(), "smbfleet-cancel-file-" + Guid.NewGuid().ToString("N") + ".txt");
        var secondPath = Path.Combine(Path.GetTempPath(), "smbfleet-cancel-file-" + Guid.NewGuid().ToString("N") + ".txt");
        await File.WriteAllTextAsync(firstPath, "first");
        await File.WriteAllTextAsync(secondPath, "second");
        try
        {
            var upload = InvokeUpload(vm, firstPath, secondPath);
            await smb.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Contains(vm.Files, file => file.Name == Path.GetFileName(firstPath));

            vm.CancelTransferCommand.Execute(null);
            await upload.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(2, smb.ListDirectoryCalls);
        }
        finally
        {
            if (File.Exists(firstPath))
            {
                File.Delete(firstPath);
            }

            if (File.Exists(secondPath))
            {
                File.Delete(secondPath);
            }
        }
    }

    private static Task InvokeUpload(MainViewModel vm, params string[] paths)
    {
        var method = typeof(MainViewModel).GetMethod("UploadPathsCoreAsync", BindingFlags.Instance | BindingFlags.NonPublic);
        return (Task)method!.Invoke(vm, [paths])!;
    }

    private sealed class HoldUntilCancelled : ISmbConnectionService
    {
        private readonly bool _completeFirstUpload;
        private readonly List<SmbFileEntry> _entries = [];
        private int _uploadCount;

        public HoldUntilCancelled(bool completeFirstUpload = false)
        {
            _completeFirstUpload = completeFirstUpload;
        }

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool WasCancelled { get; private set; }
        public bool IsConnected => true;
        public string? ConnectedUncRoot => @"\\10.0.0.5\Data";
        public string? ConnectedServerUnc => @"\\10.0.0.5";

        public Task ConnectAsync(HostRecord host, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ConnectShareAsync(string shareName, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DisconnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public int ListDirectoryCalls { get; private set; }

        public Task<IReadOnlyList<SmbFileEntry>> ListDirectoryAsync(string directoryUncPath, CancellationToken cancellationToken = default)
        {
            ListDirectoryCalls++;
            return Task.FromResult<IReadOnlyList<SmbFileEntry>>(_entries.ToArray());
        }

        public Task UploadFileAsync(string localFilePath, string destinationDirectoryUnc, bool overwrite = false, CancellationToken cancellationToken = default) =>
            UploadFileAsync(localFilePath, destinationDirectoryUnc, overwrite, progress: null, cancellationToken);

        public async Task UploadFileAsync(string localFilePath, string destinationDirectoryUnc, bool overwrite, IProgress<TransferProgress>? progress, CancellationToken cancellationToken)
        {
            if (_completeFirstUpload && ++_uploadCount == 1)
            {
                _entries.Add(new SmbFileEntry
                {
                    Name = Path.GetFileName(localFilePath),
                    FullPath = Path.Combine(destinationDirectoryUnc, Path.GetFileName(localFilePath)),
                    SizeBytes = new FileInfo(localFilePath).Length
                });
                return;
            }
            progress?.Report(new TransferProgress("note.txt", 1, 10));
            Started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                WasCancelled = true;
                throw;
            }
        }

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
