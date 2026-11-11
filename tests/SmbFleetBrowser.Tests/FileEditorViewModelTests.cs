using SmbFleetBrowser.Models;
using SmbFleetBrowser.Services;
using SmbFleetBrowser.ViewModels;
using Xunit;

namespace SmbFleetBrowser.Tests;

public class FileEditorViewModelTests
{
    private readonly FakeTextService _smb = new();

    private FileEditorViewModel CreateEditor()
    {
        var entry = new SmbFileItemViewModel
        {
            Name = "server.conf",
            FullPath = @"\\10.0.0.5\Data\server.conf",
            IsDirectory = false
        };

        return new FileEditorViewModel(_smb, entry);
    }

    [Fact]
    public async Task Load_populates_the_text_and_starts_clean()
    {
        var vm = CreateEditor();

        await vm.LoadCommand.ExecuteAsync(null);

        Assert.True(vm.IsLoaded);
        Assert.Equal("listen=80\n", vm.Text);
        Assert.False(vm.HasUnsavedChanges);
        Assert.Equal("UTF-8", vm.EncodingLabel);
        Assert.Contains("LF", vm.FormatLabel);
    }

    [Fact]
    public async Task Editing_marks_the_document_dirty_in_the_title()
    {
        var vm = CreateEditor();
        await vm.LoadCommand.ExecuteAsync(null);

        vm.Text = "listen=8080\n";

        Assert.True(vm.HasUnsavedChanges);
        Assert.Contains("*", vm.WindowTitle);
        Assert.True(vm.CanSave);
    }

    [Fact]
    public async Task Save_writes_the_edited_text_back_to_the_share()
    {
        var vm = CreateEditor();
        await vm.LoadCommand.ExecuteAsync(null);
        vm.Text = "listen=8080\n";

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Equal("listen=8080\n", _smb.SavedText);
        Assert.False(vm.HasUnsavedChanges);
        Assert.True(vm.SavedAnyChange);
        Assert.Contains("Saved", vm.StatusMessage);
    }

    [Fact]
    public async Task Save_without_changes_reports_that_nothing_happened()
    {
        var vm = CreateEditor();
        await vm.LoadCommand.ExecuteAsync(null);

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Null(_smb.SavedText);
        Assert.Equal("No changes to save.", vm.StatusMessage);
    }

    [Fact]
    public async Task Save_propagates_a_write_failure_without_clearing_the_dirty_state()
    {
        var vm = CreateEditor();
        await vm.LoadCommand.ExecuteAsync(null);
        vm.Text = "listen=8080\n";
        _smb.FailOnWrite = new IOException("Access is denied.");

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Contains("Save failed", vm.StatusMessage);
        Assert.Contains("Access is denied", vm.StatusMessage);
        Assert.True(vm.HasUnsavedChanges);
    }

    [Fact]
    public async Task Reload_keeps_edits_when_the_discard_prompt_is_declined()
    {
        var vm = CreateEditor();
        await vm.LoadCommand.ExecuteAsync(null);
        vm.Text = "edited\n";
        vm.RequestConfirm += (_, _) => Task.FromResult(false);

        await vm.ReloadCommand.ExecuteAsync(null);

        Assert.Equal("edited\n", vm.Text);
        Assert.True(vm.HasUnsavedChanges);
    }

    [Fact]
    public async Task Reload_replaces_edits_after_confirmation()
    {
        var vm = CreateEditor();
        await vm.LoadCommand.ExecuteAsync(null);
        vm.Text = "edited\n";
        vm.RequestConfirm += (_, _) => Task.FromResult(true);

        await vm.ReloadCommand.ExecuteAsync(null);

        Assert.Equal("listen=80\n", vm.Text);
        Assert.False(vm.HasUnsavedChanges);
    }

    [Fact]
    public async Task ConfirmClose_returns_false_while_unsaved_changes_are_declined()
    {
        var vm = CreateEditor();
        await vm.LoadCommand.ExecuteAsync(null);
        vm.Text = "edited\n";
        vm.RequestConfirm += (_, _) => Task.FromResult(false);

        Assert.False(await vm.ConfirmCloseAsync());
    }

    [Fact]
    public async Task ConfirmClose_returns_true_when_the_document_is_clean()
    {
        var vm = CreateEditor();
        await vm.LoadCommand.ExecuteAsync(null);

        Assert.True(await vm.ConfirmCloseAsync());
    }

    [Fact]
    public async Task Load_failure_is_reported_and_leaves_the_editor_read_only()
    {
        _smb.FailOnRead = new InvalidOperationException("\"setup.exe\" looks like a binary file. Only text files can be edited here.");
        var vm = CreateEditor();

        await vm.LoadCommand.ExecuteAsync(null);

        Assert.False(vm.IsLoaded);
        Assert.False(vm.CanSave);
        Assert.Contains("binary file", vm.StatusMessage);
    }

    private sealed class FakeTextService : ISmbConnectionService
    {
        public string Content { get; set; } = "listen=80\n";
        public string? SavedText { get; private set; }
        public Exception? FailOnRead { get; set; }
        public Exception? FailOnWrite { get; set; }

        public bool IsConnected => true;
        public string? ConnectedUncRoot => @"\\10.0.0.5\Data";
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

        public Task<RemoteTextDocument> ReadTextFileAsync(string filePath, CancellationToken cancellationToken = default)
        {
            if (FailOnRead is not null)
            {
                return Task.FromException<RemoteTextDocument>(FailOnRead);
            }

            return Task.FromResult(new RemoteTextDocument
            {
                FullPath = filePath,
                Text = Content,
                EncodingName = "utf-8",
                HasBom = false,
                LineEnding = "\n",
                SizeBytes = Content.Length
            });
        }

        public Task WriteTextFileAsync(RemoteTextDocument document, string text, CancellationToken cancellationToken = default)
        {
            if (FailOnWrite is not null)
            {
                return Task.FromException(FailOnWrite);
            }

            SavedText = text;
            Content = text;
            return Task.CompletedTask;
        }
    }
}
