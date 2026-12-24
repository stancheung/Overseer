using Overseer.Data;
using Overseer.Models;

namespace Overseer.Monitor;

public sealed class FleetScheduler : IDisposable
{
    private readonly object _gate = new();
    private readonly FleetPoller _poller;
    private readonly FleetStore _store;
    private readonly FleetAlerter _alerter;
    private readonly FleetLog _log;
    private readonly Func<FleetSettings> _settings;
    private readonly Func<IReadOnlyList<HostRecord>> _hosts;
    private readonly CancellationTokenSource _stop = new();
    private Task? _loop;
    private bool _polling;
    private bool _running;
    private DateTimeOffset _lastStored;
    private RunSummary? _last;
    private string _lastErr = "";
    private DateTimeOffset _lastAt;

    public FleetScheduler(
        FleetPoller poller,
        FleetStore store,
        FleetAlerter alerter,
        FleetLog log,
        Func<FleetSettings> settings,
        Func<IReadOnlyList<HostRecord>> hosts)
    {
        _poller = poller;
        _store = store;
        _alerter = alerter;
        _log = log;
        _settings = settings;
        _hosts = hosts;
    }

    public event Action? Changed;

    public bool Polling
    {
        get { lock (_gate) return _polling; }
    }

    public bool Running
    {
        get { lock (_gate) return _running; }
    }

    public RunSummary? Last
    {
        get { lock (_gate) return _last; }
    }

    public string LastError
    {
        get { lock (_gate) return _lastErr; }
    }

    public DateTimeOffset LastAt
    {
        get { lock (_gate) return _lastAt; }
    }

    public void StartLoop()
    {
        _loop ??= Task.Run(LoopAsync);
    }

    public string? StartBlockedReason()
    {
        var settings = _settings();
        var hosts = _hosts();
        if (!settings.LocalMode && hosts.Count == 0)
        {
            return "No hosts configured. Add them in the fleet list.";
        }

        if (settings.LocalMode)
        {
            return null;
        }

        foreach (var host in hosts)
        {
            if (string.IsNullOrEmpty(host.EffectiveSshPassword))
            {
                return "No SSH password stored. Save credentials on each host before starting polling.";
            }
        }

        return hosts.Count == 0 ? "No hosts configured. Add them in the fleet list." : null;
    }

    public string StartPolling(int? scheduleSeconds = null)
    {
        var settings = _settings();
        if (scheduleSeconds is { } seconds)
        {
            settings.ScheduleSeconds = seconds;
            settings.Save();
        }

        if (StartBlockedReason() is { } reason)
        {
            return reason;
        }

        lock (_gate)
        {
            _polling = true;
            _lastStored = default;
        }

        _log.Info("poll", $"polling started by operator every_s={settings.ScheduleSeconds}");
        Changed?.Invoke();
        return $"Polling started — every {FleetFormat.Interval(settings.ScheduleSeconds)}, first poll running.";
    }

    public string ApplyInterval(int scheduleSeconds)
    {
        var settings = _settings();
        settings.ScheduleSeconds = scheduleSeconds;
        settings.Save();
        _log.Info("poll", $"poll interval updated every_s={settings.ScheduleSeconds}");
        Changed?.Invoke();
        return $"Interval saved — polling every {FleetFormat.Interval(settings.ScheduleSeconds)}.";
    }

    public string StopPolling()
    {
        bool running;
        lock (_gate)
        {
            running = _running;
            _polling = false;
        }

        _log.Info("poll", $"polling stopped by operator in_flight={running}");
        Changed?.Invoke();
        return running ? "Polling stopped. The poll in flight will finish." : "Polling stopped.";
    }

    public void Dispose()
    {
        _stop.Cancel();
        lock (_gate)
        {
            _polling = false;
        }
    }

