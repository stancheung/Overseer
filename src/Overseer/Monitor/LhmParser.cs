using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Overseer.Monitor;

/// <summary>
/// Libre Hardware Monitor <c>data.json</c> mapping. Sensor names, NIC filters and
/// temperature selection stay in lockstep with fleet-mem's <c>lhm.go</c> and the
/// embedded probe. A missing sensor is unmeasured, never zero.
/// </summary>
internal static class LhmParser
{
    public const int Port = 8085;
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);

    private static readonly Regex NicDrop = new(
        "npcap|qos packet|wfp |filter driver|lightweight filter|virtual switch extension|kernel debugger|isatap|teredo|loopback|pseudo|native wifi filter|virtual wifi filter",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static string Url(string host, bool local)
    {
        var target = local || string.IsNullOrWhiteSpace(host) ? "127.0.0.1" : host;
        return $"http://{target}:{Port}/data.json";
    }

    public static LhmReading Parse(byte[] body)
    {
        using var doc = JsonDocument.Parse(body);
        var rows = Walk(doc.RootElement);
        var reading = new LhmReading();

        string? used = null, avail = null, load = null, ramUsed = null, ramAvail = null, cpuHw = null;
        foreach (var s in rows)
        {
            if (s.Hw == "Virtual Memory" && s.Group == "Data" && s.Name == "Memory Used")
            {
                used = s.Value;
            }

            if (s.Hw == "Virtual Memory" && s.Group == "Data" && s.Name == "Memory Available")
            {
                avail = s.Value;
            }

            if (s.Hw == "Virtual Memory" && s.Group == "Load" && s.Name == "Memory")
            {
                load = s.Value;
            }

            if (s.Hw == "Total Memory" && s.Group == "Data" && s.Name == "Memory Used")
            {
                ramUsed = s.Value;
            }

            if (s.Hw == "Total Memory" && s.Group == "Data" && s.Name == "Memory Available")
            {
                ramAvail = s.Value;
            }

            if (s.Group == "Load" && s.Name == "CPU Total" && !reading.Cpu)
            {
                if (TryPct(s.Value, out var pct))
                {
                    reading.Cpu = true;
                    reading.CpuPct = pct;
                    reading.CpuName = s.Hw.Trim();
                    cpuHw = reading.CpuName;
                }
            }
        }

        if (TryMb(used, out var commitUsed) && TryMb(avail, out var commitAvail))
        {
            reading.Commit = true;
            reading.CommitMb = commitUsed;
            reading.LimitMb = commitUsed + commitAvail;
            if (TryPct(load, out var commitPct))
            {
                reading.CommitPct = commitPct;
            }
            else if (reading.LimitMb > 0)
            {
                reading.CommitPct = Math.Round(10000.0 * commitUsed / reading.LimitMb) / 100.0;
            }
        }

        if (TryMb(ramUsed, out var ru) && TryMb(ramAvail, out var ra))
        {
            reading.Ram = true;
            reading.RamMb = ru + ra;
            reading.MemAvailMb = ra;
        }

        var parts = new Dictionary<string, (string? Used, string? Free)>(StringComparer.Ordinal);
        foreach (var s in rows)
        {
            if (s.Group == "Load" && s.Name == "Used Space")
            {
                parts.TryGetValue(s.Hw, out var part);
                parts[s.Hw] = (s.Value, part.Free);
            }

            if (s.Group == "Data" && s.Name == "Free Space")
            {
                parts.TryGetValue(s.Hw, out var part);
                parts[s.Hw] = (part.Used, s.Value);
            }
        }

        var disks = new List<DiskStat>();
        foreach (var (name, part) in parts)
        {
            if (!TryPct(part.Used, out var pct) || !TryMb(part.Free, out var free))
            {
                continue;
            }

            var total = free;
            if (pct < 99.95)
            {
                total = (long)Math.Round(free / (1 - pct / 100.0));
            }

            disks.Add(new DiskStat { Name = name, TotalMb = total, FreeMb = free, UsedPct = pct });
        }

        if (disks.Count > 0)
        {
            disks.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
            reading.Disk = true;
            reading.Disks = disks;
        }

        var diskHw = new HashSet<string>(parts.Keys, StringComparer.Ordinal);
        var temps = PickTemps(rows, cpuHw, diskHw);
        if (temps.Count > 0)
        {
            reading.Temp = true;
            reading.Temps = temps;
        }

        var nics = new Dictionary<string, NicPart>(StringComparer.Ordinal);
        foreach (var s in rows)
        {
            if (s.Group != "Throughput" || NicDrop.IsMatch(s.Hw))
            {
                continue;
            }

            if (s.Name is not ("Download Speed" or "Upload Speed"))
            {
                continue;
            }

            if (!nics.TryGetValue(s.Hw, out var nic))
            {
                nic = new NicPart { Name = s.Hw };
                nics[s.Hw] = nic;
            }

            if (!TryBps(s.Value, out var bps))
            {
                continue;
            }

            if (s.Name == "Download Speed")
            {
                nic.Rx = bps;
            }
            else
            {
                nic.Tx = bps;
            }
        }

        var nets = nics.Values
            .Where(n => n.Rx is not null && n.Tx is not null)
            .Select(n => new NetStat { Name = n.Name, RxBps = n.Rx!.Value, TxBps = n.Tx!.Value })
            .OrderByDescending(n => n.RxBps + n.TxBps)
            .ThenBy(n => n.Name, StringComparer.Ordinal)
            .Take(4)
            .ToList();
        if (nets.Count > 0)
        {
            reading.Net = true;
            reading.Nets = nets;
        }

        return reading;
    }

    public static void Merge(ProbePayload payload, byte[] body)
    {
        var reading = Parse(body);
        var covered = new List<string>();
        if (reading.Commit)
        {
            payload.CommitMb = reading.CommitMb;
            payload.LimitMb = reading.LimitMb;
            payload.CommitPct = reading.CommitPct;
            covered.Add("commit");
        }

        if (reading.Ram)
        {
            payload.RamMb = reading.RamMb;
            payload.MemAvailMb = reading.MemAvailMb;
            covered.Add("ram");
        }

        if (reading.Cpu)
        {
            payload.CpuPct = reading.CpuPct;
            if (!string.IsNullOrWhiteSpace(reading.CpuName))
            {
                payload.CpuName = reading.CpuName;
            }

            covered.Add("cpu");
        }

        if (reading.Disk)
        {
            payload.Disks = reading.Disks;
            covered.Add("disk");
        }

        if (reading.Net)
        {
            payload.Nets = reading.Nets;
            covered.Add("net");
        }

        if (reading.Temp)
        {
            payload.Temps = reading.Temps;
            covered.Add("temp");
        }

        if (covered.Count > 0)
        {
            payload.Lhm = JoinLhm(payload.Lhm, covered);
        }
    }

    internal static string JoinLhm(string? existing, IEnumerable<string> covered)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var outList = new List<string>();
        void Add(string? s)
        {
            s = s?.Trim();
            if (string.IsNullOrEmpty(s) || !seen.Add(s))
            {
                return;
            }

            outList.Add(s);
        }

        if (!string.IsNullOrWhiteSpace(existing))
        {
            foreach (var part in existing.Split(','))
            {
                Add(part);
            }
        }

        foreach (var part in covered)
        {
            Add(part);
        }

        return string.Join(',', outList);
    }

    private static List<LhmSensor> Walk(JsonElement root)
    {
        var rows = new List<LhmSensor>();
        Walk(root, "", "", rows);
        return rows;
    }

    private static void Walk(JsonElement node, string parent, string grand, List<LhmSensor> rows)
    {
        if (node.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        var text = node.TryGetProperty("Text", out var t) ? t.GetString() ?? "" : "";
        var hasKids = node.TryGetProperty("Children", out var kids) && kids.ValueKind == JsonValueKind.Array && kids.GetArrayLength() > 0;
        if (!hasKids)
        {
            var value = node.TryGetProperty("Value", out var v) ? v.GetString() ?? "" : "";
            if (!string.IsNullOrEmpty(parent) && !string.IsNullOrEmpty(grand) && !string.IsNullOrEmpty(value))
            {
                rows.Add(new LhmSensor(grand, parent, text, value));
            }

            return;
        }

        foreach (var child in kids.EnumerateArray())
        {
            Walk(child, text, parent, rows);
        }
    }

    private static List<TempStat> PickTemps(List<LhmSensor> rows, string? cpuHw, HashSet<string> diskHw)
    {
        TempStat? pkg = null;
        var pkgScore = int.MaxValue;
        TempStat? fallback = null;
        var fbScore = int.MaxValue;
        TempStat? coreMax = null;
        var extras = new List<TempStat>();
        var gpus = new Dictionary<string, GpuBucket>(StringComparer.Ordinal);
        var boards = new List<BoardCand>();
        var disks = new Dictionary<string, double>(StringComparer.Ordinal);

        foreach (var s in rows)
        {
            if (s.Group != "Temperatures")
            {
                continue;
            }

            var lname = s.Name.Trim().ToLowerInvariant();
            if (lname.Contains("tjmax") || lname.Contains("warning") || lname.Contains("critical"))
            {
                continue;
            }

            if (Unlabelled(lname) || !TryTempC(s.Value, out var c))
            {
                continue;
            }

            var hw = s.Hw.Trim();
            var name = s.Name.Trim();
            if (diskHw.Contains(hw) || lname.StartsWith("composite temperature", StringComparison.Ordinal))
            {
                if (!disks.TryGetValue(hw, out var old) || c > old)
                {
                    disks[hw] = c;
                }

                continue;
            }

            var onCpu = !string.IsNullOrEmpty(cpuHw) && hw == cpuHw;
            if (CpuExtra(lname) && (onCpu || lname.Contains("ccd") || HasIod(lname)))
            {
                extras.Add(new TempStat { Kind = "cpu", Name = name, TempC = c });
                continue;
            }

            var score = CpuTempScore(lname);
            if (onCpu && score is >= 1 and <= 2)
            {
                Consider(ref pkg, ref pkgScore, name, c, score);
                continue;
            }

            if (onCpu && lname == "core max")
            {
                if (coreMax is null || c > coreMax.TempC)
                {
                    coreMax = new TempStat { Kind = "cpu", Name = name, TempC = c };
                }

                continue;
            }

            if (onCpu && score > 2)
            {
                Consider(ref fallback, ref fbScore, name, c, score);
                continue;
            }

            if (!onCpu && score is >= 1 and <= 2)
            {
                Consider(ref pkg, ref pkgScore, name, c, score);
                continue;
            }

            var role = GpuRole(lname);
            if (role.Length > 0)
            {
                if (!gpus.TryGetValue(hw, out var g))
                {
                    g = new GpuBucket();
                    gpus[hw] = g;
                }

                switch (role)
                {
                    case "core":
                        var gsc = GpuTempScore(lname);
                        if (!g.HasCore || gsc < g.CoreScore || (gsc == g.CoreScore && c > g.Core.TempC))
                        {
                            g.Core = new TempStat { Kind = "gpu", Name = GpuName(name, hw), TempC = c };
                            g.CoreScore = gsc;
                            g.HasCore = true;
                        }

                        break;
                    case "hot":
                        if (!g.HasHot || c > g.Hot.TempC)
                        {
                            g.Hot = new TempStat { Kind = "gpu", Name = GpuName(name, hw), TempC = c };
                            g.HasHot = true;
                        }

                        break;
                    case "mem":
                        var junction = lname.Contains("junction");
                        if (!g.HasMem || (junction && !g.MemJunction) || (junction == g.MemJunction && c > g.Mem.TempC))
                        {
                            g.Mem = new TempStat { Kind = "gpu", Name = GpuName(name, hw), TempC = c };
                            g.MemJunction = junction;
                            g.HasMem = true;
                        }

                        break;
                    case "vr":
                        g.Vrs.Add(new TempStat { Kind = "gpu", Name = GpuName(name, hw), TempC = c });
                        break;
                }

                continue;
            }

            if (BoardLabel(lname, name, out var label))
            {
                boards.Add(new BoardCand(label, hw, c));
            }
        }

        var output = new List<TempStat>();
        if (pkg is not null)
        {
            output.Add(pkg);
        }

        if (coreMax is not null && (pkg is null || coreMax.Name != pkg.Name))
        {
            output.Add(coreMax);
        }

        if (pkg is null && coreMax is null && fallback is not null)
        {
            output.Add(fallback);
        }

        extras.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        output.AddRange(extras);
        if (output.Count == 0 && PromoteBoardCpu(boards, out var cpu, out var rest))
        {
            output.Add(cpu);
            boards = rest;
        }

        foreach (var hw in gpus.Keys.OrderBy(x => x, StringComparer.Ordinal))
        {
            var g = gpus[hw];
            if (g.HasCore)
            {
                output.Add(g.Core);
            }

            if (g.HasHot)
            {
                output.Add(g.Hot);
            }

            if (g.HasMem)
            {
                output.Add(g.Mem);
            }

            output.AddRange(CapGpuVr(g.Vrs));
        }

        output.AddRange(BoardRows(boards));
        foreach (var name in disks.Keys.OrderBy(x => x, StringComparer.Ordinal))
        {
            output.Add(new TempStat { Kind = "disk", Name = name, TempC = disks[name] });
        }

        return output;
    }

    private static void Consider(ref TempStat? cur, ref int score, string name, double c, int sc)
    {
        if (cur is null || sc < score || (sc == score && c > cur.TempC))
        {
            cur = new TempStat { Kind = "cpu", Name = name, TempC = c };
            score = sc;
        }
    }

    private static bool PromoteBoardCpu(List<BoardCand> cands, out TempStat cpu, out List<BoardCand> rest)
    {
        cpu = new TempStat();
        rest = cands;
        var best = -1;
        for (var i = 0; i < cands.Count; i++)
        {
            if (cands[i].Label != "CPU Core")
            {
                continue;
            }

            if (best < 0 || cands[i].TempC > cands[best].TempC)
            {
                best = i;
            }
        }

        if (best < 0)
        {
            return false;
        }

        cpu = new TempStat { Kind = "cpu", Name = "CPU Core", TempC = cands[best].TempC };
        rest = cands.Where((_, i) => i != best).ToList();
        return true;
    }

    private static List<TempStat> BoardRows(List<BoardCand> cands)
    {
        var counts = cands.GroupBy(c => c.Label).ToDictionary(g => g.Key, g => g.Count());
        var rows = cands.Select(c =>
        {
            var name = counts[c.Label] > 1 && !string.IsNullOrEmpty(c.Hw) ? $"{c.Label} ({c.Hw})" : c.Label;
            return new TempStat { Kind = "board", Name = name, TempC = c.TempC };
        }).ToList();
        rows.Sort((a, b) =>
        {
            var cmp = string.CompareOrdinal(a.Name, b.Name);
            return cmp != 0 ? cmp : b.TempC.CompareTo(a.TempC);
        });
        return rows;
    }

    private static List<TempStat> CapGpuVr(List<TempStat> vrs)
    {
        if (vrs.Count == 0)
        {
            return [];
        }

        var ordered = vrs
            .OrderByDescending(v => v.TempC)
            .ThenBy(v => v.Name, StringComparer.Ordinal)
            .Take(4)
            .OrderBy(v => v.Name, StringComparer.Ordinal)
            .ToList();
        return ordered;
    }

    private static int CpuTempScore(string lname) => lname switch
    {
        "cpu package" => 1,
        _ when lname.Contains("tctl") => 2,
        _ when lname.Contains("tdie") && !lname.Contains("ccd") && !HasIod(lname) => 2,
        "core max" => 3,
        "cpu core" => 4,
        "core average" => 5,
        _ when lname.StartsWith("cpu core #", StringComparison.Ordinal) => 6,
        _ => 0
    };

    private static int GpuTempScore(string lname) => lname switch
    {
        "gpu core" => 1,
        "gpu temperature" => 2,
        "gpu diode" => 3,
        _ => 0
    };

    private static bool Unlabelled(string lname) =>
        lname.StartsWith("temperature #", StringComparison.Ordinal)
        || lname.StartsWith("temp #", StringComparison.Ordinal)
        || lname.StartsWith("tmpin", StringComparison.Ordinal);

    private static bool HasIod(string lname) => lname.Contains("iod") && !lname.Contains("diode");

    private static bool CpuExtra(string lname) =>
        lname.Contains("ccd") || HasIod(lname) || lname == "soc" || lname.StartsWith("soc ", StringComparison.Ordinal) || lname.Contains(" soc");

    private static string GpuRole(string lname)
    {
        if (GpuTempScore(lname) > 0)
        {
            return "core";
        }

        if (lname.Contains("hot spot") || lname.Contains("hotspot"))
        {
            return "hot";
        }

        if (lname.Contains("memory") && (lname.Contains("gpu") || lname.Contains("junction")))
        {
            return "mem";
        }

        if (lname.Contains("gpu") && (lname.Contains("vr") || lname.Contains("vrm")))
        {
            return "vr";
        }

        return "";
    }

    private static string GpuName(string sensor, string hw)
    {
        sensor = sensor.Trim();
        hw = hw.Trim();
        return string.IsNullOrEmpty(hw) || sensor == hw ? sensor : $"{sensor} ({hw})";
    }

    private static bool BoardLabel(string lname, string name, out string label)
    {
        label = lname switch
        {
            "cpu core" => "CPU Core",
            "cpu" or "cputin" => "CPU",
            "system" or "systin" or "motherboard" => "System",
            "pch" or "pch core" or "chipset" => "PCH",
            "cpu socket" or "socket" => "CPU Socket",
            "auxiliary" or "auxtin" => "Aux",
            "dimm" => "DIMM",
            "memory" => "Memory",
            _ => ""
        };
        if (label.Length > 0)
        {
            return true;
        }

        if (lname.Contains("vrm") || lname.Contains("mosfet") || lname == "mos"
            || lname.Contains("chipset") || lname.Contains("pch") || lname.Contains("dimm"))
        {
            label = name;
            return true;
        }

        label = "";
        return false;
    }

    internal static bool TryNumber(string? s, out double n, out string unit)
    {
        n = 0;
        unit = "";
        if (string.IsNullOrWhiteSpace(s))
        {
            return false;
        }

        s = s.Trim();
        var sign = 1.0;
        var i = 0;
        if (s[0] == '-')
        {
            sign = -1;
            i = 1;
        }
        else if (s[0] == '+')
        {
            i = 1;
        }

        var start = i;
        var sawDot = false;
        var sawComma = false;
        while (i < s.Length && (char.IsDigit(s[i]) || s[i] is '.' or ','))
        {
            if (s[i] == '.')
            {
                sawDot = true;
            }

            if (s[i] == ',')
            {
                sawComma = true;
            }

            i++;
        }

        if (i == start)
        {
            return false;
        }

        var num = s[start..i];
        num = sawComma && !sawDot ? num.Replace(',', '.') : num.Replace(",", "");
        if (!double.TryParse(num, NumberStyles.Float, CultureInfo.InvariantCulture, out n))
        {
            return false;
        }

        n *= sign;
        unit = s[i..].Trim();
        return true;
    }

    private static string SizeUnit(string unit)
    {
        var u = unit.Trim().ToUpperInvariant();
        return u.EndsWith("/S", StringComparison.Ordinal) ? u[..^2] : u;
    }

    internal static bool TryMb(string? s, out long mb)
    {
        mb = 0;
        if (!TryNumber(s, out var n, out var unit))
        {
            return false;
        }

        double value = SizeUnit(unit) switch
        {
            "B" => n / (1024 * 1024),
            "KB" => n / 1024,
            "MB" => n,
            "GB" => n * 1024,
            "TB" => n * 1024 * 1024,
            _ => double.NaN
        };
        if (double.IsNaN(value))
        {
            return false;
        }

        mb = (long)Math.Round(value);
        return true;
    }

    internal static bool TryBps(string? s, out long bps)
    {
        bps = 0;
        if (!TryNumber(s, out var n, out var unit))
        {
            return false;
        }

        double value = SizeUnit(unit) switch
        {
            "B" => n,
            "KB" => n * 1024,
            "MB" => n * 1024 * 1024,
            "GB" => n * 1024L * 1024 * 1024,
            _ => double.NaN
        };
        if (double.IsNaN(value))
        {
            return false;
        }

        bps = (long)Math.Round(value);
        return true;
    }

    internal static bool TryPct(string? s, out double pct)
    {
        pct = 0;
        if (!TryNumber(s, out var n, out var unit))
        {
            return false;
        }

        unit = unit.Trim();
        if (unit.Length > 0 && unit != "%")
        {
            return false;
        }

        pct = Math.Round(n * 100) / 100;
        return true;
    }

    internal static bool TryTempC(string? s, out double c)
    {
        c = 0;
        if (!TryNumber(s, out var n, out var unit))
        {
            return false;
        }

        unit = unit.Trim();
        if (unit is not ("C" or "°C" or "℃") && !unit.EndsWith("C", StringComparison.Ordinal))
        {
            return false;
        }

        if (n < -20 || n > 130)
        {
            return false;
        }

        c = Math.Round(n * 10) / 10;
        return true;
    }

    private readonly record struct LhmSensor(string Hw, string Group, string Name, string Value);

    private sealed class NicPart
    {
        public string Name { get; set; } = "";
        public long? Rx { get; set; }
        public long? Tx { get; set; }
    }

    private sealed class GpuBucket
    {
        public TempStat Core { get; set; } = new();
        public int CoreScore { get; set; }
        public bool HasCore { get; set; }
        public TempStat Hot { get; set; } = new();
        public bool HasHot { get; set; }
        public TempStat Mem { get; set; } = new();
        public bool MemJunction { get; set; }
        public bool HasMem { get; set; }
        public List<TempStat> Vrs { get; } = [];
    }

    private readonly record struct BoardCand(string Label, string Hw, double TempC);
}

internal sealed class LhmReading
{
    public bool Commit { get; set; }
    public long CommitMb { get; set; }
    public long LimitMb { get; set; }
    public double CommitPct { get; set; }
    public bool Ram { get; set; }
    public long RamMb { get; set; }
    public long MemAvailMb { get; set; }
    public bool Cpu { get; set; }
    public double CpuPct { get; set; }
    public string CpuName { get; set; } = "";
    public bool Disk { get; set; }
    public List<DiskStat> Disks { get; set; } = [];
    public bool Net { get; set; }
    public List<NetStat> Nets { get; set; } = [];
    public bool Temp { get; set; }
    public List<TempStat> Temps { get; set; } = [];
}
