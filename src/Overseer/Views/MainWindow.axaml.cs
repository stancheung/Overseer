using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Overseer.Models;
using Overseer.ViewModels;

namespace Overseer.Views;

public partial class MainWindow : Window
{
    private FleetMonitorWindow? _fleetMonitor;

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
        vm.RequestExportCsvPath += PickExportCsvPathAsync;
        vm.RequestUploadFiles += PickUploadFilesAsync;
        vm.RequestUploadFolder += PickUploadFolderAsync;
        vm.RequestDownloadFolder += PickDownloadFolderAsync;
        vm.RequestConfirm += ConfirmAsync;
        vm.RequestFileEditor += ShowFileEditorAsync;
        vm.RequestVncViewer += ShowVncViewerAsync;
        vm.RequestSshTerminal += ShowSshTerminalAsync;
        vm.RequestFleetMonitor += ShowFleetMonitorAsync;
        vm.RequestClearHostSelection += ClearHostSelection;
        vm.RequestClearFileSelection += ClearFileListSelection;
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

    private void OnFilesSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (DataContext is not MainViewModel vm || sender is not ListBox listBox)
        {
            return;
        }

        var selected = listBox.SelectedItems is null
            ? []
            : listBox.SelectedItems.OfType<SmbFileItemViewModel>().ToList();
        vm.SyncFileSelection(selected);
    }

    private void ClearFileListSelection()
    {
        if (FilesListBox.SelectedItems is not null)
        {
            FilesListBox.SelectedItems.Clear();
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

    private async Task<string?> PickDownloadFolderAsync()
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Download to this folder",
            AllowMultiple = false
        });

        return folders.Count == 0 ? null : folders[0].TryGetLocalPath();
    }

    private void OnAddressBarKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || DataContext is not MainViewModel vm)
        {
            return;
        }

        e.Handled = true;
        _ = vm.NavigateAddressBarCommand.ExecuteAsync(null);
    }

    private void OnFilesDragOver(object? sender, DragEventArgs e)
    {
        if (DataContext is not MainViewModel vm || !vm.CanTransferFiles)
        {
            e.DragEffects = DragDropEffects.None;
            return;
        }

        e.DragEffects = e.DataTransfer.Contains(DataFormat.File)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
    }

    private async void OnFilesDrop(object? sender, DragEventArgs e)
    {
        if (DataContext is not MainViewModel vm || !vm.CanTransferFiles || !e.DataTransfer.Contains(DataFormat.File))
        {
            return;
        }

        var paths = new List<string>();
        foreach (var item in e.DataTransfer.TryGetFiles() ?? [])
        {
            var path = item.TryGetLocalPath() ?? item.Path.LocalPath;
            if (string.IsNullOrWhiteSpace(path))
            {
                continue;
            }

            if (File.Exists(path) || Directory.Exists(path))
            {
                paths.Add(path);
            }
        }

        if (paths.Count == 0)
        {
            return;
        }

        await vm.UploadDroppedPathsAsync(paths);
    }

    private async Task<bool> ConfirmAsync(string title, string message)
    {
        var isDelete = title.Contains("Delete", StringComparison.OrdinalIgnoreCase);
        var dialog = new ConfirmWindow(title, message, isDelete ? "Delete" : "Confirm", destructive: isDelete)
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

    private async Task<string?> PickExportCsvPathAsync()
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export hosts CSV",
            SuggestedFileName = "hosts.csv",
            DefaultExtension = "csv",
            FileTypeChoices =
            [
                new FilePickerFileType("CSV") { Patterns = ["*.csv"] },
                FilePickerFileTypes.All
            ]
        });

        return file?.TryGetLocalPath();
    }

    private void OnFilesDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        var entry = FindFileItem(e.Source) ?? vm.SelectedFile;
        if (entry is null)
        {
            return;
        }

        // Shares and folders navigate; files open in the remote editor.
        _ = entry.IsDirectory
            ? vm.OpenFileEntryCommand.ExecuteAsync(entry)
            : vm.EditEntryCommand.ExecuteAsync(entry);
    }

    private static SmbFileItemViewModel? FindFileItem(object? source)
    {
        var current = source as StyledElement;
        while (current is not null)
        {
            if (current is ListBoxItem { DataContext: SmbFileItemViewModel file })
            {
                return file;
            }

            current = current.Parent;
        }

        return null;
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

    private Task ShowFleetMonitorAsync()
    {
        if (DataContext is not MainViewModel vm)
        {
            return Task.CompletedTask;
        }

        if (_fleetMonitor is { } open)
        {
            if (open.WindowState == WindowState.Minimized)
            {
                open.WindowState = WindowState.Normal;
            }

            open.Activate();
            return Task.CompletedTask;
        }

        var monitor = new FleetMonitorWindow
        {
            DataContext = vm.CreateFleetMonitor()
        };
        monitor.Closed += (_, _) =>
        {
            if (ReferenceEquals(_fleetMonitor, monitor))
            {
                _fleetMonitor = null;
            }
        };
        _fleetMonitor = monitor;
        monitor.Show(this);
        return Task.CompletedTask;
    }

    private Task ShowSshTerminalAsync(HostRecord record)
    {
        try
        {
            // Non-modal: keep the fleet browser usable while an SSH session is open.
            // Connection failures are handled inside the terminal window; opening must not throw.
            var terminal = new SshTerminalWindow
            {
                DataContext = new SshTerminalViewModel(record)
            };

            terminal.Show(this);
        }
        catch (Exception ex)
        {
            if (DataContext is MainViewModel vm)
            {
                vm.StatusMessage = $"SSH failed: {SshTerminalViewModel.FormatException(ex)}";
            }
        }

        return Task.CompletedTask;
    }
}
