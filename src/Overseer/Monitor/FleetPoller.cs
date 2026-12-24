using Overseer.Data;
using Overseer.Models;

namespace Overseer.Monitor;

public sealed class FleetPoller
{
    private readonly FleetStore _store;
    private readonly FleetLog _log;
    private readonly IFleetProbeRunner _probe;
    private readonly Func<IReadOnlyList<HostRecord>> _hosts;

    public FleetPoller(FleetStore store, FleetLog log, IFleetProbeRunner probe, Func<IReadOnlyList<HostRecord>> hosts)
    {
        _store = store;
        _log = log;
        _probe = probe;
        _hosts = hosts;
    }

    public async Task<RunSummary> RunAsync(FleetSettings settings, bool persist, CancellationToken cancellationToken)
    {
        var started = DateTimeOffset.UtcNow;
        var hosts = settings.LocalMode
            ? [LocalHost()]
            : _hosts();
        _log.Info("poll", $"poll started hosts={hosts.Count} throttle={settings.Throttle} timeout_s={settings.TimeoutSec} mode={(settings.LocalMode ? "local" : "ssh")} store={persist}");

        var runId = _store.StartRun(started.ToString("O"), hosts.Count);
        var results = new ProbeResult[hosts.Count];
        using var gate = new SemaphoreSlim(Math.Max(1, settings.Throttle));
        var tasks = hosts.Select(async (host, i) =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                results[i] = await PollOneAsync(host, settings, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                gate.Release();
            }
        });
        try
        {
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }

        cancellationToken.ThrowIfCancellationRequested();

        var now = DateTimeOffset.UtcNow.ToString("O");
        var okCount = 0;
        var worst = "OK";
        foreach (var result in results)
        {
            var sample = new FleetSample
            {
                SampledAt = now,
                Address = result.Address,
                Label = result.Label,
                Ok = result.Ok,
                Error = result.Error
            };
            if (result.Ok && result.Payload is { } payload)
            {
                sample.Host = payload.Host;
                sample.CommitMb = payload.CommitMb;
                sample.LimitMb = payload.LimitMb;
                sample.CommitPct = payload.CommitPct;
                sample.PoolPagedMb = payload.PoolPagedMb;
                sample.PagefileMb = payload.PagefileMb;
                sample.PagefileAuto = payload.PagefileAuto;
                sample.ProcCount = payload.ProcCount;
                sample.UptimeH = payload.UptimeH;
                sample.CpuPct = payload.CpuPct;
                sample.CpuQueue = payload.CpuQueue;
                sample.CpuCores = payload.CpuCores;
                sample.RamMb = payload.RamMb;
                sample.MemAvailMb = payload.MemAvailMb;
                sample.Handles = payload.Handles;
                sample.Threads = payload.Threads;
                sample.OsName = payload.OsName;
                sample.Disks = payload.Disks;
                sample.Nets = payload.Nets;
                sample.Temps = payload.Temps;
                sample.Top = payload.Top;
                foreach (var disk in payload.Disks)
                {
                    if (sample.DiskWorst.Length == 0 || disk.UsedPct > sample.DiskUsedPct)
                    {
                        sample.DiskUsedPct = disk.UsedPct;
                        sample.DiskWorst = disk.Name;
                    }
                }

                foreach (var nic in payload.Nets)
                {
                    sample.NetRxBps += nic.RxBps;
                    sample.NetTxBps += nic.TxBps;
                }

                okCount++;
                _log.Debug("poll", $"host ok {result.Label} {result.Address} commit_pct={sample.CommitPct:0.0} lhm={payload.Lhm}");
            }
            else
            {
                _log.Warn("poll", $"host unreachable {result.Label} {result.Address} err={result.Error}");
            }

            _store.Remember(sample);
            if (persist)
            {
                try
                {
                    _store.InsertSample(sample);
                }
                catch (Exception ex)
                {
                    _log.Error("poll", $"store sample failed {result.Label}: {ex.Message}");
                }
            }

            if (!result.Ok && worst != "CRITICAL")
            {
                worst = "UNREACHABLE";
            }
            else if (result.Ok && result.Payload is { } pl && pl.CommitPct >= settings.CritPct)
            {
                worst = "CRITICAL";
            }
            else if (result.Ok && result.Payload is { } watch && watch.CommitPct >= settings.WarnPct && worst == "OK")
            {
                worst = "WATCH";
            }
        }

        long pruned = 0;
        if (persist)
        {
            pruned = _store.Prune(settings.KeepDays);
        }

        var summary = new RunSummary
        {
            StartedAt = started,
            Duration = DateTimeOffset.UtcNow - started,
            Hosts = hosts.Count,
            Ok = okCount,
            Unreachable = hosts.Count - okCount,
            Worst = worst,
            Pruned = pruned,
            Stored = persist
        };
        _store.EndRun(runId, DateTimeOffset.UtcNow.ToString("O"), okCount, worst, "");
        var line = $"poll finished hosts={summary.Hosts} ok={okCount} unreachable={summary.Unreachable} worst={worst} dur={summary.Duration.TotalSeconds:0.0}s pruned={pruned}";
        if (okCount < hosts.Count)
        {
            _log.Warn("poll", line);
        }
        else
        {
            _log.Info("poll", line);
        }

        return summary;
    }

    private async Task<ProbeResult> PollOneAsync(HostRecord host, FleetSettings settings, CancellationToken cancellationToken)
    {
        var address = settings.LocalMode ? "127.0.0.1" : host.IpAddress;
        var label = settings.LocalMode
            ? "This machine"
            : (string.IsNullOrWhiteSpace(host.DisplayName) ? host.IpAddress : host.DisplayName!);
        var result = new ProbeResult { Address = address, Label = label };
        var lhmTask = _probe.FetchLhmAsync(address, settings.LocalMode, cancellationToken);
        try
        {
            var payload = await _probe.ProbeAsync(host, settings, cancellationToken).ConfigureAwait(false);
            var lhm = await lhmTask.ConfigureAwait(false);
            if (lhm is { Length: > 0 })
            {
                try
                {
                    LhmParser.Merge(payload, lhm);
                }
                catch (Exception ex)
                {
                    _log.Debug("poll", $"lhm ignored {label} {address}: {ex.Message}");
                }
            }

            result.Ok = true;
            result.Payload = payload;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(ex.Message, ex, cancellationToken);
        }
        catch (Exception ex)
        {
            result.Error = ex.Message;
            try
            {
                await lhmTask.ConfigureAwait(false);
            }
            catch
            {
                // The probe failure is the result; a parallel LHM miss is expected.
            }
        }

        return result;
    }

    private static HostRecord LocalHost() => new()
    {
        IpAddress = "127.0.0.1",
        Username = Environment.UserName,
        Password = "",
        SharePath = "",
        DisplayName = "This machine"
    };

    private sealed class ProbeResult
    {
        public string Address { get; set; } = "";
        public string Label { get; set; } = "";
        public bool Ok { get; set; }
        public string Error { get; set; } = "";
        public ProbePayload? Payload { get; set; }
    }
}
