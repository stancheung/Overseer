using System.Text;
using SmbFleetBrowser.Models;

namespace SmbFleetBrowser.Services;

public static class CsvHostImporter
{
    private static readonly string[] HeaderNames =
    [
        "ip", "ipaddress", "host",
        "username", "user",
        "password", "pass",
        "share_path", "sharepath", "share"
    ];

    public static IReadOnlyList<HostUpsert> Parse(string csvContent)
    {
        var lines = csvContent
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .ToList();

        if (lines.Count == 0)
        {
            return [];
        }

        var startIndex = 0;
        var firstFields = SplitCsvLine(lines[0]);
        if (LooksLikeHeader(firstFields))
        {
            startIndex = 1;
        }

        var results = new List<HostUpsert>();
        for (var i = startIndex; i < lines.Count; i++)
        {
            var fields = SplitCsvLine(lines[i]);
            if (fields.Count < 4)
            {
                throw new FormatException($"Line {i + 1}: expected at least 4 columns (ip, username, password, share_path).");
            }

            results.Add(new HostUpsert
            {
                IpAddress = fields[0].Trim(),
                Username = fields[1].Trim(),
                Password = fields[2],
                SharePath = fields[3].Trim(),
                DisplayName = fields.Count > 4 ? NullIfEmpty(fields[4]) : null,
                Domain = fields.Count > 5 ? NullIfEmpty(fields[5]) : null
            });
        }

        return results;
    }

    private static bool LooksLikeHeader(IReadOnlyList<string> fields)
    {
        if (fields.Count < 4)
        {
            return false;
        }

        return fields.Take(4).Any(f =>
            HeaderNames.Contains(f.Trim().ToLowerInvariant()));
    }

    private static string? NullIfEmpty(string value)
    {
        var t = value.Trim();
        return string.IsNullOrEmpty(t) ? null : t;
    }

    private static List<string> SplitCsvLine(string line)
    {
        var fields = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '"')
            {
                if (inQuotes && i + 1 < line.Length && line[i + 1] == '"')
                {
                    current.Append('"');
                    i++;
                }
                else
                {
                    inQuotes = !inQuotes;
                }

                continue;
            }

            if (c == ',' && !inQuotes)
            {
                fields.Add(current.ToString());
                current.Clear();
                continue;
            }

            current.Append(c);
        }

        fields.Add(current.ToString());
        return fields;
    }
}
