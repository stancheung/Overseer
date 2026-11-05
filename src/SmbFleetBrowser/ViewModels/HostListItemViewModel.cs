using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using SmbFleetBrowser.Models;

namespace SmbFleetBrowser.ViewModels;

public partial class HostListItemViewModel : ViewModelBase
{
    private static readonly IBrush IdleBrush = new SolidColorBrush(Color.Parse("#5D5D5D"));
    private static readonly IBrush ProbingBrush = new SolidColorBrush(Color.Parse("#0067C0"));
    private static readonly IBrush OnlineBrush = new SolidColorBrush(Color.Parse("#0F7B0F"));
    private static readonly IBrush DownBrush = new SolidColorBrush(Color.Parse("#6B6B6B"));
    private static readonly IBrush LinkedBrush = new SolidColorBrush(Color.Parse("#005FB8"));
    private static readonly IBrush AuthBrush = new SolidColorBrush(Color.Parse("#9D5D00"));
    private static readonly IBrush ErrorBrush = new SolidColorBrush(Color.Parse("#C42B1C"));

    private static readonly IBrush IdleBgBrush = new SolidColorBrush(Color.Parse("#F0F0F0"));
    private static readonly IBrush ProbingBgBrush = new SolidColorBrush(Color.Parse("#E8F1FB"));
    private static readonly IBrush OnlineBgBrush = new SolidColorBrush(Color.Parse("#DFF6DD"));
    private static readonly IBrush DownBgBrush = new SolidColorBrush(Color.Parse("#F0F0F0"));
    private static readonly IBrush LinkedBgBrush = new SolidColorBrush(Color.Parse("#E8F1FB"));
    private static readonly IBrush AuthBgBrush = new SolidColorBrush(Color.Parse("#FFF4CE"));
    private static readonly IBrush ErrorBgBrush = new SolidColorBrush(Color.Parse("#FDE7E9"));

    public long Id { get; init; }
    public string IpAddress { get; init; } = string.Empty;
    public string? DisplayName { get; init; }
    public string SharePath { get; init; } = string.Empty;

    [ObservableProperty]
    private HostReachability _reachability = HostReachability.Unknown;

    public string Title => string.IsNullOrWhiteSpace(DisplayName) ? IpAddress : $"{DisplayName} ({IpAddress})";

    public string PrimaryLabel => string.IsNullOrWhiteSpace(DisplayName) ? IpAddress : DisplayName!;

    public string UncHint => string.IsNullOrWhiteSpace(SharePath)
        ? $@"\\{IpAddress}"
        : $@"\\{IpAddress}\{SharePath}";

    public string StatusText => Reachability switch
    {
        HostReachability.Unknown => "IDLE",
        HostReachability.Checking => "PROBING",
        HostReachability.Online => "ONLINE",
        HostReachability.Offline => "DOWN",
        HostReachability.Connected => "LINKED",
        HostReachability.AuthFailed => "AUTH",
        HostReachability.Error => "ERROR",
        _ => Reachability.ToString().ToUpperInvariant()
    };

    public IBrush StatusBrush => Reachability switch
    {
        HostReachability.Checking => ProbingBrush,
        HostReachability.Online => OnlineBrush,
        HostReachability.Offline => DownBrush,
        HostReachability.Connected => LinkedBrush,
        HostReachability.AuthFailed => AuthBrush,
        HostReachability.Error => ErrorBrush,
        _ => IdleBrush
    };

    public IBrush StatusBgBrush => Reachability switch
    {
        HostReachability.Checking => ProbingBgBrush,
        HostReachability.Online => OnlineBgBrush,
        HostReachability.Offline => DownBgBrush,
        HostReachability.Connected => LinkedBgBrush,
        HostReachability.AuthFailed => AuthBgBrush,
        HostReachability.Error => ErrorBgBrush,
        _ => IdleBgBrush
    };

    partial void OnReachabilityChanged(HostReachability value)
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(StatusBrush));
        OnPropertyChanged(nameof(StatusBgBrush));
        OnPropertyChanged(nameof(Title));
    }
}
