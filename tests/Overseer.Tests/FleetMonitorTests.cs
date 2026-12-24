using System.Text;
using System.Globalization;
using Overseer.Models;
using Overseer.Monitor;
using Overseer.Services;
using Overseer.ViewModels;
using Xunit;

namespace Overseer.Tests;

public class FleetMonitorTests
{
    private const string LhmFixture = """
        {
          "Text": "Sensor",
          "Children": [{
            "Text": "BOX",
            "Children": [
              {"Text": "Intel Core i7-9750H", "Children": [
                {"Text": "Load", "Children": [
                  {"Text": "CPU Total", "Value": "8.5 %"},
                  {"Text": "CPU Core #1", "Value": "3.1 %"}
                ]},
                {"Text": "Temperatures", "Children": [
                  {"Text": "CPU Package", "Value": "67.0 °C"},
                  {"Text": "Core Max", "Value": "69.0 °C"},
                  {"Text": "Core Average", "Value": "65.8 °C"},
                  {"Text": "CPU Core #1", "Value": "65.0 °C"},
                  {"Text": "CPU Core #1 Distance to TjMax", "Value": "35.0 °C"},
                  {"Text": "Temperature #2", "Value": "111.5 °C"}
                ]}
              ]},
              {"Text": "Nuvoton NCT6779D", "Children": [
                {"Text": "Temperatures", "Children": [
                  {"Text": "CPU Core", "Value": "46.0 °C"},
                  {"Text": "Temperature #2", "Value": "111.5 °C"},
                  {"Text": "Temperature #4", "Value": "106.0 °C"}
                ]}
              ]},
              {"Text": "NVIDIA GeForce RTX 3070", "Children": [
                {"Text": "Temperatures", "Children": [
                  {"Text": "GPU Core", "Value": "55.0 °C"},
                  {"Text": "GPU Hot Spot", "Value": "70.0 °C"},
                  {"Text": "GPU Memory Junction", "Value": "80.0 °C"}
                ]}
              ]},
              {"Text": "Virtual Memory", "Children": [
                {"Text": "Load", "Children": [{"Text": "Memory", "Value": "52.6 %"}]},
                {"Text": "Data", "Children": [
                  {"Text": "Memory Used", "Value": "25.7 GB"},
                  {"Text": "Memory Available", "Value": "23.2 GB"}
                ]}
              ]},
              {"Text": "Total Memory", "Children": [
                {"Text": "Data", "Children": [
                  {"Text": "Memory Used", "Value": "19.1 GB"},
                  {"Text": "Memory Available", "Value": "12.8 GB"}
                ]}
              ]},
              {"Text": "FORESEE", "Children": [
                {"Text": "Load", "Children": [{"Text": "Used Space", "Value": "92.1 %"}]},
                {"Text": "Data", "Children": [{"Text": "Free Space", "Value": "20.1 GB"}]},
                {"Text": "Temperatures", "Children": [
                  {"Text": "Composite Temperature", "Value": "50.0 °C"},
                  {"Text": "Warning Temperature", "Value": "84.0 °C"},
                  {"Text": "Critical Temperature", "Value": "89.0 °C"}
                ]}
              ]},
              {"Text": "Ethernet 5", "Children": [
                {"Text": "Throughput", "Children": [
                  {"Text": "Upload Speed", "Value": "249.4 KB/s"},
                  {"Text": "Download Speed", "Value": "44.9 KB/s"}
                ]}
              ]},
              {"Text": "Ethernet 5-Npcap Packet Driver (NPCAP)-0000", "Children": [
                {"Text": "Throughput", "Children": [
                  {"Text": "Upload Speed", "Value": "249.4 KB/s"},
                  {"Text": "Download Speed", "Value": "44.9 KB/s"}
                ]}
              ]},
              {"Text": "Tailscale", "Children": [
                {"Text": "Throughput", "Children": [
                  {"Text": "Upload Speed", "Value": "1.0 KB/s"},
                  {"Text": "Download Speed", "Value": "2.0 KB/s"}
                ]}
              ]}
            ]
          }]
        }
        """;

