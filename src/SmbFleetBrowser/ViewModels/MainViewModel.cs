using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SmbFleetBrowser.Data;
using SmbFleetBrowser.Models;
using SmbFleetBrowser.Services;

namespace SmbFleetBrowser.ViewModels;

public partial class MainViewModel : ViewModelBase
{
    private readonly HostRepository _repository;
    private readonly ISmbConnectionService _smb;
    private HostRecord? _connectedHost;
    private string? _currentDirectoryUnc;
    private CancellationTokenSource? _busyCts;

    public MainViewModel(HostRepository repository, ISmbConnectionService smb)
    {
        _repository = repository;
        _smb = smb;
        LoadHosts();
    }

    public ObservableCollection<HostListItemViewModel> Hosts { get; } = [];
    public ObservableCollection<SmbFileItemViewModel> Files { get; } = [];

    [ObservableProperty]
    private HostListItemViewModel? _selectedHost;

    [ObservableProperty]
    private SmbFileItemViewModel? _selectedFile;

    [ObservableProperty]
    private string _statusMessage = "Select a host to connect.";

    [ObservableProperty]
    private string _breadcrumb = string.Empty;

    [ObservableProperty]
    private bool _isBusy;

    public event Func<HostEditorViewModel, Task<bool>>? RequestHostEditor;
    public event Func<Task<string?>>? RequestCsvFile;

    partial void OnSelectedHostChanged(HostListItemViewModel? value)
    {
        if (value is not null)
        {
            _ = ConnectToHostAsync(value);
        }
    }

    [RelayCommand]
    private void LoadHosts()
    {
        Hosts.Clear();
        foreach (var record in _repository.GetAll())
        {
            Hosts.Add(new HostListItemViewModel
            {
                Id = record.Id,
                IpAddress = record.IpAddress,
                DisplayName = record.DisplayName
            });
        }

        StatusMessage = Hosts.Count == 0
            ? "No hosts yet. Add one or import CSV."
            : $"{Hosts.Count} host(s) loaded.";
    }

    [RelayCommand]
    private async Task RefreshAllAsync()
    {
        await ProbeAllHostsAsync().ConfigureAwait(false);
        if (_connectedHost is not null && _currentDirectoryUnc is not null)
        {
            await ReloadDirectoryAsync().ConfigureAwait(false);
        }
    }

    [RelayCommand]
    private async Task DisconnectAsync()
    {
        try
        {
            await RunBusyAsync(async ct =>
            {
                await _smb.DisconnectAsync(ct).ConfigureAwait(false);
                _connectedHost = null;
                _currentDirectoryUnc = null;
                Files.Clear();
                Breadcrumb = string.Empty;
                ResetHostConnectionStates();
                StatusMessage = "Disconnected.";
            }).ConfigureAwait(false);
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
        if (RequestHostEditor is null || !await RequestHostEditor(editor).ConfigureAwait(false))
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
        await ProbeAllHostsAsync().ConfigureAwait(false);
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
            Domain = record.Domain
        };

        if (RequestHostEditor is null || !await RequestHostEditor(editor).ConfigureAwait(false))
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
        await ProbeAllHostsAsync().ConfigureAwait(false);
        StatusMessage = "Host updated.";
    }

    [RelayCommand]
    private async Task DeleteHostAsync()
    {
        if (SelectedHost is null)
        {
            StatusMessage = "Select a host to delete.";
            return;
        }

        if (_connectedHost?.Id == SelectedHost.Id)
        {
            await DisconnectAsync().ConfigureAwait(false);
        }

        _repository.Delete(SelectedHost.Id);
        SelectedHost = null;
        LoadHosts();
        StatusMessage = "Host deleted.";
    }