    private async Task LoopAsync()
    {
        var next = DateTimeOffset.MinValue;
        var armedFor = 0;
        var wasEnabled = false;
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(1000, _stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            var now = DateTimeOffset.UtcNow;
            if (!Polling)
            {
                wasEnabled = false;
                continue;
            }

            var settings = _settings();
            if (!settings.LocalMode && _hosts().Count == 0)
            {
                continue;
            }

            var interval = TimeSpan.FromSeconds(settings.ScheduleSeconds);
            if (!wasEnabled)
            {
                next = now;
                armedFor = settings.ScheduleSeconds;
                wasEnabled = true;
            }
            else if (armedFor != settings.ScheduleSeconds)
            {
                next = now + interval;
                armedFor = settings.ScheduleSeconds;
                _log.Info("sched", $"schedule armed every_s={settings.ScheduleSeconds}");
            }

            if (now < next)
            {
                continue;
            }

            next = now + interval;
            if (Running)
            {
                _log.Debug("sched", "previous poll still running, skipping tick");
                next = now + TimeSpan.FromSeconds(Math.Max(1, settings.ScheduleSeconds / 4.0));
                continue;
            }

            if (StartBlockedReason() is { } blocked)
            {
                _log.Warn("sched", $"scheduled poll skipped: {blocked}");
                lock (_gate)
                {
                    _lastErr = blocked;
                    _lastAt = DateTimeOffset.Now;
                }

                Changed?.Invoke();
                continue;
            }

            _log.Info("sched", "scheduled poll firing");
            _ = PollAsync();
        }
    }

    private async Task PollAsync()
    {
        lock (_gate)
        {
            if (_running)
            {
                return;
            }

            _running = true;
        }

        Changed?.Invoke();
        try
        {
            var settings = _settings();
            bool persist;
            lock (_gate)
            {
                persist = _lastStored == default || DateTimeOffset.UtcNow - _lastStored >= TimeSpan.FromSeconds(settings.StoreSeconds);
            }

            var summary = await _poller.RunAsync(settings, persist, _stop.Token).ConfigureAwait(false);
            if (_stop.IsCancellationRequested)
            {
                return;
            }

            if (persist)
            {
                lock (_gate)
                {
                    _lastStored = DateTimeOffset.UtcNow;
                }
            }

            lock (_gate)
            {
                _last = summary;
                _lastErr = "";
                _lastAt = DateTimeOffset.Now;
            }

            try
            {
                var rows = _store.LatestRows(settings.WarnPct, settings.CritPct, settings.RisePctPerHour);
                var hosts = settings.LocalMode
                    ? [new HostRecord { IpAddress = "127.0.0.1", Username = "", Password = "", SharePath = "", DisplayName = "This machine" }]
                    : _hosts();
                var (_, alerts) = FleetBoard.View(hosts, rows);
                await _alerter.RunAsync(alerts, settings, DateTimeOffset.UtcNow, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _log.Warn("alert", $"alert evaluation failed: {ex.Message}");
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
            _log.Info("poll", "poll cancelled");
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                _lastErr = ex.Message;
                _lastAt = DateTimeOffset.Now;
            }

            _log.Error("poll", $"poll failed: {ex.Message}");
        }
        finally
        {
            lock (_gate)
            {
                _running = false;
            }

            Changed?.Invoke();
        }
    }
}

internal static class FleetBoard
{
    public static (List<HostRow> Board, List<HostRow> Alerts) View(IReadOnlyList<HostRecord> hosts, List<HostRow> rows)
    {
        var byAddr = new Dictionary<string, HostRecord>(StringComparer.OrdinalIgnoreCase);
        var order = new List<HostRecord>();
        foreach (var host in hosts)
        {
            if (byAddr.ContainsKey(host.IpAddress))
            {
                continue;
            }

            byAddr[host.IpAddress] = host;
            order.Add(host);
        }

        var board = new List<HostRow>();
        var alerts = new List<HostRow>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            if (!byAddr.TryGetValue(row.Address, out var host) || !seen.Add(row.Address))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(host.DisplayName))
            {
                row.Label = host.DisplayName!;
            }

            board.Add(row);
            alerts.Add(row);
        }

        foreach (var host in order)
        {
            if (seen.Contains(host.IpAddress))
            {
                continue;
            }

            board.Add(new HostRow
            {
                Address = host.IpAddress,
                Label = string.IsNullOrWhiteSpace(host.DisplayName) ? host.IpAddress : host.DisplayName!,
                Ok = false,
                Error = "not polled yet",
                Pct = -1,
                Verdict = "PENDING"
            });
        }

        return (board, alerts);
    }
}
