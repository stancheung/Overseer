using System.Globalization;
using System.Text.Json;

namespace Overseer.Monitor;

/// <summary>
/// Parses the probe's JSON. PowerShell's ConvertTo-Json unwraps a one-element
/// array, so disks/nets/temps/top may arrive as a single object.
/// </summary>
internal static class ProbeJson
{
    public static string? LastJsonLine(string stdout)
    {
        var lines = stdout.Split('\n');
        for (var i = lines.Length - 1; i >= 0; i--)
        {
            var t = lines[i].Trim().TrimEnd('\r');
            if (t.StartsWith('{'))
            {
                return t;
            }
        }

        return null;
    }

    public static ProbePayload Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var payload = new ProbePayload
        {
            Ok = Bool(root, "ok"),
            Host = Str(root, "host"),
            Error = NullStr(root, "error"),
            CommitMb = Int(root, "commit_mb"),
            LimitMb = Int(root, "limit_mb"),
            CommitPct = Dbl(root, "commit_pct"),
            PoolPagedMb = Int(root, "pool_paged_mb"),
            PagefileMb = Int(root, "pagefile_mb"),
            PagefileAuto = NullBool(root, "pagefile_auto"),
            ProcCount = Int(root, "proc_count"),
            UptimeH = Dbl(root, "uptime_h"),
            CpuPct = NullDbl(root, "cpu_pct"),
            CpuQueue = NullDbl(root, "cpu_queue"),
            CpuCores = Int(root, "cpu_cores"),
            CpuName = Str(root, "cpu_name"),
            RamMb = Int(root, "ram_mb"),
            MemAvailMb = Int(root, "mem_avail_mb"),
            Handles = Int(root, "handles"),
            Threads = Int(root, "threads"),
            OsName = Str(root, "os_name"),
            Lhm = Str(root, "lhm")
        };

        foreach (var d in ArrayOrObject(root, "disks"))
        {
            payload.Disks.Add(new DiskStat
            {
                Name = Str(d, "name"),
                TotalMb = Int(d, "total_mb"),
                FreeMb = Int(d, "free_mb"),
                UsedPct = Dbl(d, "used_pct")
            });
        }

        foreach (var n in ArrayOrObject(root, "nets"))
        {
            payload.Nets.Add(new NetStat
            {
                Name = Str(n, "name"),
                RxBps = Int(n, "rx_bps"),
                TxBps = Int(n, "tx_bps")
            });
        }

        foreach (var t in ArrayOrObject(root, "temps"))
        {
            payload.Temps.Add(new TempStat
            {
                Kind = Str(t, "kind"),
                Name = Str(t, "name"),
                TempC = Dbl(t, "temp_c")
            });
        }

        foreach (var p in ArrayOrObject(root, "top"))
        {
            payload.Top.Add(new TopProc
            {
                Name = Str(p, "name"),
                Pid = Int(p, "pid"),
                CommitMb = Int(p, "commit_mb"),
                CpuPct = NullDbl(p, "cpu_pct"),
                RamMb = NullInt(p, "ram_mb"),
                IoBps = NullInt(p, "io_bps")
            });
        }

        return payload;
    }

    private static IEnumerable<JsonElement> ArrayOrObject(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var el) || el.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            yield break;
        }

        if (el.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in el.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Object)
                {
                    yield return item;
                }
            }

            yield break;
        }

        if (el.ValueKind == JsonValueKind.Object)
        {
            yield return el;
        }
    }

    private static string Str(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static string? NullStr(JsonElement el, string name)
    {
        if (!el.TryGetProperty(name, out var v) || v.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return null;
        }

        return v.ValueKind == JsonValueKind.String ? v.GetString() : v.ToString();
    }

    private static bool Bool(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static bool? NullBool(JsonElement el, string name)
    {
        if (!el.TryGetProperty(name, out var v) || v.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return null;
        }

        return v.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null
        };
    }

    private static long Int(JsonElement el, string name) => NullInt(el, name) ?? 0;

    private static long? NullInt(JsonElement el, string name)
    {
        if (!el.TryGetProperty(name, out var v) || v.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return null;
        }

        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n))
        {
            return n;
        }

        if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d))
        {
            return (long)Math.Round(d);
        }

        if (v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }

        return null;
    }

    private static double Dbl(JsonElement el, string name) => NullDbl(el, name) ?? 0;

    private static double? NullDbl(JsonElement el, string name)
    {
        if (!el.TryGetProperty(name, out var v) || v.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return null;
        }

        if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d))
        {
            return d;
        }

        if (v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }

        return null;
    }
}
