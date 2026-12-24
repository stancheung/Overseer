namespace Overseer.Monitor;

internal static class FleetFormat
{
    public const string Dash = "—";

    public static string Pct(double? value) => value is { } v ? $"{v:0}%" : Dash;

    public static string Pct1(double value) => $"{value:0.0}%";

    public static string Temp(double? value) => value is { } v ? $"{v:0}°C" : Dash;

    public static string Gb(long mb) => mb >= 1024 ? $"{mb / 1024.0:0.0}G" : $"{mb}M";

    public static string Bytes(long mb)
    {
        var f = (double)mb;
        if (f < 1024)
        {
            return $"{mb} M";
        }

        if (f < 1024 * 1024)
        {
            return $"{f / 1024:0.0} G";
        }

        return $"{f / (1024 * 1024):0.00} T";
    }

    public static string Bps(long v)
    {
        var f = (double)v;
        if (f < 1024)
        {
            return $"{v} B/s";
        }

        if (f < 1024 * 1024)
        {
            return $"{f / 1024:0} K/s";
        }

        if (f < 1024L * 1024 * 1024)
        {
            return $"{f / (1024 * 1024):0.0} M/s";
        }

        return $"{f / (1024.0 * 1024 * 1024):0.00} G/s";
    }

    public static string Interval(int sec)
    {
        if (sec <= 0)
        {
            return "off";
        }

        if (sec < 60)
        {
            return $"{sec}s";
        }

        if (sec % 3600 == 0)
        {
            return $"{sec / 3600}h";
        }

        if (sec < 3600)
        {
            return sec % 60 == 0 ? $"{sec / 60}m" : $"{sec / 60}m{sec % 60:00}s";
        }

        return $"{sec / 3600}h{(sec % 3600) / 60:00}m";
    }

    public static string Rate(double perHour) => $"{perHour:+0.0;-0.0;0}%/h";

    public static string Stamp(string at)
    {
        if (!DateTimeOffset.TryParse(at, out var t))
        {
            return string.IsNullOrEmpty(at) ? Dash : at;
        }

        return t.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
    }

    public static string Ago(string at)
    {
        if (!DateTimeOffset.TryParse(at, out var t))
        {
            return Dash;
        }

        var span = DateTimeOffset.UtcNow - t.ToUniversalTime();
        if (span.TotalSeconds < 60)
        {
            return $"{Math.Max(0, (int)span.TotalSeconds)}s ago";
        }

        if (span.TotalMinutes < 60)
        {
            return $"{(int)span.TotalMinutes}m ago";
        }

        if (span.TotalHours < 48)
        {
            return $"{(int)span.TotalHours}h ago";
        }

        return $"{(int)span.TotalDays}d ago";
    }

    public static string Uptime(double hours)
    {
        if (hours <= 0)
        {
            return Dash;
        }

        if (hours < 48)
        {
            return $"{hours:0.0}h";
        }

        return $"{hours / 24:0.0}d";
    }

    public static FleetTotals Totals(IEnumerable<HostRow> rows)
    {
        var t = new FleetTotals();
        double cpuSum = 0, commitSum = 0, ramSum = 0;
        foreach (var r in rows)
        {
            if (!r.Ok)
            {
                continue;
            }

            t.HostsOk++;
            commitSum += r.Pct;
            if (r.RamPct is { } ram)
            {
                ramSum += ram;
                t.HostsWithRam++;
                if (ram >= t.RamMax)
                {
                    t.RamMax = ram;
                    t.RamMaxLabel = r.Label;
                }
            }

            if (r.CpuPct is { } cpu)
            {
                cpuSum += cpu;
                t.HostsWithCpu++;
                if (cpu >= t.CpuMax)
                {
                    t.CpuMax = cpu;
                    t.CpuMaxLabel = r.Label;
                }
            }

            if (r.DiskPct is { } disk && disk >= t.DiskMaxPct)
            {
                t.DiskMaxPct = disk;
                t.DiskMaxLabel = r.Label;
            }

            if (r.TempC is { } temp)
            {
                t.HostsWithTemp++;
                if (temp >= t.TempMax)
                {
                    t.TempMax = temp;
                    t.TempMaxLabel = r.Label;
                    t.TempMaxSensor = r.TempName;
                }
            }

            t.NetRx += r.NetRxBps;
            t.NetTx += r.NetTxBps;
            if (r.Rising)
            {
                t.Rising++;
            }
        }

        if (t.HostsOk > 0)
        {
            t.MemCommitPctAvg = commitSum / t.HostsOk;
        }

        if (t.HostsWithCpu > 0)
        {
            t.CpuAvg = cpuSum / t.HostsWithCpu;
        }

        if (t.HostsWithRam > 0)
        {
            t.RamAvg = ramSum / t.HostsWithRam;
        }

        return t;
    }
}
