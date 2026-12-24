using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Overseer.Data;
using Overseer.Models;
using Overseer.Services;

namespace Overseer.ViewModels;

public partial class MainViewModel : ViewModelBase
{
    private readonly HostRepository _repository;
    private readonly ISmbConnectionService _smb;
    private readonly ISftpConnectionService _sftp;
    private HostRecord? _connectedHost;
    private string? _currentDirectoryUnc;
    private string? _configuredShareRoot;
    private string? _pendingNavigationUnc;
    private CancellationTokenSource? _busyCts;

    internal Task ConnectTask { get; private set; } = Task.CompletedTask;
    private int _transferGeneration;

    [ObservableProperty]
    private bool _useExternalVncViewer = ViewerSettings.Load().UseExternalVncViewer;

    [ObservableProperty]
    private BrowseProtocol _fileProtocol = ViewerSettings.Load().FileProtocol;

    partial void OnUseExternalVncViewerChanged(bool value) => PersistViewerSettings();

    partial void OnFileProtocolChanged(BrowseProtocol value)
    {
        PersistViewerSettings();
        OnPropertyChanged(nameof(IsSmbProtocol));
        OnPropertyChanged(nameof(IsSftpProtocol));
        OnPropertyChanged(nameof(AddressPlaceholder));
        OnPropertyChanged(nameof(ProtocolStatusLabel));
        RaiseBrowseState();
        _ = SwitchProtocolAsync();
    }

    public bool IsSmbProtocol
    {
        get => FileProtocol == BrowseProtocol.Smb;
        set
        {
            if (value)
            {
                FileProtocol = BrowseProtocol.Smb;
            }
        }
    }

    public bool IsSftpProtocol
    {
        get => FileProtocol == BrowseProtocol.Sftp;
        set
        {
            if (value)
            {
                FileProtocol = BrowseProtocol.Sftp;
            }
        }
    }

    public string AddressPlaceholder => FileProtocol == BrowseProtocol.Sftp
        ? "/home/user/folder"
        : "\\\\server\\share\\folder";

    public string ProtocolStatusLabel => FileProtocol == BrowseProtocol.Sftp
        ? "DPAPI (current user) · SQLite · SSH/SFTP · VNC"
        : "DPAPI (current user) · SQLite · TCP 445 · VNC 5900";

    private IRemoteFileSession ActiveFiles => FileProtocol == BrowseProtocol.Sftp ? _sftp : _smb;

