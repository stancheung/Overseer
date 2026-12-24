namespace Overseer.Monitor;

public sealed class ProbePayload
{
    public bool Ok { get; set; }
    public string Host { get; set; } = "";
    public string? Error { get; set; }
    public long CommitMb { get; set; }
    public long LimitMb { get; set; }
    public double CommitPct { get; set; }
    public long PoolPagedMb { get; set; }
    public long PagefileMb { get; set; }
    public bool? PagefileAuto { get; set; }
    public long ProcCount { get; set; }
    public double UptimeH { get; set; }
    public double? CpuPct { get; set; }
    public double? CpuQueue { get; set; }
    public long CpuCores { get; set; }
    public string CpuName { get; set; } = "";
    public long RamMb { get; set; }
    public long MemAvailMb { get; set; }
    public long Handles { get; set; }
    public long Threads { get; set; }
    public string OsName { get; set; } = "";
    public string Lhm { get; set; } = "";
    public List<DiskStat> Disks { get; set; } = [];
    public List<NetStat> Nets { get; set; } = [];
    public List<TempStat> Temps { get; set; } = [];
    public List<TopProc> Top { get; set; } = [];
}

public sealed class DiskStat
{
    public string Name { get; set; } = "";
    public long TotalMb { get; set; }
    public long FreeMb { get; set; }
    public double UsedPct { get; set; }
}

public sealed class NetStat
{
    public string Name { get; set; } = "";
    public long RxBps { get; set; }
    public long TxBps { get; set; }
}

public sealed class TempStat
{
    public string Kind { get; set; } = "";
    public string Name { get; set; } = "";
    public double TempC { get; set; }

    public string KindLabel => Kind switch
    {
        "cpu" => "CPU",
        "gpu" => "GPU",
        "disk" => "Disk",
        "board" => "Board",
        _ => Kind
    };
}

public sealed class TopProc
{
    public string Name { get; set; } = "";
    public long Pid { get; set; }
    public long CommitMb { get; set; }
    public double? CpuPct { get; set; }
    public long? RamMb { get; set; }
    public long? IoBps { get; set; }
}

public sealed class FleetSample
{
    public string SampledAt { get; set; } = "";
    public string Address { get; set; } = "";
    public string Label { get; set; } = "";
    public string Host { get; set; } = "";
    public bool Ok { get; set; }
    public string Error { get; set; } = "";
    public long CommitMb { get; set; }
    public long LimitMb { get; set; }
    public double CommitPct { get; set; }
    public long PoolPagedMb { get; set; }
    public long PagefileMb { get; set; }
    public bool? PagefileAuto { get; set; }
    public long ProcCount { get; set; }
    public double UptimeH { get; set; }
    public double? CpuPct { get; set; }
    public double? CpuQueue { get; set; }
    public long CpuCores { get; set; }
    public long RamMb { get; set; }
    public long MemAvailMb { get; set; }
    public long Handles { get; set; }
    public long Threads { get; set; }
    public double DiskUsedPct { get; set; }
    public string DiskWorst { get; set; } = "";
    public long NetRxBps { get; set; }
    public long NetTxBps { get; set; }
    public string OsName { get; set; } = "";
    public List<DiskStat> Disks { get; set; } = [];
    public List<NetStat> Nets { get; set; } = [];
    public List<TempStat> Temps { get; set; } = [];
    public List<TopProc> Top { get; set; } = [];
}

public sealed class HostRow
{
    public string Address { get; set; } = "";
    public string Label { get; set; } = "";
    public string Host { get; set; } = "";
    public bool Ok { get; set; }
    public string Error { get; set; } = "";
    public double Pct { get; set; }
    public long CommitMb { get; set; }
    public long LimitMb { get; set; }
    public long PoolPagedMb { get; set; }
    public long PagefileMb { get; set; }
    public bool? PagefileAuto { get; set; }
    public double UptimeH { get; set; }
    public string At { get; set; } = "";
    public string Verdict { get; set; } = "";
    public double PrevPct { get; set; }
    public string PrevAt { get; set; } = "";
    public bool HasPrev { get; set; }
    public double DeltaPct { get; set; }
    public double RatePerHour { get; set; }
    public bool HasRate { get; set; }
    public bool Rising { get; set; }
    public double? CpuPct { get; set; }
    public double? DiskPct { get; set; }
    public string DiskWorst { get; set; } = "";
    public double? TempC { get; set; }
    public string TempName { get; set; } = "";
    public string TempKind { get; set; } = "";
    public long NetRxBps { get; set; }
    public long NetTxBps { get; set; }
    public long RamMb { get; set; }
    public long MemAvailMb { get; set; }
    public double? RamPct { get; set; }
    public long ProcCount { get; set; }
    public string OsName { get; set; } = "";