    [Fact]
    public void Probe_command_reads_script_from_stdin()
    {
        Assert.Equal("powershell -NoProfile -ExecutionPolicy Bypass -Command -", FleetProbeRunner.ProbeCommand);
        Assert.DoesNotContain("EncodedCommand", FleetProbeRunner.ProbeCommand, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Embedded_probe_is_the_fleet_mem_script()
    {
        var asm = typeof(FleetProbeRunner).Assembly;
        using var stream = asm.GetManifestResourceStream("Overseer.Assets.fleet-probe.ps1");
        Assert.NotNull(stream);
        using var reader = new StreamReader(stream!, Encoding.UTF8);
        var script = reader.ReadToEnd();
        Assert.Contains("http://127.0.0.1:8085/data.json", script);
        Assert.Contains("ConvertTo-Json -Compress -Depth 5", script);
        Assert.DoesNotContain("EncodedCommand", script);
    }

    [Fact]
    public void Lhm_replaces_only_counters_it_has()
    {
        var cpu = 1.0;
        var queue = 1.0;
        var payload = new ProbePayload
        {
            CommitMb = 1,
            LimitMb = 2,
            CommitPct = 3,
            PoolPagedMb = 999,
            PagefileMb = 17000,
            ProcCount = 40,
            CpuPct = cpu,
            CpuQueue = queue,
            CpuName = "from-cim",
            OsName = "Windows 10",
            UptimeH = 12,
            Disks = [new DiskStat { Name = "C:", TotalMb = 100, FreeMb = 10, UsedPct = 90 }]
        };

        LhmParser.Merge(payload, Encoding.UTF8.GetBytes(LhmFixture));

        Assert.Equal((long)Math.Round(25.7 * 1024), payload.CommitMb);
        Assert.Equal(payload.CommitMb + (long)Math.Round(23.2 * 1024), payload.LimitMb);
        Assert.Equal(52.6, payload.CommitPct);
        Assert.Equal((long)Math.Round(19.1 * 1024) + (long)Math.Round(12.8 * 1024), payload.RamMb);
        Assert.Equal((long)Math.Round(12.8 * 1024), payload.MemAvailMb);
        Assert.Equal(8.5, payload.CpuPct);
        Assert.Equal("Intel Core i7-9750H", payload.CpuName);
        Assert.Single(payload.Disks);
        Assert.Equal("FORESEE", payload.Disks[0].Name);
        Assert.Equal(92.1, payload.Disks[0].UsedPct);
        Assert.Equal(2, payload.Nets.Count);
        Assert.Equal("Ethernet 5", payload.Nets[0].Name);

        Assert.Equal(
            [
                ("cpu", "CPU Package", 67.0),
                ("cpu", "Core Max", 69.0),
                ("gpu", "GPU Core (NVIDIA GeForce RTX 3070)", 55.0),
                ("gpu", "GPU Hot Spot (NVIDIA GeForce RTX 3070)", 70.0),
                ("gpu", "GPU Memory Junction (NVIDIA GeForce RTX 3070)", 80.0),
                ("board", "CPU Core", 46.0),
                ("disk", "FORESEE", 50.0)
            ],
            payload.Temps.Select(t => (t.Kind, t.Name, t.TempC)).ToArray());

        foreach (var bad in new[] { "Temperature #2", "Warning", "Critical", "TjMax", "Core Average", "CPU Core #1" })
        {
            Assert.DoesNotContain(payload.Temps, t => t.Name.Contains(bad, StringComparison.Ordinal));
        }

        Assert.DoesNotContain("npcap", payload.Lhm, StringComparison.OrdinalIgnoreCase);
        foreach (var want in new[] { "commit", "ram", "cpu", "disk", "net", "temp" })
        {
            Assert.Contains(want, payload.Lhm);
        }

        Assert.Equal(999, payload.PoolPagedMb);
        Assert.Equal(17000, payload.PagefileMb);
        Assert.Equal(40, payload.ProcCount);
        Assert.Equal("Windows 10", payload.OsName);
        Assert.Equal(12, payload.UptimeH);
        Assert.Equal(1, payload.CpuQueue);
    }

    [Fact]
    public void Lhm_miss_leaves_payload_untouched()
    {
        var payload = new ProbePayload { CommitMb = 10, LimitMb = 20, OsName = "Windows" };
        LhmParser.Merge(payload, Encoding.UTF8.GetBytes(
            """{"Text":"Sensor","Children":[{"Text":"BOX","Children":[{"Text":"Nuvoton","Children":[{"Text":"Temperatures","Children":[{"Text":"Temperature #2","Value":"111.5 °C"}]}]}]}]}"""));
        Assert.Equal(10, payload.CommitMb);
        Assert.Equal("", payload.Lhm);
        Assert.Empty(payload.Temps);

        Assert.ThrowsAny<Exception>(() => LhmParser.Merge(payload, Encoding.UTF8.GetBytes("not json")));
        Assert.Equal(10, payload.CommitMb);
    }

    [Fact]
    public void Lhm_cpu_core_is_fallback_when_package_is_missing()
    {
        var payload = new ProbePayload();
        LhmParser.Merge(payload, Encoding.UTF8.GetBytes(
            """{"Text":"Sensor","Children":[{"Text":"BOX","Children":[{"Text":"Nuvoton NCT6779D","Children":[{"Text":"Temperatures","Children":[{"Text":"CPU Core","Value":"46.0 °C"},{"Text":"Temperature #2","Value":"111.5 °C"},{"Text":"Temperature #4","Value":"106.0 °C"}]}]}]}]}"""));
        Assert.Single(payload.Temps);
        Assert.Equal("cpu", payload.Temps[0].Kind);
        Assert.Equal("CPU Core", payload.Temps[0].Name);
        Assert.Equal(46, payload.Temps[0].TempC);
    }

    [Fact]
    public void Probe_json_unwraps_single_object_arrays_and_keeps_nulls()
    {
        var line = ProbeJson.LastJsonLine("warning\n{\"ok\":true,\"host\":\"BOX\",\"cpu_pct\":null,\"disks\":{\"name\":\"C:\",\"total_mb\":100,\"free_mb\":10,\"used_pct\":90},\"temps\":[],\"top\":[]}\n");
        Assert.NotNull(line);
        var payload = ProbeJson.Parse(line!);
        Assert.True(payload.Ok);
        Assert.Null(payload.CpuPct);
        Assert.Single(payload.Disks);
        Assert.Equal("C:", payload.Disks[0].Name);
        Assert.Empty(payload.Temps);
    }

    [Fact]
    public void Verdicts_use_commit_charge()
    {
        Assert.Equal("UNREACHABLE", FleetMath.VerdictFor(false, 10, 80, 90));
        Assert.Equal("OK", FleetMath.VerdictFor(true, 79.9, 80, 90));
        Assert.Equal("WATCH", FleetMath.VerdictFor(true, 80, 80, 90));
        Assert.Equal("CRITICAL", FleetMath.VerdictFor(true, 90, 80, 90));
        Assert.Equal("—", FleetFormat.Temp(null));
        Assert.Equal("—", FleetFormat.Pct(null));
        Assert.Null(FleetMath.RamPct(0, 0));
    }

    [Fact]
    public void Settings_reject_warn_at_or_above_critical_and_clamp_interval()
    {
        var path = Path.Combine(Path.GetTempPath(), $"overseer-monitor-{Guid.NewGuid():N}.json");
        try
        {
            var settings = FleetSettings.Defaults();
            settings.WarnPct = 90;
            settings.CritPct = 90;
            Assert.Throws<InvalidOperationException>(() => settings.Save(path));

            settings = FleetSettings.Defaults();
            settings.ScheduleSeconds = 1;
            settings.StoreSeconds = 0;
            settings.Save(path);
            var loaded = FleetSettings.Load(path);
            Assert.Equal(5, loaded.ScheduleSeconds);
            Assert.Equal(300, loaded.StoreSeconds);
            Assert.Equal(80, loaded.WarnPct);
            Assert.Equal(90, loaded.CritPct);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Telegram_token_is_stored_as_a_blob_and_blank_save_keeps_it()
    {
        var settings = FleetSettings.Defaults();
        var protector = new PlainTextPasswordProtector();
        settings.SetTelegramToken(protector, "secret-token");
        Assert.True(settings.HasTelegramToken);
        Assert.DoesNotContain("secret-token", settings.Alert.TelegramBotBlob);
        settings.SetTelegramToken(protector, "");
        Assert.Equal("secret-token", settings.UnprotectTelegramToken(protector));
    }

    [Fact]
    public void Temps_are_stored_and_missing_temps_are_unmeasured()
    {
        var path = Path.Combine(Path.GetTempPath(), $"overseer-monitor-{Guid.NewGuid():N}.db");
        try
        {
            using var store = new FleetStore(path);
            var t0 = new DateTimeOffset(2026, 12, 23, 3, 0, 0, TimeSpan.Zero);
            store.InsertSample(Sample("10.0.0.5", t0.AddMinutes(-5), 65));
            store.InsertSample(Sample("10.0.0.5", t0, 67));
            store.InsertSample(new FleetSample
            {
                Address = "10.0.0.6",
                Label = "A6",
                SampledAt = t0.ToString("O"),
                Ok = true,
                CommitMb = 1000,
                LimitMb = 2000,
                CommitPct = 50
            });

            var detail = store.HostDetail("10.0.0.5");
            Assert.Equal(2, detail.Temps.Count);
            Assert.Equal(67, detail.TempC);
            Assert.Equal("CPU Package", detail.TempName);

            var rows = store.LatestRows(80, 90, 3);
            var withTemp = Assert.Single(rows, r => r.Address == "10.0.0.5");
            Assert.Equal(67, withTemp.TempC);
            var missing = Assert.Single(rows, r => r.Address == "10.0.0.6");
            Assert.Null(missing.TempC);

            var cleared = Sample("10.0.0.5", t0.AddSeconds(30), null);
            store.InsertSample(cleared);
            rows = store.LatestRows(80, 90, 3);
            Assert.Null(Assert.Single(rows, r => r.Address == "10.0.0.5").TempC);
            detail = store.HostDetail("10.0.0.5");
            Assert.Empty(detail.Temps);
            Assert.Null(detail.TempC);

            store.Remember(new FleetSample
            {
                Address = "10.0.0.5",
                Label = "A5",
                SampledAt = t0.AddMinutes(1).ToString("O"),
                Ok = true,
                CommitMb = 1000,
                LimitMb = 2000,
                CommitPct = 50,
                Temps = [new TempStat { Kind = "disk", Name = "FORESEE", TempC = 88 }]
            });
            rows = store.LatestRows(80, 90, 3);
            var live = Assert.Single(rows, r => r.Address == "10.0.0.5");
            Assert.Equal(88, live.TempC);
            Assert.Equal("FORESEE", live.TempName);
            detail = store.HostDetail("10.0.0.5");
            Assert.Single(detail.Temps);
            Assert.Equal(88, detail.TempC);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Detail_temp_spark_is_not_clamped_at_100()
    {
        var path = Path.Combine(Path.GetTempPath(), $"overseer-monitor-{Guid.NewGuid():N}.db");
        try
        {
            using var store = new FleetStore(path);
            var t0 = new DateTimeOffset(2026, 12, 23, 4, 0, 0, TimeSpan.Zero);
            double[] temps = [95, 105, 112];
            for (var i = 0; i < temps.Length; i++)
            {
                store.InsertSample(new FleetSample
                {
                    Address = "10.0.0.8",
                    Label = "H",
                    SampledAt = t0.AddMinutes(i).ToString("O"),
                    Ok = true,
                    CommitMb = 1000,
                    LimitMb = 2000,
                    CommitPct = 50,
                    Temps = [new TempStat { Kind = "gpu", Name = "GPU Hot Spot", TempC = temps[i] }]
                });
            }

            var detail = store.HostDetail("10.0.0.8");
            Assert.Equal(3, detail.TempSpark.Points.Count);
            Assert.True(detail.TempSpark.Points[2].Y < detail.TempSpark.Points[1].Y - 0.5);
            Assert.True(detail.TempSpark.Points[2].Y >= 4);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Board_drops_removed_hosts_and_pending_rows_are_not_alerts()
    {
        var hosts = new[]
        {
            Host("10.0.0.1", "Kept"),
            Host("10.0.0.2", "New"),
            Host("10.0.0.1", "Dup"),
            Host("10.0.0.3", "Live")
        };
        var rows = new List<HostRow>
        {
            new() { Address = "10.0.0.9", Label = "Gone", Ok = true, Pct = 95, Verdict = "CRITICAL" },
            new() { Address = "10.0.0.1", Label = "OldLabel", Ok = true, Pct = 40, Verdict = "OK" },
            new() { Address = "10.0.0.3", Label = "Snap", Ok = true, Pct = 10, Verdict = "OK" }
        };

        var (board, alerts) = FleetBoard.View(hosts, rows);
        Assert.Equal(3, board.Count);
        Assert.DoesNotContain(board, r => r.Address == "10.0.0.9");
        Assert.Equal("Kept", board.Single(r => r.Address == "10.0.0.1").Label);
        var pending = board.Single(r => r.Address == "10.0.0.2");
        Assert.Equal("PENDING", pending.Verdict);
        Assert.Equal("not polled yet", pending.Error);
        Assert.False(pending.Ok);
        Assert.Equal(2, alerts.Count);
        Assert.DoesNotContain(alerts, r => r.Verdict == "PENDING" || r.Address == "10.0.0.9");
    }

    [Fact]
    public void Polling_cannot_start_without_a_stored_ssh_password_except_in_local_mode()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"overseer-monitor-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            using var store = new FleetStore(Path.Combine(dir, "monitor.db"));
            var log = new FleetLog(Path.Combine(dir, "monitor.log"));
            var settings = FleetSettings.Defaults();
            var hosts = new List<HostRecord> { Host("10.0.0.1", "A", password: "") };
            var poller = new FleetPoller(store, log, new NoopProbe(), () => hosts);
            var alerter = new FleetAlerter(store, log, new PlainTextPasswordProtector());
            using var scheduler = new FleetScheduler(poller, store, alerter, log, () => settings, () => hosts);

            Assert.False(scheduler.Polling);
            Assert.Contains("password", scheduler.StartBlockedReason(), StringComparison.OrdinalIgnoreCase);
            Assert.Contains("password", scheduler.StartPolling(), StringComparison.OrdinalIgnoreCase);
            Assert.False(scheduler.Polling);

            settings.LocalMode = true;
            Assert.Null(scheduler.StartBlockedReason());
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task Fetch_updates_the_live_view_without_writing_history_until_store()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"overseer-monitor-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            using var store = new FleetStore(Path.Combine(dir, "monitor.db"));
            var log = new FleetLog(Path.Combine(dir, "monitor.log"));
            var hosts = new List<HostRecord> { Host("10.0.0.4", "Box", password: "pw") };
            var poller = new FleetPoller(store, log, new FixedProbe(), () => hosts);
            var settings = FleetSettings.Defaults();

            var live = await poller.RunAsync(settings, persist: false, CancellationToken.None);
            Assert.False(live.Stored);
            Assert.Equal(0, store.CountSamples());
            var rows = store.LatestRows(80, 90, 2);
            var row = Assert.Single(rows);
            Assert.Equal(41.5, row.Pct);
            Assert.Null(row.TempC);

            var stored = await poller.RunAsync(settings, persist: true, CancellationToken.None);
            Assert.True(stored.Stored);
            Assert.Equal(1, store.CountSamples());
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static FleetSample Sample(string address, DateTimeOffset at, double? cpuTemp) => new()
    {
        Address = address,
        Label = "A5",
        SampledAt = at.ToString("O"),
        Ok = true,
        CommitMb = 1000,
        LimitMb = 2000,
        CommitPct = 50,
        RamMb = 8192,
        MemAvailMb = 4096,
        CpuPct = 10,
        DiskUsedPct = 50,
        Disks = [new DiskStat { Name = "FORESEE", TotalMb = 1000, FreeMb = 500, UsedPct = 50 }],
        Temps = cpuTemp is { } c
            ?
            [
                new TempStat { Kind = "cpu", Name = "CPU Package", TempC = c },
                new TempStat { Kind = "disk", Name = "FORESEE", TempC = 50 }
            ]
            : []
    };

    private static HostRecord Host(string ip, string name, string password = "pw") => new()
    {
        IpAddress = ip,
        Username = "user",
        Password = password,
        SharePath = "",
        DisplayName = name
    };

    private sealed class NoopProbe : IFleetProbeRunner
    {
        public Task<ProbePayload> ProbeAsync(HostRecord host, FleetSettings settings, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("probe should not run");

        public Task<byte[]?> FetchLhmAsync(string host, bool local, CancellationToken cancellationToken) =>
            Task.FromResult<byte[]?>(null);
    }

    private sealed class FixedProbe : IFleetProbeRunner
    {
        public Task<ProbePayload> ProbeAsync(HostRecord host, FleetSettings settings, CancellationToken cancellationToken) =>
            Task.FromResult(new ProbePayload
            {
                Ok = true,
                Host = "BOX",
                CommitMb = 830,
                LimitMb = 2000,
                CommitPct = 41.5,
                RamMb = 8192,
                MemAvailMb = 4096,
                CpuPct = 12
            });

        public Task<byte[]?> FetchLhmAsync(string host, bool local, CancellationToken cancellationToken) =>
            Task.FromResult<byte[]?>(null);
    }

    [Fact]
    public void Rejected_threshold_save_leaves_the_live_clone_source_unchanged()
    {
        var path = Path.Combine(Path.GetTempPath(), $"overseer-monitor-{Guid.NewGuid():N}.json");
        try
        {
            var live = FleetSettings.Defaults();
            live.Save(path);
            var next = live.Clone();
            next.WarnPct = 95;
            next.CritPct = 90;
            Assert.Throws<InvalidOperationException>(() => next.Save(path));
            Assert.Equal(80, live.WarnPct);
            Assert.Equal(90, live.CritPct);
            var loaded = FleetSettings.Load(path);
            Assert.Equal(80, loaded.WarnPct);
            Assert.Equal(90, loaded.CritPct);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Settings_numbers_parse_invariantly_and_accept_a_decimal_comma()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            Assert.Equal(2.5, FleetMonitorViewModel.ParseDouble("2.5", 0));
            Assert.Equal(2.5, FleetMonitorViewModel.ParseDouble("2,5", 0));
            Assert.Equal(0, FleetMonitorViewModel.ParseDouble("1,000", 0));
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            Assert.Equal(2.5, FleetMonitorViewModel.ParseDouble("2.5", 0));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void Display_stamps_use_local_time()
    {
        var utc = new DateTimeOffset(2026, 12, 23, 15, 4, 5, TimeSpan.Zero);
        var local = utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
        Assert.Equal(local, FleetFormat.Stamp(utc.ToString("O")));
    }

    [Fact]
    public void Retention_drops_samples_older_than_keep_days()
    {
        var path = Path.Combine(Path.GetTempPath(), $"overseer-monitor-{Guid.NewGuid():N}.db");
        try
        {
            using var store = new FleetStore(path);
            store.InsertSample(new FleetSample
            {
                Address = "10.0.0.7",
                Label = "Old",
                SampledAt = DateTimeOffset.UtcNow.AddDays(-30).AddHours(-2).ToString("O"),
                Ok = true,
                CommitMb = 1000,
                LimitMb = 2000,
                CommitPct = 50
            });
            store.InsertSample(new FleetSample
            {
                Address = "10.0.0.7",
                Label = "New",
                SampledAt = DateTimeOffset.UtcNow.AddHours(-1).ToString("O"),
                Ok = true,
                CommitMb = 1000,
                LimitMb = 2000,
                CommitPct = 50
            });
            Assert.Equal(1, store.Prune(30));
            Assert.Equal(1, store.CountSamples());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Cancelled_ssh_probe_returns_without_waiting_for_the_command_timeout()
    {
        using var server = new HangSshServer();
        var host = new HostRecord
        {
            IpAddress = "127.0.0.1",
            Username = "user",
            Password = "pw",
            SharePath = "",
            DisplayName = "Hang",
            SshPort = server.Port
        };
        var settings = FleetSettings.Defaults();
        settings.TimeoutSec = 2;
        var runner = new FleetProbeRunner();
        using var cts = new CancellationTokenSource();
        var probe = runner.ProbeAsync(host, settings, cts.Token);
        await server.Executed.WaitAsync(TimeSpan.FromSeconds(10));
        await Task.Delay(150);
        var started = DateTime.UtcNow;
        cts.Cancel();
        var finished = await Task.WhenAny(probe, Task.Delay(TimeSpan.FromSeconds(3)));
        Assert.Same(probe, finished);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(2));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => probe);
    }

    [Fact]
    public async Task Cancelled_ssh_probe_returns_while_the_handshake_is_waiting_for_a_banner()
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        System.Net.Sockets.TcpClient? accepted = null;
        var accept = Task.Run(async () => accepted = await listener.AcceptTcpClientAsync());
        try
        {
            var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            var host = new HostRecord
            {
                IpAddress = "127.0.0.1",
                Username = "user",
                Password = "pw",
                SharePath = "",
                DisplayName = "Banner",
                SshPort = port
            };
            var settings = FleetSettings.Defaults();
            settings.TimeoutSec = 20;
            var runner = new FleetProbeRunner();
            using var cts = new CancellationTokenSource();
            var probe = runner.ProbeAsync(host, settings, cts.Token);
            await accept.WaitAsync(TimeSpan.FromSeconds(5));
            await Task.Delay(200);
            var started = DateTime.UtcNow;
            cts.Cancel();
            var finished = await Task.WhenAny(probe, Task.Delay(TimeSpan.FromSeconds(3)));
            Assert.Same(probe, finished);
            Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(2));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => probe);
        }
        finally
        {
            accepted?.Dispose();
            listener.Stop();
        }
    }

    [Fact]
    public async Task Cancelled_ssh_probe_returns_after_the_banner_when_key_exchange_stalls()
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        System.Net.Sockets.TcpClient? accepted = null;
        var accept = Task.Run(async () =>
        {
            accepted = await listener.AcceptTcpClientAsync();
            var banner = "SSH-2.0-OpenSSH_9.0\r\n"u8.ToArray();
            await accepted.GetStream().WriteAsync(banner);
            await accepted.GetStream().FlushAsync();
        });
        try
        {
            var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            var host = ProbeHost(port, "Kex");
            var settings = FleetSettings.Defaults();
            settings.TimeoutSec = 20;
            var runner = new FleetProbeRunner();
            using var cts = new CancellationTokenSource();
            var probe = runner.ProbeAsync(host, settings, cts.Token);
            await accept.WaitAsync(TimeSpan.FromSeconds(5));
            await Task.Delay(300);
            await AssertCancelledPromptly(probe, cts);
        }
        finally
        {
            accepted?.Dispose();
            listener.Stop();
        }
    }

    [Fact]
    public async Task Cancelled_ssh_probe_returns_when_authentication_stalls()
    {
        using var server = new HangSshServer(stallAuthentication: true);
        var settings = FleetSettings.Defaults();
        settings.TimeoutSec = 20;
        var runner = new FleetProbeRunner();
        using var cts = new CancellationTokenSource();
        var probe = runner.ProbeAsync(ProbeHost(server.Port, "Auth"), settings, cts.Token);
        await server.AuthStarted.WaitAsync(TimeSpan.FromSeconds(10));
        await AssertCancelledPromptly(probe, cts);
    }

    [Fact]
    public async Task Cancelled_poll_writes_neither_samples_nor_alert_state()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"overseer-monitor-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            using var store = new FleetStore(Path.Combine(dir, "monitor.db"));
            var log = new FleetLog(Path.Combine(dir, "monitor.log"));
            var hosts = new List<HostRecord> { Host("10.0.0.8", "Wait", password: "pw") };
            var probe = new HangingProbe();
            var poller = new FleetPoller(store, log, probe, () => hosts);
            var settings = FleetSettings.Defaults();
            settings.Alert.Enabled = true;
            settings.Alert.WebhookUrl = "http://127.0.0.1:1/overseer-cancel";
            var alerter = new FleetAlerter(store, log, new PlainTextPasswordProtector());
            using var scheduler = new FleetScheduler(poller, store, alerter, log, () => settings, () => hosts);
            scheduler.StartLoop();
            Assert.DoesNotContain("password", scheduler.StartPolling(), StringComparison.OrdinalIgnoreCase);
            await probe.Started.Task.WaitAsync(TimeSpan.FromSeconds(8));
            scheduler.Dispose();

            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(3);
            while (scheduler.Running && DateTime.UtcNow < deadline)
            {
                await Task.Delay(20);
            }

            Assert.False(scheduler.Running);
            Assert.Equal(0, store.CountSamples());
            Assert.Empty(store.AlertStates());
            Assert.Empty(store.LatestRows(80, 90, 2));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static HostRecord ProbeHost(int port, string name) => new()
    {
        IpAddress = "127.0.0.1",
        Username = "user",
        Password = "pw",
        SharePath = "",
        DisplayName = name,
        SshPort = port
    };

    private static async Task AssertCancelledPromptly(Task probe, CancellationTokenSource cts)
    {
        var started = DateTime.UtcNow;
        cts.Cancel();
        var finished = await Task.WhenAny(probe, Task.Delay(TimeSpan.FromSeconds(3)));
        Assert.Same(probe, finished);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(2));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => probe);
    }

    private sealed class HangingProbe : IFleetProbeRunner
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<ProbePayload> ProbeAsync(HostRecord host, FleetSettings settings, CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            throw new InvalidOperationException("hanging probe should only end by cancellation");
        }

        public Task<byte[]?> FetchLhmAsync(string host, bool local, CancellationToken cancellationToken) =>
            Task.FromResult<byte[]?>(null);
    }
}
