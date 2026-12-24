using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Overseer.Data;
using Overseer.Models;
using Overseer.Monitor;
using Overseer.Services;

namespace Overseer.ViewModels;

public partial class FleetMonitorViewModel : ViewModelBase, IDisposable
{
    private readonly HostRepository _hosts;
    private readonly IPasswordProtector _protector;
    private readonly FleetStore _store;
    private readonly FleetLog _log;
    private readonly FleetScheduler _scheduler;
    private readonly FleetAlerter _alerter;
    private readonly DispatcherTimer _refresh;
    private FleetSettings _settings;
    private bool _disposed;

    public FleetMonitorViewModel(HostRepository hosts, IPasswordProtector protector)
    {
        _hosts = hosts;
        _protector = protector;
        _settings = FleetSettings.Load();
        _store = new FleetStore(Path.Combine(DatabasePaths.GetDatabaseDirectory(), "monitor.db"));
        _log = new FleetLog();
        var poller = new FleetPoller(_store, _log, new FleetProbeRunner(), () => _hosts.GetAll());
        _alerter = new FleetAlerter(_store, _log, protector);
        _scheduler = new FleetScheduler(poller, _store, _alerter, _log, () => _settings, () => _hosts.GetAll());
        _scheduler.Changed += OnRuntimeChanged;
        _log.Changed += OnRuntimeChanged;
        _scheduler.StartLoop();
        _log.Info("startup", "fleet monitor ready; polling stays stopped until Start");
        LoadSettingsFields();
        RefreshBoardSafe();
        RefreshLogs();
        _refresh = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _refresh.Tick += (_, _) =>
        {
            RefreshBoardSafe();
            RefreshLogs();
        };
        _refresh.Start();
    }

    public ObservableCollection<FleetBoardRowViewModel> Rows { get; } = [];
    public ObservableCollection<LogLineViewModel> LogLines { get; } = [];
    public ObservableCollection<TopProcViewModel> TopProcesses { get; } = [];
    public ObservableCollection<TempStat> DetailTemps { get; } = [];
    public ObservableCollection<DiskStat> DetailDisks { get; set; } = [];
    public ObservableCollection<NetStat> DetailNets { get; set; } = [];

    [ObservableProperty] private string _pollStatus = "Stopped. It does not start by itself.";
    [ObservableProperty] private string _pollMessage = "";
    [ObservableProperty] private bool _pollMessageIsError;
    [ObservableProperty] private bool _isPolling;
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private string _intervalText = "900";
    [ObservableProperty] private string _historySummary = "";
    [ObservableProperty] private int _criticalCount;
    [ObservableProperty] private int _watchCount;
    [ObservableProperty] private int _okCount;
    [ObservableProperty] private int _risingCount;
    [ObservableProperty] private int _unreachableCount;
    [ObservableProperty] private string _cpuSummary = "—";
    [ObservableProperty] private string _commitSummary = "—";
    [ObservableProperty] private string _ramSummary = "—";
    [ObservableProperty] private string _diskSummary = "—";
    [ObservableProperty] private string _tempSummary = "—";
    [ObservableProperty] private string _netSummary = "—";
    [ObservableProperty] private FleetBoardRowViewModel? _selectedRow;
    [ObservableProperty] private bool _hasDetail;
    [ObservableProperty] private string _detailTitle = "";
    [ObservableProperty] private string _detailSubtitle = "";
    [ObservableProperty] private string _detailError = "";
    [ObservableProperty] private bool _detailOk;
    [ObservableProperty] private string _detailChips = "";
    [ObservableProperty] private Sparkline? _commitSpark;
    [ObservableProperty] private Sparkline? _ramSpark;
    [ObservableProperty] private Sparkline? _cpuSpark;
    [ObservableProperty] private Sparkline? _diskSpark;
    [ObservableProperty] private Sparkline? _tempSpark;
    [ObservableProperty] private Sparkline? _netSpark;
    [ObservableProperty] private string _commitFoot = "";
    [ObservableProperty] private string _ramFoot = "";
    [ObservableProperty] private string _cpuFoot = "";
    [ObservableProperty] private string _diskFoot = "";
    [ObservableProperty] private string _tempFoot = "";
    [ObservableProperty] private string _netFoot = "";
    [ObservableProperty] private string _commitNow = "—";
    [ObservableProperty] private string _ramNow = "—";
    [ObservableProperty] private string _cpuNow = "—";
    [ObservableProperty] private string _diskNow = "—";
    [ObservableProperty] private string _tempNow = "—";
    [ObservableProperty] private string _netNow = "—";
    [ObservableProperty] private string _procSort = "commit";
    [ObservableProperty] private string _warnPct = "80";
    [ObservableProperty] private string _critPct = "90";
    [ObservableProperty] private string _risePct = "2.0";
    [ObservableProperty] private string _timeoutSec = "20";
    [ObservableProperty] private string _throttle = "12";
    [ObservableProperty] private string _keepDays = "30";
    [ObservableProperty] private bool _localMode;
    [ObservableProperty] private string _storeSeconds = "300";
    [ObservableProperty] private bool _alertEnabled;
    [ObservableProperty] private string _telegramToken = "";
    [ObservableProperty] private string _telegramChat = "";
    [ObservableProperty] private string _webhookUrl = "";
    [ObservableProperty] private string _repeatHours = "6";
    [ObservableProperty] private string _telegramPlaceholder = "not set";
    [ObservableProperty] private string _settingsMessage = "";
    [ObservableProperty] private bool _settingsMessageIsError;
    [ObservableProperty] private string _logLevel = "info";
    [ObservableProperty] private string _hostCatalogSummary = "";