    public long RamUsedMb
    {
        get
        {
            var used = RamMb - MemAvailMb;
            return used < 0 ? 0 : used;
        }
    }
}

public sealed class HostDetail
{
    public string Address { get; set; } = "";
    public string Label { get; set; } = "";
    public string Host { get; set; } = "";
    public string OsName { get; set; } = "";
    public string At { get; set; } = "";
    public bool Ok { get; set; }
    public string Error { get; set; } = "";
    public long CommitMb { get; set; }
    public long LimitMb { get; set; }
    public long PoolPagedMb { get; set; }
    public long PagefileMb { get; set; }
    public double CommitPct { get; set; }
    public bool? PagefileAuto { get; set; }
    public long RamMb { get; set; }
    public long MemAvailMb { get; set; }
    public double? RamPct { get; set; }
    public long Procs { get; set; }
    public long Threads { get; set; }
    public long Handles { get; set; }
    public double UptimeH { get; set; }
    public double? CpuPct { get; set; }
    public double? CpuQueue { get; set; }
    public double? DiskPct { get; set; }
    public string DiskWorst { get; set; } = "";
    public double? TempC { get; set; }
    public string TempName { get; set; } = "";
    public string TempKind { get; set; } = "";
    public long NetRx { get; set; }
    public long NetTx { get; set; }
    public List<DiskStat> Disks { get; set; } = [];
    public List<NetStat> Nets { get; set; } = [];
    public List<TempStat> Temps { get; set; } = [];
    public List<TopProc> Top { get; set; } = [];
    public int Samples { get; set; }
    public string Since { get; set; } = "";
    public bool Live { get; set; }
    public int LiveN { get; set; }
    public Sparkline CommitSpark { get; set; } = new();
    public Sparkline CpuSpark { get; set; } = new();
    public Sparkline NetSpark { get; set; } = new();
    public Sparkline DiskSpark { get; set; } = new();
    public Sparkline RamSpark { get; set; } = new();
    public Sparkline TempSpark { get; set; } = new();

    public long RamUsedMb
    {
        get
        {
            var used = RamMb - MemAvailMb;
            return used < 0 ? 0 : used;
        }
    }
}

public sealed class HistoryPoint
{
    public string At { get; set; } = "";
    public DateTimeOffset T { get; set; }
    public double CommitPct { get; set; }
    public double? CpuPct { get; set; }
    public double? DiskPct { get; set; }
    public double? TempC { get; set; }
    public long NetBps { get; set; }
    public double? RamPct { get; set; }
}

