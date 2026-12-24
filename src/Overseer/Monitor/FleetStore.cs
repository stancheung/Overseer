using Microsoft.Data.Sqlite;

namespace Overseer.Monitor;

public sealed class FleetStore : IDisposable
{
    private readonly string _connectionString;
    private readonly object _snapLock = new();
    private readonly Dictionary<string, FleetSample> _snap = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<HistoryPoint>> _live = new(StringComparer.OrdinalIgnoreCase);

    public FleetStore(string databasePath)
    {
        var dir = Path.GetDirectoryName(databasePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Cache = SqliteCacheMode.Shared
        }.ConnectionString;
        Migrate();
    }

    public void Remember(FleetSample sample)
    {
        lock (_snapLock)
        {
            _snap[sample.Address] = sample;
            if (!sample.Ok)
            {
                return;
            }

            if (!_live.TryGetValue(sample.Address, out var ring))
            {
                ring = [];
                _live[sample.Address] = ring;
            }

            ring.Add(HistoryPointOf(sample));
            if (ring.Count > SparklineBuilder.LiveTailPoints)
            {
                ring.RemoveRange(0, ring.Count - SparklineBuilder.LiveTailPoints);
            }
        }
    }

    public long StartRun(string startedAt, int hosts)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO poll_runs (started_at, hosts) VALUES ($t, $h); SELECT last_insert_rowid();";
        command.Parameters.AddWithValue("$t", startedAt);
        command.Parameters.AddWithValue("$h", hosts);
        return (long)(command.ExecuteScalar() ?? 0L);
    }

    public void EndRun(long id, string endedAt, int okCount, string worst, string note)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE poll_runs SET ended_at=$e, ok_count=$ok, worst=$w, note=$n WHERE id=$id;";
        command.Parameters.AddWithValue("$e", endedAt);
        command.Parameters.AddWithValue("$ok", okCount);
        command.Parameters.AddWithValue("$w", worst);
        command.Parameters.AddWithValue("$n", note);
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    public void InsertSample(FleetSample sample)
    {
        using var connection = Open();
        using var tx = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText =
            """
            INSERT INTO samples (sampled_at,address,label,host,ok,error,commit_mb,limit_mb,
                                 commit_pct,pool_paged_mb,pagefile_mb,pagefile_auto,ram_mb,proc_count,uptime_h,
                                 cpu_pct,cpu_queue,mem_avail_mb,handles,threads,disk_used_pct,disk_worst,
                                 net_rx_bps,net_tx_bps,os_name)
            VALUES ($at,$addr,$label,$host,$ok,$err,$commit,$limit,$pct,$pool,$pf,$pfauto,$ram,$procs,$uptime,
                    $cpu,$queue,$avail,$handles,$threads,$disk,$worst,$rx,$tx,$os);
            SELECT last_insert_rowid();
            """;
        command.Parameters.AddWithValue("$at", sample.SampledAt);
        command.Parameters.AddWithValue("$addr", sample.Address);
        command.Parameters.AddWithValue("$label", sample.Label);
        if (sample.Ok)
        {
            command.Parameters.AddWithValue("$host", NullIfEmpty(sample.Host));
            command.Parameters.AddWithValue("$ok", 1);
            command.Parameters.AddWithValue("$err", DBNull.Value);
            command.Parameters.AddWithValue("$commit", sample.CommitMb);
            command.Parameters.AddWithValue("$limit", sample.LimitMb);
            command.Parameters.AddWithValue("$pct", sample.CommitPct);
            command.Parameters.AddWithValue("$pool", sample.PoolPagedMb);
            command.Parameters.AddWithValue("$pf", sample.PagefileMb);
            command.Parameters.AddWithValue("$pfauto", sample.PagefileAuto is { } auto ? (auto ? 1 : 0) : DBNull.Value);
            command.Parameters.AddWithValue("$ram", sample.RamMb > 0 ? sample.RamMb : DBNull.Value);
            command.Parameters.AddWithValue("$procs", sample.ProcCount);
            command.Parameters.AddWithValue("$uptime", sample.UptimeH);
            command.Parameters.AddWithValue("$cpu", sample.CpuPct is { } cpu ? cpu : DBNull.Value);
            command.Parameters.AddWithValue("$queue", sample.CpuQueue is { } q ? q : DBNull.Value);
            command.Parameters.AddWithValue("$avail", sample.MemAvailMb);
            command.Parameters.AddWithValue("$handles", sample.Handles);
            command.Parameters.AddWithValue("$threads", sample.Threads);
            command.Parameters.AddWithValue("$disk", sample.Disks.Count > 0 ? sample.DiskUsedPct : DBNull.Value);
            command.Parameters.AddWithValue("$worst", NullIfEmpty(sample.DiskWorst));
            command.Parameters.AddWithValue("$rx", sample.NetRxBps);
            command.Parameters.AddWithValue("$tx", sample.NetTxBps);
            command.Parameters.AddWithValue("$os", NullIfEmpty(sample.OsName));
        }
        else
        {
            command.Parameters.AddWithValue("$host", DBNull.Value);
            command.Parameters.AddWithValue("$ok", 0);
            command.Parameters.AddWithValue("$err", NullIfEmpty(sample.Error));
            foreach (var name in new[] { "$commit", "$limit", "$pct", "$pool", "$pf", "$pfauto", "$ram", "$procs", "$uptime", "$cpu", "$queue", "$avail", "$handles", "$threads", "$disk", "$worst", "$rx", "$tx", "$os" })
            {
                command.Parameters.AddWithValue(name, DBNull.Value);
            }
        }

        var id = (long)(command.ExecuteScalar() ?? 0L);
        if (sample.Ok)
        {
            var rank = 1;
            foreach (var tp in sample.Top)
            {
                using var top = connection.CreateCommand();
                top.Transaction = tx;
                top.CommandText = "INSERT INTO top_procs (sample_id,rank_no,name,pid,commit_mb,cpu_pct,ram_mb,io_bps) VALUES ($id,$rank,$name,$pid,$commit,$cpu,$ram,$io);";
                top.Parameters.AddWithValue("$id", id);
                top.Parameters.AddWithValue("$rank", rank++);
                top.Parameters.AddWithValue("$name", tp.Name);
                top.Parameters.AddWithValue("$pid", tp.Pid);
                top.Parameters.AddWithValue("$commit", tp.CommitMb);
                top.Parameters.AddWithValue("$cpu", tp.CpuPct is { } c ? c : DBNull.Value);
                top.Parameters.AddWithValue("$ram", tp.RamMb is { } r ? r : DBNull.Value);
                top.Parameters.AddWithValue("$io", tp.IoBps is { } io ? io : DBNull.Value);
                top.ExecuteNonQuery();
            }

            foreach (var d in sample.Disks)
            {
                using var disk = connection.CreateCommand();
                disk.Transaction = tx;
                disk.CommandText = "INSERT INTO disks (sample_id,name,total_mb,free_mb,used_pct) VALUES ($id,$name,$total,$free,$used);";
                disk.Parameters.AddWithValue("$id", id);
                disk.Parameters.AddWithValue("$name", d.Name);
                disk.Parameters.AddWithValue("$total", d.TotalMb);
                disk.Parameters.AddWithValue("$free", d.FreeMb);
                disk.Parameters.AddWithValue("$used", d.UsedPct);
                disk.ExecuteNonQuery();
            }

            foreach (var n in sample.Nets)
            {
                using var net = connection.CreateCommand();
                net.Transaction = tx;
                net.CommandText = "INSERT INTO nets (sample_id,name,rx_bps,tx_bps) VALUES ($id,$name,$rx,$tx);";
                net.Parameters.AddWithValue("$id", id);
                net.Parameters.AddWithValue("$name", n.Name);
                net.Parameters.AddWithValue("$rx", n.RxBps);
                net.Parameters.AddWithValue("$tx", n.TxBps);
                net.ExecuteNonQuery();
            }

            foreach (var t in sample.Temps)
            {
                using var temp = connection.CreateCommand();
                temp.Transaction = tx;
                temp.CommandText = "INSERT INTO temps (sample_id,kind,name,temp_c) VALUES ($id,$kind,$name,$c);";
                temp.Parameters.AddWithValue("$id", id);
                temp.Parameters.AddWithValue("$kind", t.Kind);
                temp.Parameters.AddWithValue("$name", t.Name);
                temp.Parameters.AddWithValue("$c", t.TempC);
                temp.ExecuteNonQuery();
            }
        }

        tx.Commit();
    }

    public long Prune(int keepDays)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        var cutoff = DateTimeOffset.UtcNow.AddDays(-keepDays).ToString("O");
        command.CommandText = "DELETE FROM samples WHERE sampled_at < $cutoff;";
        command.Parameters.AddWithValue("$cutoff", cutoff);
        var n = command.ExecuteNonQuery();
        using var runs = connection.CreateCommand();
        runs.CommandText = "DELETE FROM poll_runs WHERE started_at < $cutoff;";
        runs.Parameters.AddWithValue("$cutoff", cutoff);
        runs.ExecuteNonQuery();
        return n;
    }

    public List<HostRow> LatestRows(double warnPct, double critPct, double risePerHour)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            WITH ranked AS (
              SELECT address,label,IFNULL(host,'') AS host,ok,IFNULL(error,'') AS error,
                     commit_pct,commit_mb,limit_mb,pool_paged_mb,pagefile_mb,pagefile_auto,
                     uptime_h,sampled_at,cpu_pct,disk_used_pct,IFNULL(disk_worst,'') AS disk_worst,
                     IFNULL(net_rx_bps,0) AS net_rx_bps,IFNULL(net_tx_bps,0) AS net_tx_bps,
                     IFNULL(ram_mb,0) AS ram_mb,IFNULL(mem_avail_mb,0) AS mem_avail_mb,
                     IFNULL(proc_count,0) AS proc_count,IFNULL(os_name,'') AS os_name,
                     ROW_NUMBER() OVER (PARTITION BY address ORDER BY sampled_at DESC, id DESC) AS rn
              FROM samples
            )
            SELECT address,label,host,ok,error,
                   IFNULL(commit_pct,-1),IFNULL(commit_mb,0),IFNULL(limit_mb,0),
                   IFNULL(pool_paged_mb,0),IFNULL(pagefile_mb,0),pagefile_auto,
                   IFNULL(uptime_h,0),sampled_at,cpu_pct,disk_used_pct,disk_worst,
                   net_rx_bps,net_tx_bps,ram_mb,mem_avail_mb,proc_count,os_name
            FROM ranked WHERE rn=1 ORDER BY commit_pct DESC;
            """;
        var rows = new List<HostRow>();
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                var row = new HostRow
                {
                    Address = reader.GetString(0),
                    Label = reader.GetString(1),
                    Host = reader.GetString(2),
                    Ok = reader.GetInt32(3) == 1,
                    Error = reader.GetString(4),
                    Pct = reader.GetDouble(5),
                    CommitMb = reader.GetInt64(6),
                    LimitMb = reader.GetInt64(7),
                    PoolPagedMb = reader.GetInt64(8),
                    PagefileMb = reader.GetInt64(9),
                    PagefileAuto = reader.IsDBNull(10) ? null : reader.GetInt32(10) == 1,
                    UptimeH = reader.GetDouble(11),
                    At = reader.GetString(12),
                    CpuPct = reader.IsDBNull(13) ? null : reader.GetDouble(13),
                    DiskPct = reader.IsDBNull(14) ? null : reader.GetDouble(14),
                    DiskWorst = reader.GetString(15),
                    NetRxBps = reader.GetInt64(16),
                    NetTxBps = reader.GetInt64(17),
                    RamMb = reader.GetInt64(18),
                    MemAvailMb = reader.GetInt64(19),
                    ProcCount = reader.GetInt64(20),
                    OsName = reader.GetString(21)
                };
                row.RamPct = FleetMath.RamPct(row.RamMb, row.MemAvailMb);
                row.Verdict = FleetMath.VerdictFor(row.Ok, row.Pct, warnPct, critPct);
                rows.Add(row);
            }
        }

        ApplyTemps(connection, rows);
        ApplyTrend(connection, rows, risePerHour);
        return OverlaySnapshots(rows, warnPct, critPct, risePerHour);
    }

    public HostDetail HostDetail(string address)
    {
        var detail = new HostDetail { Address = address, Label = address };
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT id,label,IFNULL(host,''),IFNULL(os_name,''),sampled_at,ok,IFNULL(error,''),
                   commit_mb,limit_mb,pool_paged_mb,pagefile_mb,pagefile_auto,
                   ram_mb,mem_avail_mb,proc_count,threads,handles,net_rx_bps,net_tx_bps,
                   commit_pct,uptime_h,cpu_pct,cpu_queue,disk_used_pct,IFNULL(disk_worst,'')
            FROM samples WHERE address=$addr AND ok=1
            ORDER BY sampled_at DESC, id DESC LIMIT 1;
            """;
        command.Parameters.AddWithValue("$addr", address);
        long sampleId = 0;
        using (var reader = command.ExecuteReader())
        {
            if (!reader.Read())
            {
                using var fail = connection.CreateCommand();
                fail.CommandText = "SELECT IFNULL(error,''),sampled_at FROM samples WHERE address=$addr ORDER BY sampled_at DESC, id DESC LIMIT 1;";
                fail.Parameters.AddWithValue("$addr", address);
                using var fr = fail.ExecuteReader();
                if (fr.Read())
                {
                    detail.Error = fr.GetString(0);
                    detail.At = fr.GetString(1);
                }

                OverlaySnapshotDetail(detail);
                FillSparks(detail, address);
                return detail;
            }

            sampleId = reader.GetInt64(0);
            detail.Label = reader.GetString(1);
            detail.Host = reader.GetString(2);
            detail.OsName = reader.GetString(3);
            detail.At = reader.GetString(4);
            detail.Ok = reader.GetInt32(5) == 1;
            detail.Error = reader.GetString(6);
            detail.CommitMb = reader.IsDBNull(7) ? 0 : reader.GetInt64(7);
            detail.LimitMb = reader.IsDBNull(8) ? 0 : reader.GetInt64(8);
            detail.PoolPagedMb = reader.IsDBNull(9) ? 0 : reader.GetInt64(9);
            detail.PagefileMb = reader.IsDBNull(10) ? 0 : reader.GetInt64(10);
            detail.PagefileAuto = reader.IsDBNull(11) ? null : reader.GetInt32(11) == 1;
            detail.RamMb = reader.IsDBNull(12) ? 0 : reader.GetInt64(12);
            detail.MemAvailMb = reader.IsDBNull(13) ? 0 : reader.GetInt64(13);
            detail.RamPct = FleetMath.RamPct(detail.RamMb, detail.MemAvailMb);
            detail.Procs = reader.IsDBNull(14) ? 0 : reader.GetInt64(14);
            detail.Threads = reader.IsDBNull(15) ? 0 : reader.GetInt64(15);
            detail.Handles = reader.IsDBNull(16) ? 0 : reader.GetInt64(16);
            detail.NetRx = reader.IsDBNull(17) ? 0 : reader.GetInt64(17);
            detail.NetTx = reader.IsDBNull(18) ? 0 : reader.GetInt64(18);
            detail.CommitPct = reader.IsDBNull(19) ? 0 : reader.GetDouble(19);
            detail.UptimeH = reader.IsDBNull(20) ? 0 : reader.GetDouble(20);
            detail.CpuPct = reader.IsDBNull(21) ? null : reader.GetDouble(21);
            detail.CpuQueue = reader.IsDBNull(22) ? null : reader.GetDouble(22);
            detail.DiskPct = reader.IsDBNull(23) ? null : reader.GetDouble(23);
            detail.DiskWorst = reader.GetString(24);
        }

        detail.Disks = DisksFor(connection, sampleId);
        detail.Nets = NetsFor(connection, sampleId);
        detail.Temps = TempsFor(connection, sampleId);
        if (FleetMath.TryHottest(detail.Temps, out var hottest))
        {
            detail.TempC = hottest.TempC;
            detail.TempName = hottest.Name;
            detail.TempKind = hottest.Kind;
        }

        detail.Top = TopFor(connection, sampleId);
        OverlaySnapshotDetail(detail);
        FillSparks(detail, address);
        return detail;
    }

    public Dictionary<string, AlertState> AlertStates()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT address,IFNULL(last_level,''),last_pct,IFNULL(last_sent_at,''),IFNULL(first_bad_at,'') FROM alert_state;";
        var map = new Dictionary<string, AlertState>(StringComparer.OrdinalIgnoreCase);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            map[reader.GetString(0)] = new AlertState
            {
                Level = reader.GetString(1),
                HasPct = !reader.IsDBNull(2),
                Pct = reader.IsDBNull(2) ? 0 : reader.GetDouble(2),
                SentAt = reader.GetString(3),
                FirstBadAt = reader.GetString(4)
            };
        }

        return map;
    }

    public void SaveAlertState(string address, string level, double? pct, string sentAt, string firstBadAt)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            INSERT INTO alert_state (address,last_level,last_pct,last_sent_at,first_bad_at)
            VALUES ($a,$l,$p,$s,$f)
            ON CONFLICT(address) DO UPDATE SET
              last_level=excluded.last_level, last_pct=excluded.last_pct,
              last_sent_at=excluded.last_sent_at, first_bad_at=excluded.first_bad_at;
            """;
        command.Parameters.AddWithValue("$a", address);
        command.Parameters.AddWithValue("$l", level);
        command.Parameters.AddWithValue("$p", pct is { } v ? v : DBNull.Value);
        command.Parameters.AddWithValue("$s", NullIfEmpty(sentAt));
        command.Parameters.AddWithValue("$f", NullIfEmpty(firstBadAt));
        command.ExecuteNonQuery();
    }

    public long CountSamples()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM samples;";
        return (long)(command.ExecuteScalar() ?? 0L);
    }

    public string OldestSample()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT MIN(sampled_at) FROM samples;";
        return command.ExecuteScalar() as string ?? "";
    }

    public void Dispose()
    {
    }

    private void FillSparks(HostDetail detail, string address)
    {
        var hist = History(address, SparklineBuilder.SparkLimit);
        var series = hist;
        var live = LiveTail(address, detail.At);
        if (live.Count > 0)
        {
            series = [.. hist, .. live];
            detail.Live = true;
            detail.LiveN = live.Count;
        }

        if (series.Count == 0)
        {
            return;
        }

        detail.Samples = hist.Count;
        detail.Since = hist.Count > 0 ? hist[0].At : series[0].At;
        detail.CommitSpark = SparklineBuilder.BuildCommit(series);
        detail.CpuSpark = SparklineBuilder.BuildPct(series, p => p.CpuPct);
        detail.NetSpark = SparklineBuilder.BuildRate(series, p => p.NetBps);
        detail.DiskSpark = SparklineBuilder.BuildPct(series, p => p.DiskPct);
        detail.RamSpark = SparklineBuilder.BuildPct(series, p => p.RamPct);
        detail.TempSpark = SparklineBuilder.BuildTemp(series, p => p.TempC);
    }

    private List<HistoryPoint> History(string address, int limit)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT s.sampled_at, IFNULL(s.commit_pct,0), s.cpu_pct, s.disk_used_pct,
                   IFNULL(s.net_rx_bps,0)+IFNULL(s.net_tx_bps,0), s.ram_mb, s.mem_avail_mb,
                   (SELECT MAX(t.temp_c) FROM temps t WHERE t.sample_id = s.id)
            FROM (
              SELECT * FROM samples
              WHERE address=$addr AND ok=1
              ORDER BY sampled_at DESC, id DESC
              LIMIT $limit
            ) s
            ORDER BY s.sampled_at ASC;
            """;
        command.Parameters.AddWithValue("$addr", address);
        command.Parameters.AddWithValue("$limit", limit);
        var list = new List<HistoryPoint>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var p = new HistoryPoint
            {
                At = reader.GetString(0),
                CommitPct = reader.GetDouble(1),
                CpuPct = reader.IsDBNull(2) ? null : reader.GetDouble(2),
                DiskPct = reader.IsDBNull(3) ? null : reader.GetDouble(3),
                NetBps = reader.GetInt64(4),
                RamPct = FleetMath.RamPct(reader.IsDBNull(5) ? 0 : reader.GetInt64(5), reader.IsDBNull(6) ? 0 : reader.GetInt64(6)),
                TempC = reader.IsDBNull(7) ? null : reader.GetDouble(7)
            };
            if (DateTimeOffset.TryParse(p.At, out var t))
            {
                p.T = t;
            }

            list.Add(p);
        }

        return list;
    }

    private List<HistoryPoint> LiveTail(string address, string after)
    {
        lock (_snapLock)
        {
            if (!_live.TryGetValue(address, out var ring))
            {
                return [];
            }

            return ring.Where(p => string.IsNullOrEmpty(after) || FleetMath.SampledAfter(p.At, after)).ToList();
        }
    }

    private FleetSample? Snapshot(string address)
    {
        lock (_snapLock)
        {
            return _snap.TryGetValue(address, out var s) ? s : null;
        }
    }

    private Dictionary<string, FleetSample> Snapshots()
    {
        lock (_snapLock)
        {
            return new Dictionary<string, FleetSample>(_snap, StringComparer.OrdinalIgnoreCase);
        }
    }

    private List<HostRow> OverlaySnapshots(List<HostRow> rows, double warnPct, double critPct, double risePerHour)
    {
        var snap = Snapshots();
        if (snap.Count == 0)
        {
            return rows;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            seen.Add(row.Address);
            if (!snap.TryGetValue(row.Address, out var sample) || !FleetMath.SampledAfter(sample.SampledAt, row.At))
            {
                continue;
            }

            var hasPrev = row.HasPrev;
            var prevPct = row.PrevPct;
            var prevAt = row.PrevAt;
            FleetMath.ApplySample(row, sample);
            row.Verdict = FleetMath.VerdictFor(row.Ok, row.Pct, warnPct, critPct);
            row.HasPrev = hasPrev;
            row.PrevPct = prevPct;
            row.PrevAt = prevAt;
            row.DeltaPct = 0;
            row.HasRate = false;
            row.Rising = false;
            if (hasPrev && row.Ok)
            {
                ApplyRate(row, risePerHour);
            }
        }

        foreach (var (addr, sample) in snap)
        {
            if (seen.Contains(addr))
            {
                continue;
            }

            var row = new HostRow { Address = addr };
            FleetMath.ApplySample(row, sample);
            row.Verdict = FleetMath.VerdictFor(row.Ok, row.Pct, warnPct, critPct);
            rows.Add(row);
        }

        rows.Sort((a, b) => b.Pct.CompareTo(a.Pct));
        return rows;
    }

    private void OverlaySnapshotDetail(HostDetail detail)
    {
        var sample = Snapshot(detail.Address);
        if (sample is null || !FleetMath.SampledAfter(sample.SampledAt, detail.At))
        {
            return;
        }

        if (!sample.Ok)
        {
            detail.Ok = false;
            detail.Error = sample.Error;
            detail.At = sample.SampledAt;
            return;
        }

        detail.Ok = true;
        detail.Error = "";
        detail.At = sample.SampledAt;
        detail.Label = sample.Label;
        detail.Host = sample.Host;
        detail.OsName = sample.OsName;
        detail.CommitMb = sample.CommitMb;
        detail.LimitMb = sample.LimitMb;
        detail.PoolPagedMb = sample.PoolPagedMb;
        detail.PagefileMb = sample.PagefileMb;
        detail.CommitPct = sample.CommitPct;
        detail.PagefileAuto = sample.PagefileAuto;
        detail.RamMb = sample.RamMb;
        detail.MemAvailMb = sample.MemAvailMb;
        detail.RamPct = FleetMath.RamPct(sample.RamMb, sample.MemAvailMb);
        detail.Procs = sample.ProcCount;
        detail.Threads = sample.Threads;
        detail.Handles = sample.Handles;
        detail.UptimeH = sample.UptimeH;
        detail.CpuPct = sample.CpuPct;
        detail.CpuQueue = sample.CpuQueue;
        detail.DiskWorst = sample.DiskWorst;
        detail.NetRx = sample.NetRxBps;
        detail.NetTx = sample.NetTxBps;
        if (sample.Disks.Count > 0)
        {
            detail.DiskPct = sample.DiskUsedPct;
            detail.Disks = sample.Disks;
        }

        if (sample.Nets.Count > 0)
        {
            detail.Nets = sample.Nets;
        }

        detail.Temps = [.. sample.Temps];
        detail.TempC = null;
        detail.TempName = "";
        detail.TempKind = "";
        if (FleetMath.TryHottest(detail.Temps, out var t))
        {
            detail.TempC = t.TempC;
            detail.TempName = t.Name;
            detail.TempKind = t.Kind;
        }

        if (sample.Top.Count > 0)
        {
            detail.Top = sample.Top;
        }
    }

    private static void ApplyTemps(SqliteConnection connection, List<HostRow> rows)
    {
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            WITH latest AS (
              SELECT id, address,
                     ROW_NUMBER() OVER (PARTITION BY address ORDER BY sampled_at DESC, id DESC) AS rn
              FROM samples WHERE ok=1
            ),
            ranked AS (
              SELECT l.address AS address, t.name AS name, t.kind AS kind, t.temp_c AS temp_c,
                     ROW_NUMBER() OVER (PARTITION BY l.address ORDER BY t.temp_c DESC) AS rn
              FROM latest l JOIN temps t ON t.sample_id=l.id
              WHERE l.rn=1
            )
            SELECT address,name,kind,temp_c FROM ranked WHERE rn=1;
            """;
        var map = new Dictionary<string, (double C, string Name, string Kind)>(StringComparer.OrdinalIgnoreCase);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            map[reader.GetString(0)] = (reader.GetDouble(3), reader.GetString(1), reader.GetString(2));
        }

        foreach (var row in rows)
        {
            if (!row.Ok)
            {
                continue;
            }

            if (map.TryGetValue(row.Address, out var tv))
            {
                row.TempC = tv.C;
                row.TempName = tv.Name;
                row.TempKind = tv.Kind;
            }
        }
    }

    private static void ApplyTrend(SqliteConnection connection, List<HostRow> rows, double risePerHour)
    {
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            WITH ranked AS (
              SELECT address,commit_pct,sampled_at,
                     ROW_NUMBER() OVER (PARTITION BY address ORDER BY sampled_at DESC, id DESC) AS rn
              FROM samples WHERE ok=1 AND commit_pct IS NOT NULL
            )
            SELECT address,commit_pct,sampled_at FROM ranked WHERE rn=2;
            """;
        var prev = new Dictionary<string, (double Pct, string At)>(StringComparer.OrdinalIgnoreCase);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            prev[reader.GetString(0)] = (reader.GetDouble(1), reader.GetString(2));
        }

        foreach (var row in rows)
        {
            if (!row.Ok || !prev.TryGetValue(row.Address, out var p))
            {
                continue;
            }

            row.HasPrev = true;
            row.PrevPct = p.Pct;
            row.PrevAt = p.At;
            ApplyRate(row, risePerHour);
        }
    }

    private static void ApplyRate(HostRow row, double risePerHour)
    {
        row.DeltaPct = row.Pct - row.PrevPct;
        if (!DateTimeOffset.TryParse(row.At, out var cur) || !DateTimeOffset.TryParse(row.PrevAt, out var before))
        {
            return;
        }

        var hours = (cur - before).TotalHours;
        if (hours <= 0.01)
        {
            return;
        }

        row.HasRate = true;
        row.RatePerHour = row.DeltaPct / hours;
        row.Rising = row.RatePerHour >= risePerHour;
    }

    private static List<DiskStat> DisksFor(SqliteConnection connection, long sampleId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT IFNULL(name,''),IFNULL(total_mb,0),IFNULL(free_mb,0),IFNULL(used_pct,0) FROM disks WHERE sample_id=$id ORDER BY name;";
        command.Parameters.AddWithValue("$id", sampleId);
        var list = new List<DiskStat>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new DiskStat { Name = reader.GetString(0), TotalMb = reader.GetInt64(1), FreeMb = reader.GetInt64(2), UsedPct = reader.GetDouble(3) });
        }

        return list;
    }

    private static List<NetStat> NetsFor(SqliteConnection connection, long sampleId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT IFNULL(name,''),IFNULL(rx_bps,0),IFNULL(tx_bps,0) FROM nets WHERE sample_id=$id ORDER BY (IFNULL(rx_bps,0)+IFNULL(tx_bps,0)) DESC;";
        command.Parameters.AddWithValue("$id", sampleId);
        var list = new List<NetStat>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new NetStat { Name = reader.GetString(0), RxBps = reader.GetInt64(1), TxBps = reader.GetInt64(2) });
        }

        return list;
    }

    private static List<TempStat> TempsFor(SqliteConnection connection, long sampleId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT IFNULL(kind,''),IFNULL(name,''),IFNULL(temp_c,0) FROM temps WHERE sample_id=$id ORDER BY CASE kind WHEN 'cpu' THEN 0 WHEN 'gpu' THEN 1 ELSE 2 END, name;";
        command.Parameters.AddWithValue("$id", sampleId);
        var list = new List<TempStat>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new TempStat { Kind = reader.GetString(0), Name = reader.GetString(1), TempC = reader.GetDouble(2) });
        }

        return list;
    }

    private static List<TopProc> TopFor(SqliteConnection connection, long sampleId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT IFNULL(name,''),IFNULL(pid,0),IFNULL(commit_mb,0),cpu_pct,ram_mb,io_bps FROM top_procs WHERE sample_id=$id ORDER BY rank_no;";
        command.Parameters.AddWithValue("$id", sampleId);
        var list = new List<TopProc>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new TopProc
            {
                Name = reader.GetString(0),
                Pid = reader.GetInt64(1),
                CommitMb = reader.GetInt64(2),
                CpuPct = reader.IsDBNull(3) ? null : reader.GetDouble(3),
                RamMb = reader.IsDBNull(4) ? null : reader.GetInt64(4),
                IoBps = reader.IsDBNull(5) ? null : reader.GetInt64(5)
            });
        }

        return list;
    }

    private static HistoryPoint HistoryPointOf(FleetSample sample)
    {
        var p = new HistoryPoint
        {
            At = sample.SampledAt,
            CommitPct = sample.CommitPct,
            NetBps = sample.NetRxBps + sample.NetTxBps,
            CpuPct = sample.CpuPct,
            RamPct = FleetMath.RamPct(sample.RamMb, sample.MemAvailMb)
        };
        if (DateTimeOffset.TryParse(sample.SampledAt, out var t))
        {
            p.T = t;
        }

        if (sample.Disks.Count > 0)
        {
            p.DiskPct = sample.DiskUsedPct;
        }

        if (FleetMath.TryHottest(sample.Temps, out var temp))
        {
            p.TempC = temp.TempC;
        }

        return p;
    }

    private void Migrate()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            PRAGMA journal_mode=WAL;
            PRAGMA busy_timeout=5000;
            PRAGMA foreign_keys=ON;
            CREATE TABLE IF NOT EXISTS samples (
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              sampled_at TEXT NOT NULL,
              address TEXT NOT NULL,
              label TEXT NOT NULL,
              host TEXT,
              ok INTEGER NOT NULL,
              error TEXT,
              commit_mb INTEGER,
              limit_mb INTEGER,
              commit_pct REAL,
              pool_paged_mb INTEGER,
              ram_mb INTEGER,
              pagefile_mb INTEGER,
              pagefile_auto INTEGER,
              proc_count INTEGER,
              uptime_h REAL,
              cpu_pct REAL,
              cpu_queue REAL,
              mem_avail_mb INTEGER,
              handles INTEGER,
              threads INTEGER,
              disk_used_pct REAL,
              disk_worst TEXT,
              net_rx_bps INTEGER,
              net_tx_bps INTEGER,
              os_name TEXT
            );
            CREATE INDEX IF NOT EXISTS ix_samples_time ON samples(sampled_at);
            CREATE INDEX IF NOT EXISTS ix_samples_addr ON samples(address, sampled_at);
            CREATE TABLE IF NOT EXISTS disks (
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              sample_id INTEGER NOT NULL REFERENCES samples(id) ON DELETE CASCADE,
              name TEXT, total_mb INTEGER, free_mb INTEGER, used_pct REAL
            );
            CREATE TABLE IF NOT EXISTS nets (
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              sample_id INTEGER NOT NULL REFERENCES samples(id) ON DELETE CASCADE,
              name TEXT, rx_bps INTEGER, tx_bps INTEGER
            );
            CREATE TABLE IF NOT EXISTS temps (
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              sample_id INTEGER NOT NULL REFERENCES samples(id) ON DELETE CASCADE,
              kind TEXT, name TEXT, temp_c REAL
            );
            CREATE TABLE IF NOT EXISTS top_procs (
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              sample_id INTEGER NOT NULL REFERENCES samples(id) ON DELETE CASCADE,
              rank_no INTEGER NOT NULL,
              name TEXT, pid INTEGER, commit_mb INTEGER, cpu_pct REAL, ram_mb INTEGER, io_bps INTEGER
            );
            CREATE TABLE IF NOT EXISTS alert_state (
              address TEXT PRIMARY KEY,
              last_level TEXT, last_pct REAL, last_sent_at TEXT, first_bad_at TEXT
            );
            CREATE TABLE IF NOT EXISTS poll_runs (
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              started_at TEXT NOT NULL,
              ended_at TEXT, hosts INTEGER, ok_count INTEGER, worst TEXT, note TEXT
            );
            """;
        command.ExecuteNonQuery();
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA busy_timeout=5000; PRAGMA foreign_keys=ON;";
        pragma.ExecuteNonQuery();
        return connection;
    }

    private static object NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? DBNull.Value : value;
}