    public bool CanStart => !IsPolling;
    public bool CanStop => IsPolling;

    partial void OnIsPollingChanged(bool value)
    {
        OnPropertyChanged(nameof(CanStart));
        OnPropertyChanged(nameof(CanStop));
    }

    partial void OnSelectedRowChanged(FleetBoardRowViewModel? value) => LoadDetail(value?.Address);

    [RelayCommand]
    private void StartPoll()
    {
        if (!int.TryParse(IntervalText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds))
        {
            seconds = _settings.ScheduleSeconds;
        }

        var message = _scheduler.StartPolling(seconds);
        PollMessage = message;
        PollMessageIsError = _scheduler.StartBlockedReason() is not null && !_scheduler.Polling;
        _settings = FleetSettings.Load();
        IntervalText = _settings.ScheduleSeconds.ToString();
        RefreshBoardSafe();
    }

    [RelayCommand]
    private void StopPoll()
    {
        PollMessage = _scheduler.StopPolling();
        PollMessageIsError = false;
        RefreshBoardSafe();
    }

    [RelayCommand]
    private void ApplyInterval()
    {
        if (!int.TryParse(IntervalText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds))
        {
            PollMessage = "Interval must be a number of seconds.";
            PollMessageIsError = true;
            return;
        }

        PollMessage = _scheduler.ApplyInterval(seconds);
        PollMessageIsError = false;
        _settings = FleetSettings.Load();
        IntervalText = _settings.ScheduleSeconds.ToString();
    }

    [RelayCommand]
    private void SaveThresholds()
    {
        try
        {
            var next = _settings.Clone();
            next.WarnPct = ParseDouble(WarnPct, next.WarnPct);
            next.CritPct = ParseDouble(CritPct, next.CritPct);
            next.RisePctPerHour = ParseDouble(RisePct, next.RisePctPerHour);
            next.TimeoutSec = ParseInt(TimeoutSec, next.TimeoutSec);
            next.Throttle = ParseInt(Throttle, next.Throttle);
            next.KeepDays = ParseInt(KeepDays, next.KeepDays);
            next.LocalMode = LocalMode;
            next.Save();
            _settings = next;
            SettingsMessage = "Thresholds saved.";
            SettingsMessageIsError = false;
            _log.Info("config", "thresholds saved");
        }
        catch (Exception ex)
        {
            SettingsMessage = ex.Message;
            SettingsMessageIsError = true;
        }
    }

    [RelayCommand]
    private void SaveStorage()
    {
        try
        {
            var next = _settings.Clone();
            next.StoreSeconds = ParseInt(StoreSeconds, next.StoreSeconds);
            next.Save();
            _settings = next;
            SettingsMessage = $"Storage saved. History is written every {FleetFormat.Interval(_settings.StoreSeconds)}.";
            SettingsMessageIsError = false;
            StoreSeconds = _settings.StoreSeconds.ToString();
            _log.Info("config", "storage saved");
        }
        catch (Exception ex)
        {
            SettingsMessage = ex.Message;
            SettingsMessageIsError = true;
        }
    }