    public MainViewModel(HostRepository repository, ISmbConnectionService smb, ISftpConnectionService sftp)
    {
        _repository = repository;
        _smb = smb;
        _sftp = sftp;
        Files.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(IsEmpty));
            OnPropertyChanged(nameof(FileCountLabel));
        };
        Hosts.CollectionChanged += (_, _) => RaiseFleetStats();
        LoadHosts();
    }

    private void PersistViewerSettings()
    {
        new ViewerSettings
        {
            UseExternalVncViewer = UseExternalVncViewer,
            FileProtocol = FileProtocol,
            SendSystemShortcuts = ViewerSettings.Load().SendSystemShortcuts
        }.Save();
    }

    public ObservableCollection<HostListItemViewModel> Hosts { get; } = [];
    public ObservableCollection<SmbFileItemViewModel> Files { get; } = [];

    [ObservableProperty]
    private HostListItemViewModel? _selectedHost;

    private IReadOnlyList<HostListItemViewModel> _selectedHosts = [];
    private IReadOnlyList<SmbFileItemViewModel> _selectedFiles = [];

    [ObservableProperty]
    private SmbFileItemViewModel? _selectedFile;

    [ObservableProperty]
    private string _statusMessage = "Select a host to connect.";

    [ObservableProperty]
    private string _addressBar = string.Empty;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private bool _isTransferring;

    [ObservableProperty]
    private string _transferLabel = string.Empty;

    [ObservableProperty]
    private double _transferPercent;

    [ObservableProperty]
    private string _transferDetail = string.Empty;

    public bool ShowReadyStatus => !IsTransferring;

    public bool ShowWorkingBadge => IsBusy && !IsTransferring;

    partial void OnIsBusyChanged(bool value) => OnPropertyChanged(nameof(ShowWorkingBadge));

    partial void OnIsTransferringChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowReadyStatus));
        OnPropertyChanged(nameof(ShowWorkingBadge));
        CancelTransferCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(IsTransferring))]
    private void CancelTransfer() => _busyCts?.Cancel();

    public int TotalHosts => Hosts.Count;
    public int OnlineCount => Hosts.Count(h => h.Reachability is HostReachability.Online or HostReachability.Connected);
    public int ConnectedCount => Hosts.Count(h => h.Reachability == HostReachability.Connected);
    public bool HasNoHosts => Hosts.Count == 0;
    public bool IsEmpty => Files.Count == 0;
    public string FileCountLabel
    {
        get
        {
            var entries = Files.Count == 0 ? "No entries" : $"{Files.Count} entries";
            var selected = ResolveSelectedFiles().Count;
            return selected > 1 ? $"{selected} selected · {entries}" : entries;
        }
    }

    public bool IsConnectedToHost => _connectedHost is not null && ActiveFiles.IsConnected;
    public bool IsShareListView =>
        FileProtocol == BrowseProtocol.Smb
        && _currentDirectoryUnc is not null
        && UncPathBuilder.IsServerUnc(_currentDirectoryUnc);
    public bool CanTransferFiles => IsConnectedToHost && _currentDirectoryUnc is not null && !IsShareListView;
    public bool CanDownload => CanTransferFiles && ResolveSelectedFiles().Any(entry => !entry.IsShare);
    public bool CanOpenInExplorer => FileProtocol == BrowseProtocol.Smb && _currentDirectoryUnc is not null;

    public event Func<HostEditorViewModel, Task<bool>>? RequestHostEditor;
    public event Func<Task<string?>>? RequestCsvFile;
    public event Func<Task<string?>>? RequestExportCsvPath;
    public event Func<Task<IReadOnlyList<string>?>>? RequestUploadFiles;
    public event Func<Task<string?>>? RequestUploadFolder;
    public event Func<Task<string?>>? RequestDownloadFolder;
    public event Func<string, string, Task<bool>>? RequestConfirm;
    public event Func<FileEditorViewModel, Task<bool>>? RequestFileEditor;
    public event Func<HostRecord, Task>? RequestVncViewer;
    public event Func<HostRecord, Task>? RequestSshTerminal;
    public event Func<Task>? RequestFleetMonitor;
    public event Action? RequestClearHostSelection;
    public event Action? RequestClearFileSelection;

    partial void OnSelectedHostChanged(HostListItemViewModel? value)
    {
        if (value is not null)
        {
            ConnectTask = ConnectToHostAsync(value);
        }
    }

    partial void OnSelectedFileChanged(SmbFileItemViewModel? value)
    {
        OnPropertyChanged(nameof(CanDownload));
        OnPropertyChanged(nameof(FileCountLabel));
        DownloadSelectedEntryCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Called from the fleet <see cref="Avalonia.Controls.ListBox"/> when the multi-selection changes.</summary>
    public void SyncHostSelection(IReadOnlyList<HostListItemViewModel> selected)
    {
        _selectedHosts = selected;
    }

    /// <summary>Called from the file <see cref="Avalonia.Controls.ListBox"/> when the multi-selection changes.</summary>
    public void SyncFileSelection(IReadOnlyList<SmbFileItemViewModel> selected)
    {
        _selectedFiles = selected;
        OnPropertyChanged(nameof(CanDownload));
        OnPropertyChanged(nameof(FileCountLabel));
        DownloadSelectedEntryCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void LoadHosts()
    {
        foreach (var existing in Hosts)
        {
            existing.PropertyChanged -= OnHostPropertyChanged;
        }

        Hosts.Clear();
        foreach (var record in _repository.GetAll())
        {
            var item = new HostListItemViewModel
            {
                Id = record.Id,
                IpAddress = record.IpAddress,
                DisplayName = record.DisplayName,
                SharePath = record.SharePath
            };
            item.PropertyChanged += OnHostPropertyChanged;
            Hosts.Add(item);
        }

        RaiseFleetStats();

        StatusMessage = Hosts.Count == 0
            ? "No hosts yet. Add one or import CSV."
            : $"{Hosts.Count} host(s) loaded.";
    }

    private void OnHostPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(HostListItemViewModel.Reachability))
        {
            RaiseFleetStats();
        }
    }

    private void RaiseFleetStats()
    {
        OnPropertyChanged(nameof(TotalHosts));
        OnPropertyChanged(nameof(OnlineCount));
        OnPropertyChanged(nameof(ConnectedCount));
        OnPropertyChanged(nameof(HasNoHosts));
    }

    public FleetMonitorViewModel CreateFleetMonitor() =>
        new(_repository, AppServices.CreatePasswordProtector());

    [RelayCommand]
    private Task OpenMonitorAsync() => RequestFleetMonitor?.Invoke() ?? Task.CompletedTask;

    [RelayCommand]
    private async Task RefreshAllAsync()
    {
        await ProbeAllHostsAsync();
        if (_connectedHost is not null && _currentDirectoryUnc is not null)
        {
            await ReloadDirectoryAsync();
        }
    }

    [RelayCommand]
    private async Task DisconnectAsync()
    {
        try
        {
            await RunBusyAsync(async ct =>
            {
                await _smb.DisconnectAsync(ct);
                await _sftp.DisconnectAsync(ct);
                _connectedHost = null;
                _currentDirectoryUnc = null;
                _configuredShareRoot = null;
                Files.Clear();
                ClearFileSelection();
                AddressBar = string.Empty;
                ResetHostConnectionStates();
                RaiseBrowseState();
                StatusMessage = "Disconnected.";
            });
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
        }
    }

    [RelayCommand]
    private async Task AddHostAsync()
    {
        var editor = new HostEditorViewModel();
        if (RequestHostEditor is null || !await RequestHostEditor(editor))
        {
            return;
        }

        if (!editor.TryValidate(out var error))
        {
            StatusMessage = error ?? "Validation failed.";
            return;
        }

        _repository.Insert(ToUpsert(editor));
        LoadHosts();
        await ProbeAllHostsAsync();
        StatusMessage = "Host added.";
    }

    [RelayCommand]
    private async Task EditHostAsync()
    {
        if (SelectedHost is null)
        {
            StatusMessage = "Select a host to edit.";
            return;
        }

        var record = _repository.GetById(SelectedHost.Id);
        if (record is null)
        {
            StatusMessage = "Host not found in database.";
            LoadHosts();
            return;
        }

        var editor = new HostEditorViewModel
        {
            IsEdit = true,
            IpAddress = record.IpAddress,
            Username = record.Username,
            Password = record.Password,
            SharePath = record.SharePath,
            DisplayName = record.DisplayName,
            Domain = record.Domain,
            VncPort = record.VncPort?.ToString() ?? string.Empty,
            VncPassword = record.VncPassword ?? string.Empty,
            SshPort = record.SshPort?.ToString() ?? string.Empty,
            SshUsername = record.SshUsername ?? string.Empty,
            SshPassword = record.SshPassword ?? string.Empty,
            SftpHomePath = record.SftpHomePath ?? string.Empty
        };

        if (RequestHostEditor is null || !await RequestHostEditor(editor))
        {
            return;
        }

        if (!editor.TryValidate(out var error))
        {
            StatusMessage = error ?? "Validation failed.";
            return;
        }

        _repository.Update(record.Id, ToUpsert(editor));
        LoadHosts();
        await ProbeAllHostsAsync();
        StatusMessage = "Host updated.";
    }

    [RelayCommand]
    private async Task DeleteHostAsync()
    {
        var targets = ResolveDeleteHostTargets();
        if (targets.Count == 0)
        {
            StatusMessage = "Select a host to delete.";
            return;
        }

        if (RequestConfirm is null)
        {
            StatusMessage = "Confirmation is not available.";
            return;
        }

        var title = targets.Count == 1 ? "Delete host?" : $"Delete {targets.Count} hosts?";
        if (!await RequestConfirm(title, BuildDeleteHostsConfirmMessage(targets)))
        {
            StatusMessage = "Delete cancelled.";
            return;
        }

        var deleteIds = targets.Select(h => h.Id).ToHashSet();
        if (_connectedHost is not null && deleteIds.Contains(_connectedHost.Id))
        {
            await DisconnectAsync();
        }

        foreach (var host in targets)
        {
            host.PropertyChanged -= OnHostPropertyChanged;
            _repository.Delete(host.Id);
            Hosts.Remove(host);
        }

        _selectedHosts = [];
        SelectedHost = null;
        RequestClearHostSelection?.Invoke();
        RaiseFleetStats();
        StatusMessage = targets.Count == 1 ? "Host deleted." : $"{targets.Count} hosts deleted.";
    }

    private IReadOnlyList<HostListItemViewModel> ResolveDeleteHostTargets()
    {
        if (_selectedHosts.Count > 0)
        {
            return _selectedHosts;
        }

        return SelectedHost is not null ? [SelectedHost] : [];
    }

    private static string BuildDeleteHostsConfirmMessage(IReadOnlyList<HostListItemViewModel> hosts)
    {
        if (hosts.Count == 1)
        {
            var host = hosts[0];
            var label = string.IsNullOrWhiteSpace(host.DisplayName)
                ? host.IpAddress
                : $"{host.DisplayName} ({host.IpAddress})";
            return $"\"{label}\" will be removed from the fleet database. This cannot be undone.";
        }

        var names = hosts
            .Select(h => string.IsNullOrWhiteSpace(h.DisplayName) ? h.IpAddress : h.DisplayName)
            .ToList();
        var listed = names.Count <= 5
            ? string.Join(", ", names)
            : string.Join(", ", names.Take(5)) + $", and {names.Count - 5} more";

        return $"{hosts.Count} hosts will be removed from the fleet database ({listed}). This cannot be undone.";
    }

    [RelayCommand]
    private async Task ImportCsvAsync()
    {
        if (RequestCsvFile is null)
        {
            StatusMessage = "CSV picker is not available.";
            return;
        }

        var path = await RequestCsvFile();
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            var text = await File.ReadAllTextAsync(path);
            var hosts = CsvHostImporter.Parse(text);
            var result = _repository.ImportMany(hosts);
            LoadHosts();
            await ProbeAllHostsAsync();
            StatusMessage = result.Updated == 0
                ? $"Imported {result.Inserted} host(s) from CSV."
                : $"Imported {result.Inserted} new host(s) and updated {result.Updated} existing one(s).";
        }
        catch (Exception ex)
        {
            StatusMessage = $"CSV import failed: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task ExportHostsCsvAsync()
    {
        if (RequestExportCsvPath is null)
        {
            StatusMessage = "CSV export is not available.";
            return;
        }

        var path = await RequestExportCsvPath();
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            var csv = CsvHostExporter.Export(_repository.GetAll());
            await File.WriteAllTextAsync(path, csv);
            StatusMessage = $"Exported {Hosts.Count} host(s) to CSV.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"CSV export failed: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task ExportCsvTemplateAsync()
    {
        if (RequestExportCsvPath is null)
        {
            StatusMessage = "CSV export is not available.";
            return;
        }

        var path = await RequestExportCsvPath();
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            await File.WriteAllTextAsync(path, CsvHostExporter.BuildTemplate());
            StatusMessage = "Exported CSV template.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Template export failed: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task OpenSelectedEntryAsync()
    {
        if (SelectedFile is not { IsDirectory: true })
        {
            return;
        }

        await OpenDirectoryEntryAsync(SelectedFile);
    }

    [RelayCommand]
    private async Task NavigateUpAsync()
    {
        if (_connectedHost is null || _currentDirectoryUnc is null)
        {
            return;
        }

        if (FileProtocol == BrowseProtocol.Sftp)
        {
            var parent = SftpPathBuilder.GetParent(_currentDirectoryUnc);
            if (SftpPathBuilder.PathsEqual(parent, _currentDirectoryUnc))
            {
                return;
            }

            _currentDirectoryUnc = parent;
            await ReloadDirectoryAsync();
            return;
        }

        if (UncPathBuilder.IsShareRootUnc(_currentDirectoryUnc))
        {
            var atConfiguredRoot = _configuredShareRoot is not null
                                   && UncPathBuilder.PathsEqual(_currentDirectoryUnc, _configuredShareRoot);

            if (!atConfiguredRoot)
            {
                _currentDirectoryUnc = UncPathBuilder.BuildServerUnc(_connectedHost.IpAddress);
                await ReloadDirectoryAsync();
            }

            return;
        }

        if (UncPathBuilder.IsServerUnc(_currentDirectoryUnc))
        {
            return;
        }

        var parentUnc = UncPathBuilder.GetParentUnc(_currentDirectoryUnc);
        if (string.IsNullOrEmpty(parentUnc))
        {
            return;
        }

        _currentDirectoryUnc = parentUnc;
        await ReloadDirectoryAsync();
    }

    [RelayCommand]
    private async Task NavigateAddressBarAsync()
    {
        var input = AddressBar.Trim();
        if (string.IsNullOrEmpty(input))
        {
            StatusMessage = FileProtocol == BrowseProtocol.Sftp
                ? "Enter an absolute path (for example /home/user)."
                : "Enter a UNC path.";
            return;
        }

        if (FileProtocol == BrowseProtocol.Sftp)
        {
            if (_connectedHost is null)
            {
                StatusMessage = "Connect to a host first.";
                return;
            }

            await NavigateToSftpPathAsync(input);
            return;
        }

        if (!UncPathBuilder.TryParseUnc(input, out _))
        {
            StatusMessage = "Enter a valid UNC path (for example \\\\192.168.1.10\\Share\\Folder).";
            return;
        }

        if (_connectedHost is not null
            && UncPathBuilder.TryParseUnc(input, out var parsed)
            && string.Equals(parsed.Server, _connectedHost.IpAddress, StringComparison.OrdinalIgnoreCase))
        {
            await NavigateToUncAsync(input);
            return;
        }

        var fleetHost = Hosts.FirstOrDefault(h =>
            UncPathBuilder.TryParseUnc(input, out var p)
            && string.Equals(p.Server, h.IpAddress, StringComparison.OrdinalIgnoreCase));

        if (fleetHost is null)
        {
            StatusMessage = "That server is not in the fleet. Add the host first — credentials are not invented.";
            return;
        }

        _pendingNavigationUnc = UncPathBuilder.NormalizeUnc(input);
        SelectedHost = fleetHost;
    }

    [RelayCommand]
    private async Task OpenFileEntryAsync(SmbFileItemViewModel? entry)
    {
        if (entry is not { IsDirectory: true })
        {
            return;
        }

        SelectedFile = entry;
        await OpenDirectoryEntryAsync(entry);
    }

    [RelayCommand(CanExecute = nameof(CanDownload))]
    private async Task DownloadSelectedEntryAsync()
    {
        var targets = ResolveSelectedFiles().Where(entry => !entry.IsShare).ToList();
        if (targets.Count == 0)
        {
            StatusMessage = "Select a file or folder to download.";
            return;
        }

        if (RequestDownloadFolder is null)
        {
            StatusMessage = "Folder picker is not available.";
            return;
        }

        var destinationRoot = await RequestDownloadFolder();
        if (string.IsNullOrWhiteSpace(destinationRoot))
        {
            return;
        }

        var planned = new List<SmbFileItemViewModel>();
        var skipped = 0;
        foreach (var entry in targets)
        {
            var localTarget = entry.IsDirectory
                ? (FileProtocol == BrowseProtocol.Sftp
                    ? SftpPathBuilder.CombineDownloadDirectory(destinationRoot, entry.FullPath)
                    : UncPathBuilder.CombineDownloadDirectory(destinationRoot, entry.FullPath))
                : (FileProtocol == BrowseProtocol.Sftp
                    ? SftpPathBuilder.CombineDownloadFile(destinationRoot, entry.FullPath)
                    : UncPathBuilder.CombineDownloadFile(destinationRoot, entry.FullPath));

            if (File.Exists(localTarget) || Directory.Exists(localTarget))
            {
                var replace = RequestConfirm is not null
                              && await RequestConfirm(
                                  entry.IsDirectory ? "Folder already exists?" : "Replace existing file?",
                                  entry.IsDirectory
                                      ? $"\"{entry.Name}\" already exists in the destination. Merge the download into it? Files with the same name will be replaced."
                                      : $"\"{entry.Name}\" already exists in the destination. Replace it?");

                if (!replace)
                {
                    if (targets.Count == 1)
                    {
                        StatusMessage = "Download cancelled.";
                        return;
                    }

                    skipped++;
                    continue;
                }
            }

            planned.Add(entry);
        }

        var downloaded = 0;
        var failures = new List<string>();
        var progress = BeginTransfer("Downloading");
        try
        {
            await RunBusyAsync(async ct =>
            {
                foreach (var entry in planned)
                {
                    try
                    {
                        if (entry.IsDirectory)
                        {
                            await ActiveFiles.DownloadDirectoryAsync(entry.FullPath, destinationRoot, overwrite: true, progress, ct);
                        }
                        else
                        {
                            await ActiveFiles.DownloadFileAsync(entry.FullPath, destinationRoot, overwrite: true, progress, ct);
                        }

                        downloaded++;
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        failures.Add($"{entry.Name}: {ex.Message}");
                    }
                }
            });
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Download cancelled.";
            return;
        }
        catch (Exception ex)
        {
            StatusMessage = $"Download failed: {ex.Message}";
            return;
        }
        finally
        {
            ClearTransfer();
        }

        if (targets.Count == 1 && downloaded == 1 && failures.Count == 0)
        {
            var entry = targets[0];
            StatusMessage = entry.IsDirectory
                ? $"Downloaded folder \"{entry.Name}\"."
                : $"Downloaded \"{entry.Name}\".";
            return;
        }

        if (targets.Count == 1 && failures.Count > 0)
        {
            StatusMessage = $"Download failed: {failures[0]}";
            return;
        }

        StatusMessage = BuildTransferSummary("downloaded", downloaded, skipped, failures);
    }

    [RelayCommand]
    private Task OpenInExplorerAsync()
    {
        if (FileProtocol == BrowseProtocol.Sftp)
        {
            StatusMessage = "Open in Explorer is only available for SMB paths.";
            return Task.CompletedTask;
        }

        if (_currentDirectoryUnc is null)
        {
            StatusMessage = "Connect to a host before opening Explorer.";
            return Task.CompletedTask;
        }

        if (!OperatingSystem.IsWindows())
        {
            StatusMessage = "Opening in Explorer is only supported on Windows.";
            return Task.CompletedTask;
        }

        ExplorerLauncher.OpenUnc(_currentDirectoryUnc, out var error);
        StatusMessage = error ?? $"Opened {_currentDirectoryUnc} in Explorer.";
        return Task.CompletedTask;
    }

    public async Task UploadDroppedPathsAsync(IReadOnlyList<string> paths)
    {
        if (!CanTransferFiles || paths.Count == 0)
        {
            return;
        }

        var summary = BuildDropUploadSummary(paths);
        if (RequestConfirm is not null
            && !await RequestConfirm("Upload items?", $"Upload to {_currentDirectoryUnc}:\n{summary}"))
        {
            StatusMessage = "Upload cancelled.";
            return;
        }

        await UploadPathsCoreAsync(paths);
    }

    [RelayCommand]
    private async Task UploadFilesAsync()
    {
        if (!CanTransferFiles)
        {
            StatusMessage = IsShareListView
                ? "Open a share folder before uploading."
                : "Connect to a host before uploading.";
            return;
        }

        if (RequestUploadFiles is null)
        {
            StatusMessage = "File picker is not available.";
            return;
        }

        var paths = await RequestUploadFiles();
        if (paths is null || paths.Count == 0)
        {
            return;
        }

        await UploadPathsCoreAsync(paths);
    }

    [RelayCommand]
    private async Task UploadFolderAsync()
    {
        if (!CanTransferFiles)
        {
            StatusMessage = IsShareListView
                ? "Open a share folder before uploading."
                : "Connect to a host before uploading.";
            return;
        }

        if (RequestUploadFolder is null)
        {
            StatusMessage = "Folder picker is not available.";
            return;
        }

        var path = await RequestUploadFolder();
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        var folder = _currentDirectoryUnc!;
        var folderName = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(folderName))
        {
            StatusMessage = "Could not determine the folder name.";
            return;
        }

        try
        {
            var destination = UncPathBuilder.CombineUnc(folder, folderName);
            if (await ActiveFiles.ExistsAsync(destination))
            {
                var merge = RequestConfirm is not null
                            && await RequestConfirm(
                                "Folder already exists?",
                                $"\"{folderName}\" already exists in this folder. Merge the upload into it? Files with the same name will be replaced.");

                if (!merge)
                {
                    StatusMessage = "Folder upload cancelled.";
                    return;
                }
            }

            var progress = BeginTransfer("Uploading");
            await RunBusyAsync(ct => ActiveFiles.UploadDirectoryAsync(path, folder, overwrite: true, progress, ct));
            await ReloadDirectoryAsync();
            StatusMessage = $"Uploaded folder \"{folderName}\".";
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Folder upload cancelled.";
            await ReloadDirectoryAsync();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Folder upload failed: {ex.Message}";
        }
        finally
        {
            ClearTransfer();
        }
    }

    [RelayCommand]
    private async Task DeleteSelectedEntryAsync()
    {
        var selected = ResolveSelectedFiles();
        var targets = selected.Where(entry => !entry.IsShare).ToList();
        if (targets.Count == 0)
        {
            StatusMessage = selected.Count > 0
                ? "Disk shares cannot be deleted from the share list."
                : "Select a file or folder to delete.";
            return;
        }

        if (targets.Count == 1)
        {
            await DeleteSingleEntryAsync(targets[0]);
            return;
        }

        await DeleteManyEntriesAsync(targets);
    }

    private async Task DeleteSingleEntryAsync(SmbFileItemViewModel entry)
    {
        if (RequestConfirm is null)
        {
            StatusMessage = "Confirmation is not available.";
            return;
        }

        var title = entry.IsDirectory ? "Delete folder?" : "Delete file?";
        var recursive = false;
        var detail = $"\"{entry.Name}\" will be permanently deleted from this share.";

        if (entry.IsDirectory)
        {
            try
            {
                var children = await ActiveFiles.ListDirectoryAsync(entry.FullPath);
                if (children.Count > 0)
                {
                    recursive = true;
                    detail = $"\"{entry.Name}\" contains {children.Count} item(s). The folder and everything inside it will be permanently deleted from this share.";
                }
                else
                {
                    detail = $"The empty folder \"{entry.Name}\" will be deleted from this share.";
                }
            }
            catch (Exception ex)
            {
                StatusMessage = $"Could not inspect folder: {ex.Message}";
                return;
            }
        }

        var confirmed = await RequestConfirm(title, $"{detail} This cannot be undone.");

        if (!confirmed)
        {
            StatusMessage = "Delete cancelled.";
            return;
        }

        try
        {
            await RunBusyAsync(ct => ActiveFiles.DeleteEntryAsync(entry.ToEntry(), recursive, ct));
            ClearFileSelection();
            await ReloadDirectoryAsync();
            StatusMessage = recursive
                ? $"Deleted \"{entry.Name}\" and its contents."
                : $"Deleted \"{entry.Name}\".";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Delete failed: {ex.Message}";
        }
    }

    private async Task DeleteManyEntriesAsync(IReadOnlyList<SmbFileItemViewModel> targets)
    {
        if (RequestConfirm is null)
        {
            StatusMessage = "Confirmation is not available.";
            return;
        }

        var plans = new List<(SmbFileItemViewModel Entry, bool Recursive)>();
        try
        {
            foreach (var entry in targets)
            {
                var recursive = false;
                if (entry.IsDirectory)
                {
                    var children = await ActiveFiles.ListDirectoryAsync(entry.FullPath);
                    recursive = children.Count > 0;
                }

                plans.Add((entry, recursive));
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not inspect folder: {ex.Message}";
            return;
        }

        var confirmed = await RequestConfirm(
            $"Delete {targets.Count} items?",
            BuildDeleteFilesConfirmMessage(targets));

        if (!confirmed)
        {
            StatusMessage = "Delete cancelled.";
            return;
        }

        var deleted = 0;
        string? firstError = null;
        try
        {
            await RunBusyAsync(async ct =>
            {
                foreach (var (entry, recursive) in plans)
                {
                    try
                    {
                        await ActiveFiles.DeleteEntryAsync(entry.ToEntry(), recursive, ct);
                        deleted++;
                    }
                    catch (Exception ex)
                    {
                        firstError ??= $"{entry.Name}: {ex.Message}";
                    }
                }
            });
        }
        catch (Exception ex)
        {
            StatusMessage = $"Delete failed: {ex.Message}";
            return;
        }

        ClearFileSelection();
        await ReloadDirectoryAsync();
        StatusMessage = firstError is null
            ? $"Deleted {deleted} items."
            : $"Deleted {deleted} items. {firstError}";
    }

    [RelayCommand]
    private async Task EditSelectedEntryAsync()
    {
        var selected = ResolveSelectedFiles();
        if (selected.Count > 1)
        {
            StatusMessage = "Select a single file to edit.";
            return;
        }

        await EditEntryAsync(selected.Count == 1 ? selected[0] : null);
    }

    /// <summary>Opens the in-app text editor for a file on the share (config file editing).</summary>
    [RelayCommand]
    private async Task EditEntryAsync(SmbFileItemViewModel? entry)
    {
        entry ??= SelectedFile;

        if (entry is null)
        {
            StatusMessage = "Select a text file to edit.";
            return;
        }

        if (entry.IsShare || entry.IsDirectory)
        {
            StatusMessage = entry.IsShare
                ? "Select a file inside a share to edit."
                : "Only files can be edited. Open the folder first.";
            return;
        }

        if (RequestFileEditor is null)
        {
            StatusMessage = "The editor is not available.";
            return;
        }

        var editor = new FileEditorViewModel(ActiveFiles, entry);
        var saved = await RequestFileEditor(editor);

        if (saved && _currentDirectoryUnc is not null && ActiveFiles.IsConnected)
        {
            try
            {
                await ReloadDirectoryAsync();
                StatusMessage = $"Saved {entry.Name} to the share.";
            }
            catch (Exception ex)
            {
                StatusMessage = ex.Message;
            }
        }
    }

    /// <summary>Opens the VNC remote desktop for the selected host.</summary>
    [RelayCommand]
    private async Task RemoteDesktopAsync()
    {
        if (SelectedHost is null)
        {
            StatusMessage = "Select a host to open its desktop.";
            return;
        }

        var record = _repository.GetById(SelectedHost.Id);
        if (record is null)
        {
            StatusMessage = "Host not found in database.";
            return;
        }

        if (UseExternalVncViewer)
        {
            LaunchExternalVncViewer(record);
            return;
        }

        if (RequestVncViewer is null)
        {
            StatusMessage = "The VNC viewer is not available.";
            return;
        }

        await RequestVncViewer(record);
    }

    /// <summary>Opens an interactive SSH terminal for the selected host.</summary>
    [RelayCommand]
    private async Task OpenSshAsync()
    {
        if (SelectedHost is null)
        {
            StatusMessage = "Select a host to open SSH.";
            return;
        }

        var record = _repository.GetById(SelectedHost.Id);
        if (record is null)
        {
            StatusMessage = "Host not found in database.";
            return;
        }

        if (RequestSshTerminal is null)
        {
            StatusMessage = "The SSH terminal is not available.";
            return;
        }

        try
        {
            await RequestSshTerminal(record);
        }
        catch (Exception ex)
        {
            StatusMessage = $"SSH failed: {SshTerminalViewModel.FormatException(ex)}";
        }
    }

    private void LaunchExternalVncViewer(HostRecord record)
    {
        var exePath = UltraVncLauncher.FindVncViewer();
        if (exePath is null)
        {
            StatusMessage = "UltraVNC vncviewer.exe was not found; tick off the UltraVNC option to use the built-in viewer.";
            return;
        }

        try
        {
            UltraVncLauncher.Launch(exePath, record);
            StatusMessage = $"Opened UltraVNC viewer for {record.IpAddress}:{record.EffectiveVncPort}.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to launch UltraVNC viewer: {ex.Message}";
        }
    }

    private IReadOnlyList<SmbFileItemViewModel> ResolveSelectedFiles()
    {
        if (_selectedFiles.Count > 0)
        {
            return _selectedFiles;
        }

        return SelectedFile is not null ? [SelectedFile] : [];
    }

    private void ClearFileSelection()
    {
        _selectedFiles = [];
        SelectedFile = null;
        RequestClearFileSelection?.Invoke();
        OnPropertyChanged(nameof(FileCountLabel));
        OnPropertyChanged(nameof(CanDownload));
        DownloadSelectedEntryCommand.NotifyCanExecuteChanged();
    }

    private static string BuildDeleteFilesConfirmMessage(IReadOnlyList<SmbFileItemViewModel> files)
    {
        var names = files.Select(file => file.Name).ToList();
        var listed = names.Count <= 5
            ? string.Join(", ", names)
            : string.Join(", ", names.Take(5)) + $", and {names.Count - 5} more";
        var folderNote = files.Any(file => file.IsDirectory)
            ? " Folders are deleted with everything inside them."
            : string.Empty;
        return $"{files.Count} items will be permanently deleted from this share ({listed}).{folderNote} This cannot be undone.";
    }

    private static string BuildTransferSummary(string verb, int completed, int skipped, IReadOnlyList<string> failures)
    {
        var parts = new List<string>();
        if (completed > 0)
        {
            parts.Add($"{verb} {completed} item(s)");
        }

        if (skipped > 0)
        {
            parts.Add($"skipped {skipped}");
        }

        if (failures.Count > 0)
        {
            parts.Add($"{failures.Count} failed ({failures[0]})");
        }

        return parts.Count == 0
            ? "Nothing transferred."
            : char.ToUpperInvariant(parts[0][0]) + string.Join(" · ", parts).Substring(1) + ".";
    }

    private static string BuildUploadSummary(int uploaded, int skipped, IReadOnlyList<string> failures)
    {
        var parts = new List<string>();
        if (uploaded > 0)
        {
            parts.Add($"uploaded {uploaded} file(s)");
        }

        if (skipped > 0)
        {
            parts.Add($"skipped {skipped} existing");
        }

        if (failures.Count > 0)
        {
            parts.Add($"{failures.Count} failed ({failures[0]})");
        }

        return parts.Count == 0
            ? "No files uploaded."
            : char.ToUpperInvariant(parts[0][0]) + string.Join(" · ", parts).Substring(1) + ".";
    }

    private async Task ConnectToHostAsync(HostListItemViewModel hostItem)
    {
        var record = _repository.GetById(hostItem.Id);
        if (record is null)
        {
            StatusMessage = "Host not found in database.";
            return;
        }

        try
        {
            await RunBusyAsync(async ct =>
            {
                StatusMessage = FileProtocol == BrowseProtocol.Sftp
                    ? $"Connecting over SFTP to {record.IpAddress}:{record.EffectiveSshPort}…"
                    : $"Connecting to {record.IpAddress}…";
                await _smb.DisconnectAsync(ct);
                await _sftp.DisconnectAsync(ct);
                ResetHostConnectionStates();

                if (FileProtocol == BrowseProtocol.Sftp)
                {
                    await ConnectSftpAsync(record, hostItem, ct);
                }
                else
                {
                    await ConnectSmbAsync(record, hostItem, ct);
                }
            });
        }
        catch (Exception ex)
        {
            Files.Clear();
            ClearFileSelection();
            AddressBar = string.Empty;
            _connectedHost = null;
            _currentDirectoryUnc = null;
            _configuredShareRoot = null;
            RaiseBrowseState();

            var message = ex.Message;
            StatusMessage = message;
            hostItem.Reachability = ClassifyConnectFailure(message);
        }
    }

    private async Task ConnectSmbAsync(HostRecord record, HostListItemViewModel hostItem, CancellationToken ct)
    {
        await _smb.ConnectAsync(record, ct);
        _connectedHost = record;

        var (shareName, relative) = UncPathBuilder.ParseSharePath(record.SharePath);
        _configuredShareRoot = string.IsNullOrEmpty(shareName)
            ? null
            : UncPathBuilder.BuildUncRoot(record.IpAddress, shareName);

        hostItem.Reachability = HostReachability.Connected;

        if (_pendingNavigationUnc is not null)
        {
            var target = _pendingNavigationUnc;
            _pendingNavigationUnc = null;
            await NavigateToUncAsync(target, ct);
            StatusMessage = $"Connected and opened {AddressBar}";
        }
        else if (string.IsNullOrEmpty(shareName))
        {
            _currentDirectoryUnc = UncPathBuilder.BuildServerUnc(record.IpAddress);
            await ReloadDirectoryAsync(ct);
            StatusMessage = $"Connected to {record.IpAddress}";
        }
        else
        {
            var uncRoot = UncPathBuilder.BuildUncRoot(record.IpAddress, shareName);
            _currentDirectoryUnc = UncPathBuilder.CombineUnc(uncRoot, relative);
            await ReloadDirectoryAsync(ct);
            StatusMessage = $"Connected to {_currentDirectoryUnc}";
        }
    }

    private async Task ConnectSftpAsync(HostRecord record, HostListItemViewModel hostItem, CancellationToken ct)
    {
        await _sftp.ConnectAsync(record, ct);
        _connectedHost = record;
        _configuredShareRoot = null;
        hostItem.Reachability = HostReachability.Connected;

        if (_pendingNavigationUnc is not null)
        {
            var target = _pendingNavigationUnc;
            _pendingNavigationUnc = null;
            await NavigateToSftpPathAsync(target, ct);
            StatusMessage = $"Connected and opened {AddressBar}";
            return;
        }

        _currentDirectoryUnc = _sftp.ConnectedRoot ?? "/";
        await ReloadDirectoryAsync(ct);
        StatusMessage = $"Connected over SFTP to {_currentDirectoryUnc}";
    }

    private async Task SwitchProtocolAsync()
    {
        if (_connectedHost is null || SelectedHost is null)
        {
            Files.Clear();
            ClearFileSelection();
            AddressBar = string.Empty;
            _currentDirectoryUnc = null;
            RaiseBrowseState();
            return;
        }

        var hostItem = SelectedHost;
        StatusMessage = FileProtocol == BrowseProtocol.Sftp
            ? "Switching to SFTP…"
            : "Switching to SMB…";
        ConnectTask = ConnectToHostAsync(hostItem);
        await ConnectTask;
    }

    private async Task NavigateToSftpPathAsync(string path, CancellationToken cancellationToken = default)
    {
        if (_connectedHost is null || !_sftp.IsConnected)
        {
            StatusMessage = "Connect to a host first.";
            return;
        }

        var normalized = SftpPathBuilder.Normalize(path);
        if (!await _sftp.ExistsAsync(normalized, cancellationToken))
        {
            StatusMessage = $"Path not found: {normalized}";
            return;
        }

        _currentDirectoryUnc = normalized;
        await ReloadDirectoryAsync(cancellationToken);
        StatusMessage = $"Opened {normalized}";
    }

    private static HostReachability ClassifyConnectFailure(string message)
    {
        if (message.Contains("password", StringComparison.OrdinalIgnoreCase)
            || message.Contains("logon", StringComparison.OrdinalIgnoreCase)
            || message.Contains("Access denied", StringComparison.OrdinalIgnoreCase))
        {
            return HostReachability.AuthFailed;
        }

        if (message.Contains("is down", StringComparison.OrdinalIgnoreCase)
            || message.Contains("may be down", StringComparison.OrdinalIgnoreCase))
        {
            return HostReachability.Offline;
        }

        return HostReachability.Error;
    }

    private IProgress<TransferProgress> BeginTransfer(string verb)
    {
        var generation = ++_transferGeneration;
        IsTransferring = true;
        TransferLabel = verb;
        TransferPercent = 0;
        TransferDetail = string.Empty;
        return new Progress<TransferProgress>(progress =>
        {
            if (generation != _transferGeneration)
            {
                return;
            }

            ApplyTransferProgress(verb, progress);
        });
    }

    private void ApplyTransferProgress(string verb, TransferProgress progress)
    {
        IsTransferring = true;
        TransferLabel = $"{verb} {progress.Name}";
        TransferPercent = progress.Percent;
        TransferDetail = progress.TotalBytes <= 0
            ? FormatBytes(progress.BytesTransferred)
            : $"{FormatBytes(progress.BytesTransferred)} / {FormatBytes(progress.TotalBytes)}";
    }

    private void ClearTransfer()
    {
        _transferGeneration++;
        IsTransferring = false;
        TransferLabel = string.Empty;
        TransferDetail = string.Empty;
        TransferPercent = 0;
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024)
        {
            return $"{bytes} B";
        }

        if (bytes < 1024 * 1024)
        {
            return $"{bytes / 1024d:0.#} KB";
        }

        if (bytes < 1024L * 1024 * 1024)
        {
            return $"{bytes / (1024d * 1024):0.#} MB";
        }

        return $"{bytes / (1024d * 1024 * 1024):0.##} GB";
    }

    private async Task ReloadDirectoryAsync(CancellationToken cancellationToken = default)
    {
        if (_currentDirectoryUnc is null)
        {
            return;
        }

        var entries = await ActiveFiles.ListDirectoryAsync(_currentDirectoryUnc, cancellationToken);
        Files.Clear();
        ClearFileSelection();
        foreach (var entry in entries)
        {
            Files.Add(SmbFileItemViewModel.FromEntry(entry));
        }

        AddressBar = _currentDirectoryUnc;
        RaiseBrowseState();
    }

    private void RaiseBrowseState()
    {
        OnPropertyChanged(nameof(IsConnectedToHost));
        OnPropertyChanged(nameof(IsShareListView));
        OnPropertyChanged(nameof(CanTransferFiles));
        OnPropertyChanged(nameof(CanDownload));
        OnPropertyChanged(nameof(CanOpenInExplorer));
        DownloadSelectedEntryCommand.NotifyCanExecuteChanged();
    }

    private async Task OpenDirectoryEntryAsync(SmbFileItemViewModel entry)
    {
        if (entry.IsShare)
        {
            if (FileProtocol != BrowseProtocol.Smb)
            {
                return;
            }

            if (!UncPathBuilder.TryParseUnc(entry.FullPath, out var parsed) || parsed.ShareName is null)
            {
                return;
            }

            try
            {
                await RunBusyAsync(ct => _smb.ConnectShareAsync(parsed.ShareName, ct));
            }
            catch (Exception ex)
            {
                StatusMessage = ex.Message;
                return;
            }
        }

        _currentDirectoryUnc = entry.FullPath;
        await ReloadDirectoryAsync();
    }

    private async Task NavigateToUncAsync(string uncPath, CancellationToken cancellationToken = default)
    {
        if (_connectedHost is null)
        {
            StatusMessage = "Connect to a host first.";
            return;
        }

        var normalized = UncPathBuilder.NormalizeUnc(uncPath);
        if (!UncPathBuilder.TryParseUnc(normalized, out var parsed))
        {
            StatusMessage = "Invalid UNC path.";
            return;
        }

        if (!string.Equals(parsed.Server, _connectedHost.IpAddress, StringComparison.OrdinalIgnoreCase))
        {
            StatusMessage = "That path belongs to a different server.";
            return;
        }

        if (parsed.ShareName is null)
        {
            _currentDirectoryUnc = UncPathBuilder.BuildServerUnc(parsed.Server);
            await ReloadDirectoryAsync(cancellationToken);
            return;
        }

        try
        {
            await _smb.ConnectShareAsync(parsed.ShareName, cancellationToken);
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
            return;
        }

        var shareRoot = UncPathBuilder.BuildUncRoot(parsed.Server, parsed.ShareName);
        _currentDirectoryUnc = UncPathBuilder.CombineUnc(shareRoot, parsed.RelativePath);
        await ReloadDirectoryAsync(cancellationToken);
    }

    private async Task UploadPathsCoreAsync(IReadOnlyList<string> paths)
    {
        var folder = _currentDirectoryUnc!;
        var uploaded = 0;
        var skipped = 0;
        var failures = new List<string>();
        var cancelled = false;
        var progress = BeginTransfer("Uploading");

        try
        {
            await RunBusyAsync(async ct =>
            {
                foreach (var path in paths)
                {
                    try
                    {
                        if (Directory.Exists(path))
                        {
                            var folderName = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                            if (string.IsNullOrWhiteSpace(folderName))
                            {
                                failures.Add($"{path}: could not determine folder name.");
                                continue;
                            }

                            var destination = UncPathBuilder.CombineUnc(folder, folderName);
                            if (await ActiveFiles.ExistsAsync(destination, ct))
                            {
                                var merge = RequestConfirm is not null
                                            && await RequestConfirm(
                                                "Folder already exists?",
                                                $"\"{folderName}\" already exists in this folder. Merge the upload into it? Files with the same name will be replaced.");

                                if (!merge)
                                {
                                    skipped++;
                                    continue;
                                }
                            }

                            await ActiveFiles.UploadDirectoryAsync(path, folder, overwrite: true, progress, ct);
                            uploaded++;
                            await ReloadDirectoryAsync();
                            continue;
                        }

                        if (!File.Exists(path))
                        {
                            failures.Add($"{path}: not found.");
                            continue;
                        }

                        var fileDestination = UncPathBuilder.CombineFile(folder, path);
                        if (await ActiveFiles.ExistsAsync(fileDestination, ct))
                        {
                            var replace = RequestConfirm is not null
                                          && await RequestConfirm(
                                              "Replace existing file?",
                                              $"\"{Path.GetFileName(path)}\" already exists in this folder. Replace it?");

                            if (!replace)
                            {
                                skipped++;
                                continue;
                            }
                        }

                        await ActiveFiles.UploadFileAsync(path, folder, overwrite: true, progress, ct);
                        uploaded++;
                        await ReloadDirectoryAsync();
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        failures.Add($"{Path.GetFileName(path)}: {ex.Message}");
                    }
                }
            });
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
            StatusMessage = "Upload cancelled.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Upload failed: {ex.Message}";
            return;
        }
        finally
        {
            ClearTransfer();
        }

        if (cancelled)
        {
            await ReloadDirectoryAsync();
        }

        if (!cancelled)
        {
            StatusMessage = BuildUploadSummary(uploaded, skipped, failures);
        }
    }

    private static string BuildDropUploadSummary(IReadOnlyList<string> paths)
    {
        var lines = paths.Take(12).Select(p =>
        {
            var name = Path.GetFileName(p.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            var kind = Directory.Exists(p) ? "folder" : "file";
            return $"• {name} ({kind})";
        }).ToList();

        if (paths.Count > 12)
        {
            lines.Add($"• … and {paths.Count - 12} more");
        }

        return string.Join('\n', lines);
    }

    private async Task ProbeAllHostsAsync()
    {
        var tasks = Hosts.Select(async host =>
        {
            host.Reachability = HostReachability.Checking;
            var record = _repository.GetById(host.Id);
            var smbOnline = await SmbPortProbe.IsPort445OpenAsync(host.IpAddress);
            var sshPort = record?.EffectiveSshPort ?? HostRecord.DefaultSshPort;
            var sshOnline = await TcpPortProbe.IsPortOpenAsync(host.IpAddress, sshPort);
            var online = smbOnline || sshOnline;
            if (_connectedHost?.Id == host.Id && ActiveFiles.IsConnected)
            {
                host.Reachability = HostReachability.Connected;
            }
            else
            {
                host.Reachability = online ? HostReachability.Online : HostReachability.Offline;
            }
        });

        await Task.WhenAll(tasks);
    }

    private void ResetHostConnectionStates()
    {
        foreach (var host in Hosts)
        {
            if (host.Reachability == HostReachability.Connected)
            {
                host.Reachability = HostReachability.Unknown;
            }
        }
    }

    private static HostUpsert ToUpsert(HostEditorViewModel editor) => new()
    {
        IpAddress = editor.IpAddress.Trim(),
        Username = editor.Username.Trim(),
        Password = editor.Password,
        SharePath = editor.SharePath.Trim(),
        DisplayName = string.IsNullOrWhiteSpace(editor.DisplayName) ? null : editor.DisplayName.Trim(),
        Domain = string.IsNullOrWhiteSpace(editor.Domain) ? null : editor.Domain.Trim(),
        VncPort = editor.ParseVncPort(),
        VncPassword = string.IsNullOrWhiteSpace(editor.VncPassword) ? null : editor.VncPassword,
        SshPort = editor.ParseSshPort(),
        SshUsername = string.IsNullOrWhiteSpace(editor.SshUsername) ? null : editor.SshUsername.Trim(),
        SshPassword = string.IsNullOrEmpty(editor.SshPassword) ? null : editor.SshPassword,
        SftpHomePath = string.IsNullOrWhiteSpace(editor.SftpHomePath) ? null : editor.SftpHomePath.Trim()
    };

    private async Task RunBusyAsync(Func<CancellationToken, Task> action)
    {
        _busyCts?.Cancel();
        _busyCts = new CancellationTokenSource();
        IsBusy = true;
        try
        {
            await action(_busyCts.Token);
        }
        finally
        {
            IsBusy = false;
        }
    }
}