    [RelayCommand]
    private async Task ImportCsvAsync()
    {
        if (RequestCsvFile is null)
        {
            StatusMessage = "CSV picker is not available.";
            return;
        }

        var path = await RequestCsvFile().ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            var text = await File.ReadAllTextAsync(path).ConfigureAwait(false);
            var hosts = CsvHostImporter.Parse(text);
            var count = _repository.ImportMany(hosts);
            LoadHosts();
            await ProbeAllHostsAsync().ConfigureAwait(false);
            StatusMessage = $"Imported {count} host(s) from CSV.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"CSV import failed: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task OpenSelectedEntryAsync()
    {
        if (SelectedFile is null || !SelectedFile.IsDirectory)
        {
            return;
        }

        _currentDirectoryUnc = SelectedFile.FullPath;
        await ReloadDirectoryAsync().ConfigureAwait(false);
    }

    [RelayCommand]
    private async Task NavigateUpAsync()
    {
        if (_connectedHost is null || _currentDirectoryUnc is null || _smb.ConnectedUncRoot is null)
        {
            return;
        }

        if (string.Equals(_currentDirectoryUnc.TrimEnd('\\'), _smb.ConnectedUncRoot.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var parent = Directory.GetParent(_currentDirectoryUnc)?.FullName;
        if (string.IsNullOrEmpty(parent))
        {
            return;
        }

        _currentDirectoryUnc = parent;
        await ReloadDirectoryAsync().ConfigureAwait(false);
    }

    [RelayCommand]
    private async Task OpenFileEntryAsync(SmbFileItemViewModel? entry)
    {
        if (entry is null || !entry.IsDirectory)
        {
            return;
        }

        SelectedFile = entry;
        _currentDirectoryUnc = entry.FullPath;
        await ReloadDirectoryAsync().ConfigureAwait(false);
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
                StatusMessage = $"Connecting to {record.IpAddress}…";
                await _smb.DisconnectAsync(ct).ConfigureAwait(false);
                ResetHostConnectionStates();

                await _smb.ConnectAsync(record, ct).ConfigureAwait(false);
                _connectedHost = record;

                var (shareName, relative) = UncPathBuilder.ParseSharePath(record.SharePath);
                var uncRoot = UncPathBuilder.BuildUncRoot(record.IpAddress, shareName);
                _currentDirectoryUnc = UncPathBuilder.CombineUnc(uncRoot, relative);

                hostItem.Reachability = HostReachability.Connected;
                await ReloadDirectoryAsync(ct).ConfigureAwait(false);
                StatusMessage = $"Connected to {uncRoot}";
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Files.Clear();
            Breadcrumb = string.Empty;
            _connectedHost = null;
            _currentDirectoryUnc = null;

            var message = ex.Message;
            StatusMessage = message;
            hostItem.Reachability = message.Contains("password", StringComparison.OrdinalIgnoreCase)
                                    || message.Contains("logon", StringComparison.OrdinalIgnoreCase)
                                    || message.Contains("Access denied", StringComparison.OrdinalIgnoreCase)
                ? HostReachability.AuthFailed
                : HostReachability.Error;
        }
    }

    private async Task ReloadDirectoryAsync(CancellationToken cancellationToken = default)
    {
        if (_currentDirectoryUnc is null)
        {
            return;
        }

        var entries = await _smb.ListDirectoryAsync(_currentDirectoryUnc, cancellationToken).ConfigureAwait(false);
        Files.Clear();
        foreach (var entry in entries)
        {
            Files.Add(SmbFileItemViewModel.FromEntry(entry));
        }

        Breadcrumb = _currentDirectoryUnc;
    }

    private async Task ProbeAllHostsAsync()
    {
        var tasks = Hosts.Select(async host =>
        {
            host.Reachability = HostReachability.Checking;
            var online = await SmbPortProbe.IsPort445OpenAsync(host.IpAddress).ConfigureAwait(false);
            if (_connectedHost?.Id == host.Id && _smb.IsConnected)
            {
                host.Reachability = HostReachability.Connected;
            }
            else
            {
                host.Reachability = online ? HostReachability.Online : HostReachability.Offline;
            }
        });

        await Task.WhenAll(tasks).ConfigureAwait(false);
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
        Domain = string.IsNullOrWhiteSpace(editor.Domain) ? null : editor.Domain.Trim()
    };

    private async Task RunBusyAsync(Func<CancellationToken, Task> action)
    {
        _busyCts?.Cancel();
        _busyCts = new CancellationTokenSource();
        IsBusy = true;
        try
        {
            await action(_busyCts.Token).ConfigureAwait(false);
        }
        finally
        {
            IsBusy = false;
        }
    }
}