    [RelayCommand]
    private void SaveAlerts()
    {
        try
        {
            var next = _settings.Clone();
            next.Alert.Enabled = AlertEnabled;
            next.Alert.TelegramChat = TelegramChat.Trim();
            next.Alert.WebhookUrl = WebhookUrl.Trim();
            next.Alert.RepeatHours = ParseInt(RepeatHours, next.Alert.RepeatHours);
            if (!string.IsNullOrEmpty(TelegramToken))
            {
                next.SetTelegramToken(_protector, TelegramToken);
            }

            next.ValidateAlerts(next.HasTelegramToken);
            next.Save();
            _settings = next;
            TelegramToken = "";
            TelegramPlaceholder = _settings.HasTelegramToken ? "set — type to replace" : "not set";
            SettingsMessage = "Alerts saved.";
            SettingsMessageIsError = false;
            _log.Info("config", "alerts saved");
        }
        catch (Exception ex)
        {
            SettingsMessage = ex.Message;
            SettingsMessageIsError = true;
        }
    }

    [RelayCommand]
    private void RemoveTelegramToken()
    {
        try
        {
            var next = _settings.Clone();
            next.ClearTelegramToken();
            next.ValidateAlerts(false);
            next.Save();
            _settings = next;
            TelegramPlaceholder = "not set";
            SettingsMessage = "Telegram token removed.";
            SettingsMessageIsError = false;
        }
        catch (Exception ex)
        {
            SettingsMessage = ex.Message;
            SettingsMessageIsError = true;
        }
    }

    [RelayCommand]
    private async Task SendTestAlertAsync()
    {
        try
        {
            await _alerter.SendTestAsync(_settings, CancellationToken.None);
            SettingsMessage = "Test alert sent.";
            SettingsMessageIsError = false;
        }
        catch (Exception ex)
        {
            SettingsMessage = ex.Message;
            SettingsMessageIsError = true;
        }
    }

    [RelayCommand]
    private void SortProcesses(string? column)
    {
        if (string.IsNullOrWhiteSpace(column))
        {
            return;
        }

        ProcSort = column;
        LoadDetail(SelectedRow?.Address);
    }

    [RelayCommand]
    private void SetLogLevel(string? level)
    {
        LogLevel = string.IsNullOrWhiteSpace(level) ? "info" : level;
        RefreshLogs();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _refresh.Stop();
        _scheduler.Changed -= OnRuntimeChanged;
        _log.Changed -= OnRuntimeChanged;
        _scheduler.Dispose();
        _store.Dispose();
    }

    private void OnRuntimeChanged()
    {
        Dispatcher.UIThread.Post(() =>
        {
            RefreshBoardSafe();
            RefreshLogs();
        });
    }

    private void RefreshBoardSafe()
    {
        try
        {
            RefreshBoard();
        }
        catch (Exception ex)
        {
            _log.Error("ui", $"board refresh failed: {ex.Message}");
            HistorySummary = ex.Message;
        }
    }

