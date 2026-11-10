using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using SmbFleetBrowser.Models;
using SmbFleetBrowser.ViewModels;

namespace SmbFleetBrowser.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        vm.RequestHostEditor += ShowHostEditorAsync;
        vm.RequestCsvFile += PickCsvFileAsync;
        vm.RequestUploadFiles += PickUploadFilesAsync;
        vm.RequestUploadFolder += PickUploadFolderAsync;
        vm.RequestConfirm += ConfirmAsync;
        vm.RequestFileEditor += ShowFileEditorAsync;
        vm.RequestVncViewer += ShowVncViewerAsync;
        vm.RequestClearHostSelection += ClearHostSelection;
        _ = vm.RefreshAllCommand.ExecuteAsync(null);
    }

    private void OnHostsSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (DataContext is not MainViewModel vm || sender is not ListBox listBox)
        {
            return;
        }

        var selected = listBox.SelectedItems is null
            ? []
            : listBox.SelectedItems.OfType<HostListItemViewModel>().ToList();
        vm.SyncHostSelection(selected);
    }

    private void ClearHostSelection()
    {
        if (HostsListBox.SelectedItems is not null)
        {
            HostsListBox.SelectedItems.Clear();
        }
    }

    private async Task<IReadOnlyList<string>?> PickUploadFilesAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Upload to current folder",
            AllowMultiple = true,
            FileTypeFilter = [FilePickerFileTypes.All]
        });

        var paths = files
            .Select(f => f.TryGetLocalPath())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p!)
            .ToList();

        return paths.Count == 0 ? null : paths;
    }

    private async Task<string?> PickUploadFolderAsync()
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Upload folder to this location",
            AllowMultiple = false
        });

        return folders.Count == 0 ? null : folders[0].TryGetLocalPath();
    }

    private async Task<bool> ConfirmAsync(string title, string message)
    {
        var dialog = new ConfirmWindow(title, message)
        {
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };

        return await dialog.ShowDialog<bool>(this);
    }

    private async Task<bool> ShowHostEditorAsync(HostEditorViewModel editor)
    {
        var window = new HostEditorWindow
        {
            DataContext = editor,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };

        return await window.ShowDialog<bool>(this);
    }

    private async Task<string?> PickCsvFileAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import hosts CSV",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("CSV") { Patterns = ["*.csv"] },
                FilePickerFileTypes.All
            ]
        });

        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    private void OnFilesDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is not MainViewModel vm || vm.SelectedFile is not { } entry)
        {
            return;
        }

        // Files open in the remote editor; folders navigate.
        _ = entry.IsDirectory
            ? vm.OpenFileEntryCommand.ExecuteAsync(entry)
            : vm.EditEntryCommand.ExecuteAsync(entry);
    }

    private async Task<bool> ShowFileEditorAsync(FileEditorViewModel editor)
    {
        var window = new FileEditorWindow
        {
            DataContext = editor,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };

        return await window.ShowDialog<bool>(this);
    }

    private Task ShowVncViewerAsync(HostRecord record)
    {
        // Non-modal: the file browser stays usable while the remote desktop window is open.
        var viewer = new VncViewerWindow
        {
            DataContext = new VncViewerViewModel(record)
        };

        viewer.Show(this);
        return Task.CompletedTask;
    }
}
