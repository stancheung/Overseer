using System.Text;
using Overseer.Data;

namespace Overseer.Monitor;

public sealed class FleetLog
{
    private readonly object _gate = new();
    private readonly List<LogLine> _ring = [];
    private readonly int _max;
    private readonly string _path;
    private ulong _seq;
    private ulong _dropped;

    public FleetLog(string? path = null, int max = 500)
    {
        _path = path ?? Path.Combine(DatabasePaths.GetDatabaseDirectory(), "monitor.log");
        _max = Math.Max(1, max);
    }

    public string PathName => _path;
    public ulong Dropped => _dropped;

    public event Action? Changed;

    public void Debug(string kind, string text) => Emit("DEBUG", kind, text);
    public void Info(string kind, string text) => Emit("INFO", kind, text);
    public void Warn(string kind, string text) => Emit("WARN", kind, text);
    public void Error(string kind, string text) => Emit("ERROR", kind, text);

    public IReadOnlyList<LogLine> Tail(int n, string minLevel)
    {
        lock (_gate)
        {
            var floor = Rank(minLevel);
            var filtered = _ring.Where(l => Rank(l.Level) >= floor).ToList();
            if (n > 0 && filtered.Count > n)
            {
                filtered = filtered.Skip(filtered.Count - n).ToList();
            }

            filtered.Reverse();
            return filtered;
        }
    }

    private void Emit(string level, string kind, string text)
    {
        var line = new LogLine
        {
            At = DateTimeOffset.Now,
            Level = level,
            Kind = kind,
            Text = text
        };
        lock (_gate)
        {
            _seq++;
            line.Seq = _seq;
            if (_ring.Count >= _max)
            {
                _ring.RemoveAt(0);
                _dropped++;
            }

            _ring.Add(line);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                File.AppendAllText(_path, $"{line.At:yyyy-MM-dd HH:mm:ss} {level,-5} {kind} {text}{Environment.NewLine}", Encoding.UTF8);
                RotateIfNeeded();
            }
            catch
            {
                // A log write must never fail a poll.
            }
        }

        Changed?.Invoke();
    }

    private void RotateIfNeeded()
    {
        const long maxBytes = 8L * 1024 * 1024;
        var info = new FileInfo(_path);
        if (!info.Exists || info.Length < maxBytes)
        {
            return;
        }

        for (var i = 4; i >= 1; i--)
        {
            var src = i == 1 ? _path : $"{_path}.{i - 1}";
            var dst = $"{_path}.{i}";
            if (File.Exists(dst))
            {
                File.Delete(dst);
            }

            if (File.Exists(src))
            {
                File.Move(src, dst);
            }
        }
    }

    private static int Rank(string level) => level.ToUpperInvariant() switch
    {
        "DEBUG" => 0,
        "WARN" => 2,
        "ERROR" => 3,
        _ => 1
    };
}