    private void RefreshBoard()
    {
        _settings = FleetSettings.Load();
        IsPolling = _scheduler.Polling;
        IsRunning = _scheduler.Running;
        PollStatus = IsPolling
            ? $"Polling every {FleetFormat.Interval(_settings.ScheduleSeconds)}" + (IsRunning ? " · in progress" : "")
            : "Stopped. It does not start by itself.";

        var hosts = _settings.LocalMode
            ? [new HostRecord { IpAddress = "127.0.0.1", Username = "", Password = "local", SharePath = "", DisplayName = "This machine" }]
            : _hosts.GetAll();
        HostCatalogSummary = _settings.LocalMode
            ? "Local mode polls this machine. The Overseer host list is unused until local mode is off."
            : $"{hosts.Count} host(s) from the Overseer fleet list. SSH credentials come from each host.";

        var rows = _store.LatestRows(_settings.WarnPct, _settings.CritPct, _settings.RisePctPerHour);
        var (board, _) = FleetBoard.View(hosts, rows);
        var selected = SelectedRow?.Address;
        Rows.Clear();
        foreach (var row in board)
        {
            Rows.Add(new FleetBoardRowViewModel(row, _settings.WarnPct, _settings.CritPct));
        }

        if (selected is not null)
        {
            SelectedRow = Rows.FirstOrDefault(r => r.Address == selected);
        }

        CriticalCount = board.Count(r => r.Verdict == "CRITICAL");
        WatchCount = board.Count(r => r.Verdict == "WATCH");
        OkCount = board.Count(r => r.Verdict == "OK");
        RisingCount = board.Count(r => r.Rising);
        UnreachableCount = board.Count(r => r.Verdict == "UNREACHABLE");
        var totals = FleetFormat.Totals(board);
        CpuSummary = totals.HostsWithCpu > 0 ? $"{totals.CpuAvg:0}%" : "—";
        CommitSummary = totals.HostsOk > 0 ? $"{totals.MemCommitPctAvg:0}%" : "—";
        RamSummary = totals.HostsWithRam > 0 ? $"{totals.RamAvg:0}%" : "—";
        DiskSummary = totals.HostsOk > 0 ? $"{totals.DiskMaxPct:0}%" : "—";
        TempSummary = totals.HostsWithTemp > 0 ? $"{totals.TempMax:0}°C" : "—";
        NetSummary = totals.HostsOk > 0 ? $"{FleetFormat.Bps(totals.NetRx)} ↓  {FleetFormat.Bps(totals.NetTx)} ↑" : "—";

        var last = _scheduler.Last;
        if (IsRunning)
        {
            HistorySummary = "polling… results land as each host answers";
        }
        else if (!string.IsNullOrEmpty(_scheduler.LastError))
        {
            HistorySummary = _scheduler.LastError;
        }
        else if (last is not null)
        {
            HistorySummary = $"last poll {last.StartedAt.ToLocalTime():HH:mm:ss} · {last.Ok}/{last.Hosts} reachable · {last.Duration.TotalSeconds:0}s" + (last.Stored ? " · stored" : "");
        }
        else
        {
            HistorySummary = "no poll yet";
        }

        var oldest = _store.OldestSample();
        HistorySummary += $" · history from {(string.IsNullOrEmpty(oldest) ? "—" : FleetFormat.Stamp(oldest))} · {_store.CountSamples()} samples";
        if (SelectedRow is not null)
        {
            LoadDetail(SelectedRow.Address);
        }
    }

