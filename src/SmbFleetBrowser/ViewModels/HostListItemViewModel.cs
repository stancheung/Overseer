using CommunityToolkit.Mvvm.ComponentModel;
using SmbFleetBrowser.Models;

namespace SmbFleetBrowser.ViewModels;

public partial class HostListItemViewModel : ViewModelBase
{
    public long Id { get; init; }
    public string IpAddress { get; init; } = string.Empty;
    public string? DisplayName { get; init; }

    [ObservableProperty]
    private HostReachability _reachability = HostReachability.Unknown;

    public string Title => string.IsNullOrWhiteSpace(DisplayName) ? IpAddress : $"{DisplayName} ({IpAddress})";

    public string StatusText => Reachability switch
    {
        HostReachability.Unknown => "Unknown",
        HostReachability.Checking => "Checking…",
        HostReachability.Online => "Online (445)",
        HostReachability.Offline => "Unreachable",
        HostReachability.Connected => "Connected",
        HostReachability.AuthFailed => "Auth failed",
        HostReachability.Error => "Error",
        _ => Reachability.ToString()
    };
}