public sealed class SparkPoint
{
    public DateTimeOffset T { get; set; }
    public double V { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
}

public sealed class Sparkline
{
    public List<SparkPoint> Points { get; set; } = [];
    public List<bool> Holes { get; set; } = [];
    public double Min { get; set; }
    public double Max { get; set; }
    public double Avg { get; set; }
    public double Last { get; set; }
    public int N { get; set; }
    public bool Gap { get; set; }
    public bool Has => N >= 2;
}

public sealed class FleetTotals
{
    public int HostsOk { get; set; }
    public int HostsWithCpu { get; set; }
    public int HostsWithRam { get; set; }
    public int HostsWithTemp { get; set; }
    public double CpuAvg { get; set; }
    public double CpuMax { get; set; }
    public string CpuMaxLabel { get; set; } = "";
    public double MemCommitPctAvg { get; set; }
    public double RamAvg { get; set; }
    public double RamMax { get; set; }
    public string RamMaxLabel { get; set; } = "";
    public double DiskMaxPct { get; set; }
    public string DiskMaxLabel { get; set; } = "";
    public double TempMax { get; set; }
    public string TempMaxLabel { get; set; } = "";
    public string TempMaxSensor { get; set; } = "";
    public long NetRx { get; set; }
    public long NetTx { get; set; }
    public int Rising { get; set; }
}

public sealed class RunSummary
{
    public DateTimeOffset StartedAt { get; set; }
    public TimeSpan Duration { get; set; }
    public int Hosts { get; set; }
    public int Ok { get; set; }
    public int Unreachable { get; set; }
    public string Worst { get; set; } = "OK";
    public long Pruned { get; set; }
    public bool Stored { get; set; }
}

public sealed class AlertState
{
    public string Level { get; set; } = "";
    public double Pct { get; set; }
    public bool HasPct { get; set; }
    public string SentAt { get; set; } = "";
    public string FirstBadAt { get; set; } = "";
}

public sealed class AlertEvent
{
    public string Address { get; set; } = "";
    public string Label { get; set; } = "";
    public string Level { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Was { get; set; } = "";
    public double Pct { get; set; }
    public long CommitMb { get; set; }
    public long LimitMb { get; set; }
    public long PoolMb { get; set; }
    public bool AutoPf { get; set; }
    public string Error { get; set; } = "";
    public string Since { get; set; } = "";
    public string At { get; set; } = "";
}

public sealed class LogLine
{
    public ulong Seq { get; set; }
    public DateTimeOffset At { get; set; }
    public string Level { get; set; } = "INFO";
    public string Kind { get; set; } = "app";
    public string Text { get; set; } = "";
}

internal static class FleetMath
{
    public static string VerdictFor(bool ok, double pct, double warnPct, double critPct)
    {
        if (!ok)
        {
            return "UNREACHABLE";
        }

        if (pct >= critPct)
        {
            return "CRITICAL";
        }

        if (pct >= warnPct)
        {
            return "WATCH";
        }

        return "OK";
    }

    public static double? RamPct(long totalMb, long availMb)
    {
        if (totalMb <= 0)
        {
            return null;
        }

        var used = totalMb - availMb;
        if (used < 0)
        {
            used = 0;
        }

        if (used > totalMb)
        {
            used = totalMb;
        }

        return 100.0 * used / totalMb;
    }

    public static bool TryHottest(IReadOnlyList<TempStat> temps, out TempStat best)
    {
        best = new TempStat();
        var ok = false;
        foreach (var t in temps)
        {
            if (!ok || t.TempC > best.TempC)
            {
                best = t;
                ok = true;
            }
        }

        return ok;
    }

    public static bool SampledAfter(string a, string b)
    {
        if (string.IsNullOrEmpty(a))
        {
            return false;
        }

        if (DateTimeOffset.TryParse(a, out var ta) && DateTimeOffset.TryParse(b, out var tb))
        {
            return ta > tb;
        }

        return string.CompareOrdinal(a, b) > 0;
    }

    public static void ApplySample(HostRow row, FleetSample sample)
    {
        row.Label = sample.Label;
        row.Host = sample.Host;
        row.OsName = sample.OsName;
        row.Ok = sample.Ok;
        row.Error = sample.Error;
        row.Pct = sample.Ok ? sample.CommitPct : -1;
        row.CommitMb = sample.CommitMb;
        row.LimitMb = sample.LimitMb;
        row.PoolPagedMb = sample.PoolPagedMb;
        row.PagefileMb = sample.PagefileMb;
        row.PagefileAuto = sample.PagefileAuto;
        row.UptimeH = sample.UptimeH;
        row.At = sample.SampledAt;
        row.CpuPct = sample.CpuPct;
        row.DiskWorst = sample.DiskWorst;
        row.DiskPct = sample.Disks.Count > 0 ? sample.DiskUsedPct : null;
        row.NetRxBps = sample.NetRxBps;
        row.NetTxBps = sample.NetTxBps;
        row.RamMb = sample.RamMb;
        row.MemAvailMb = sample.MemAvailMb;
        row.RamPct = RamPct(sample.RamMb, sample.MemAvailMb);
        row.TempC = null;
        row.TempName = "";
        row.TempKind = "";
        if (TryHottest(sample.Temps, out var t))
        {
            row.TempC = t.TempC;
            row.TempName = t.Name;
            row.TempKind = t.Kind;
        }

        row.ProcCount = sample.ProcCount;
    }
}