    private void LoadDetail(string? address)
    {
        if (string.IsNullOrEmpty(address))
        {
            HasDetail = false;
            return;
        }

        HostDetail detail;
        try
        {
            detail = _store.HostDetail(address);
        }
        catch (Exception ex)
        {
            _log.Error("ui", $"host detail failed: {ex.Message}");
            HasDetail = true;
            DetailOk = false;
            DetailTitle = address;
            DetailSubtitle = ex.Message;
            DetailError = ex.Message;
            return;
        }

        HasDetail = true;
        DetailOk = detail.Ok;
        DetailTitle = string.IsNullOrEmpty(detail.Host) ? detail.Address : $"{detail.Address} · {detail.Host}";
        DetailSubtitle = detail.Ok
            ? $"{detail.OsName} · sampled {FleetFormat.Stamp(detail.At)}"
            : (string.IsNullOrEmpty(detail.Error) ? "This host has not answered a probe yet." : detail.Error);
        DetailError = detail.Ok ? "" : DetailSubtitle;
        DetailChips = detail.Ok
            ? $"uptime {FleetFormat.Uptime(detail.UptimeH)} · {detail.Procs} procs · {detail.Threads} threads · {detail.Handles} handles · RAM {FleetFormat.Gb(detail.RamMb)} · pagefile {(detail.PagefileAuto == true ? "auto" : "fixed")} {FleetFormat.Gb(detail.PagefileMb)}"
            : "";
        CommitSpark = detail.CommitSpark;
        RamSpark = detail.RamSpark;
        CpuSpark = detail.CpuSpark;
        DiskSpark = detail.DiskSpark;
        TempSpark = detail.TempSpark;
        NetSpark = detail.NetSpark;
        CommitNow = detail.Ok ? FleetFormat.Pct1(detail.CommitPct) : "—";
        RamNow = FleetFormat.Pct(detail.RamPct);
        CpuNow = FleetFormat.Pct(detail.CpuPct);
        DiskNow = FleetFormat.Pct(detail.DiskPct);
        TempNow = FleetFormat.Temp(detail.TempC);
        NetNow = $"{FleetFormat.Bps(detail.NetRx)} ↓  {FleetFormat.Bps(detail.NetTx)} ↑";
        var live = detail.Live ? $" + {detail.LiveN} live" : "";
        CommitFoot = $"{FleetFormat.Gb(detail.CommitMb)} / {FleetFormat.Gb(detail.LimitMb)} · {detail.Samples} stored{live}";
        RamFoot = detail.RamMb > 0 ? $"{FleetFormat.Gb(detail.RamUsedMb)} in use / {FleetFormat.Gb(detail.RamMb)}" : "not measured";
        CpuFoot = detail.CpuSpark.Has ? $"peak {detail.CpuSpark.Max:0}% · avg {detail.CpuSpark.Avg:0}%" : "no CPU history";
        DiskFoot = string.IsNullOrEmpty(detail.DiskWorst) ? "no disk history" : detail.DiskWorst;
        TempFoot = string.IsNullOrEmpty(detail.TempName) ? "not measured" : $"hottest {detail.TempName}";
        NetFoot = $"now {FleetFormat.Bps(detail.NetRx)} in / {FleetFormat.Bps(detail.NetTx)} out";
        DetailDisks = new ObservableCollection<DiskStat>(detail.Disks);
        DetailNets = new ObservableCollection<NetStat>(detail.Nets);
        OnPropertyChanged(nameof(DetailDisks));
        OnPropertyChanged(nameof(DetailNets));
        DetailTemps.Clear();
        foreach (var t in detail.Temps)
        {
            DetailTemps.Add(t);
        }

        IEnumerable<TopProc> ranked = ProcSort switch
        {
            "cpu" => detail.Top.OrderByDescending(p => p.CpuPct ?? -1),
            "ram" => detail.Top.OrderByDescending(p => p.RamMb ?? -1),
            "io" => detail.Top.OrderByDescending(p => p.IoBps ?? -1),
            "name" => detail.Top.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase),
            _ => detail.Top.OrderByDescending(p => p.CommitMb)
        };
        TopProcesses.Clear();
        var i = 1;
        foreach (var p in ranked.Take(10))
        {
            TopProcesses.Add(new TopProcViewModel(i++, p));
        }
    }

    private void RefreshLogs()
    {
        try
        {
            LogLines.Clear();
            foreach (var line in _log.Tail(200, LogLevel))
            {
                LogLines.Add(new LogLineViewModel(line));
            }
        }
        catch (Exception ex)
        {
            _log.Error("ui", $"log refresh failed: {ex.Message}");
        }
    }

    private void LoadSettingsFields()
    {
        IntervalText = _settings.ScheduleSeconds.ToString();
        WarnPct = _settings.WarnPct.ToString("0");
        CritPct = _settings.CritPct.ToString("0");
        RisePct = _settings.RisePctPerHour.ToString("0.0");
        TimeoutSec = _settings.TimeoutSec.ToString();
        Throttle = _settings.Throttle.ToString();
        KeepDays = _settings.KeepDays.ToString();
        LocalMode = _settings.LocalMode;
        StoreSeconds = _settings.StoreSeconds.ToString();
        AlertEnabled = _settings.Alert.Enabled;
        TelegramChat = _settings.Alert.TelegramChat;
        WebhookUrl = _settings.Alert.WebhookUrl;
        RepeatHours = _settings.Alert.RepeatHours.ToString();
        TelegramPlaceholder = _settings.HasTelegramToken ? "set — type to replace" : "not set";
        TelegramToken = "";
    }

    internal static double ParseDouble(string text, double fallback)
    {
        if (TryParseDouble(text, out var value))
        {
            return value;
        }

        return fallback;
    }

    internal static bool TryParseDouble(string text, out double value)
    {
        text = text.Trim();
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
        {
            return true;
        }

        if (text.Contains(',') && !text.Contains('.'))
        {
            var comma = text.LastIndexOf(',');
            var fractionDigits = text.Length - comma - 1;
            // A lone comma with 1–2 following digits is a decimal separator ("2,5").
            // Three digits ("1,000") is a thousands group, not 1.0.
            if (fractionDigits is 1 or 2)
            {
                return double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
            }
        }

        value = 0;
        return false;
    }

    private static int ParseInt(string text, int fallback) =>
        int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : fallback;
}

public sealed class FleetBoardRowViewModel
{
    public FleetBoardRowViewModel(HostRow row, double warn, double crit)
    {
        Address = row.Address;
        Label = string.IsNullOrWhiteSpace(row.Label) || row.Label == row.Address ? row.Address : row.Label;
        Subtitle = row.Address + (string.IsNullOrEmpty(row.Host) ? "" : " · " + row.Host);
        Error = row.Error;
        Verdict = row.Verdict;
        Cpu = FleetFormat.Pct(row.CpuPct);
        Commit = row.Ok ? FleetFormat.Pct1(row.Pct) : "—";
        CommitSub = row.Ok ? $"{FleetFormat.Gb(row.CommitMb)} / {FleetFormat.Gb(row.LimitMb)}" : "";
        Ram = FleetFormat.Pct(row.RamPct);
        RamSub = row.RamMb > 0 ? $"{FleetFormat.Gb(row.RamUsedMb)} / {FleetFormat.Gb(row.RamMb)}" : "";
        Disk = FleetFormat.Pct(row.DiskPct);
        DiskSub = row.DiskWorst;
        Temp = FleetFormat.Temp(row.TempC);
        TempSub = row.TempName;
        Network = $"{FleetFormat.Bps(row.NetRxBps)} ↓\n{FleetFormat.Bps(row.NetTxBps)} ↑";
        Pool = row.Ok ? FleetFormat.Gb(row.PoolPagedMb) : "—";
        Trend = row.HasRate ? FleetFormat.Rate(row.RatePerHour) : row.HasPrev ? $"{row.DeltaPct:+0.0;-0.0;0}%" : "";
        Sampled = string.IsNullOrEmpty(row.At) ? "—" : FleetFormat.Ago(row.At);
        VerdictBrush = BrushFor(row.Verdict);
        VerdictBackground = BackgroundFor(row.Verdict);
        Rising = row.Rising;
        _ = warn;
        _ = crit;
    }

    public string Address { get; }
    public string Label { get; }
    public string Subtitle { get; }
    public string Error { get; }
    public string Verdict { get; }
    public string Cpu { get; }
    public string Commit { get; }
    public string CommitSub { get; }
    public string Ram { get; }
    public string RamSub { get; }
    public string Disk { get; }
    public string DiskSub { get; }
    public string Temp { get; }
    public string TempSub { get; }
    public string Network { get; }
    public string Pool { get; }
    public string Trend { get; }
    public string Sampled { get; }
    public IBrush VerdictBrush { get; }
    public IBrush VerdictBackground { get; }
    public bool Rising { get; }

    private static IBrush BrushFor(string verdict) => verdict switch
    {
        "CRITICAL" => new SolidColorBrush(Color.Parse("#C42B1C")),
        "WATCH" => new SolidColorBrush(Color.Parse("#9D5D00")),
        "OK" => new SolidColorBrush(Color.Parse("#0F7B0F")),
        "UNREACHABLE" => new SolidColorBrush(Color.Parse("#6B6B6B")),
        _ => new SolidColorBrush(Color.Parse("#5D5D5D"))
    };

    private static IBrush BackgroundFor(string verdict) => verdict switch
    {
        "CRITICAL" => new SolidColorBrush(Color.Parse("#FDE7E9")),
        "WATCH" => new SolidColorBrush(Color.Parse("#FFF4CE")),
        "OK" => new SolidColorBrush(Color.Parse("#DFF6DD")),
        _ => new SolidColorBrush(Color.Parse("#F0F0F0"))
    };
}

public sealed class TopProcViewModel
{
    public TopProcViewModel(int rank, TopProc proc)
    {
        Rank = rank;
        Name = proc.Name;
        Pid = proc.Pid.ToString();
        Cpu = FleetFormat.Pct(proc.CpuPct);
        Ram = proc.RamMb is { } ram ? FleetFormat.Bytes(ram) : "—";
        Commit = FleetFormat.Bytes(proc.CommitMb);
        Io = proc.IoBps is { } io ? FleetFormat.Bps(io) : "—";
    }

    public int Rank { get; }
    public string Name { get; }
    public string Pid { get; }
    public string Cpu { get; }
    public string Ram { get; }
    public string Commit { get; }
    public string Io { get; }
}

public sealed class LogLineViewModel
{
    public LogLineViewModel(LogLine line)
    {
        Text = $"{line.At:HH:mm:ss} {line.Level,-5} {line.Kind} {line.Text}";
        Level = line.Level;
    }

    public string Text { get; }
    public string Level { get; }
}
