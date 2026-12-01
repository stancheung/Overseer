using System.Text;
using SmbFleetBrowser.Models;

namespace SmbFleetBrowser.Services;

/// <summary>
/// Reads host CSVs. When the first row is a header, columns are matched by name so they can appear
/// in any order and every host setting can be imported, including VNC and SSH fields. A headerless
/// file falls back to the original positional layout.
/// </summary>
public static class CsvHostImporter
{
    private const string Ip = "ip";
    private const string Username = "username";
    private const string Password = "password";
    private const string SharePath = "share_path";
    private const string DisplayName = "display_name";
    private const string Domain = "domain";
    private const string VncPort = "vnc_port";
    private const string VncPassword = "vnc_password";
    private const string SshPort = "ssh_port";
    private const string SshUsername = "ssh_username";
    private const string SshPassword = "ssh_password";
    private const string SftpHomePath = "sftp_home_path";

    private static readonly string[] RequiredFields = [Ip, Username, Password];

    private static readonly Dictionary<string, string> HeaderAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ip"] = Ip,
        ["ipaddress"] = Ip,
        ["ip_address"] = Ip,
        ["host"] = Ip,
        ["address"] = Ip,

        ["username"] = Username,
        ["user"] = Username,
        ["login"] = Username,

        ["password"] = Password,
        ["pass"] = Password,

        ["share_path"] = SharePath,
        ["sharepath"] = SharePath,
        ["share"] = SharePath,
        ["path"] = SharePath,

        ["display_name"] = DisplayName,
        ["displayname"] = DisplayName,
        ["name"] = DisplayName,
        ["label"] = DisplayName,

        ["domain"] = Domain,
        ["workgroup"] = Domain,

        ["vnc_port"] = VncPort,
        ["vncport"] = VncPort,

        ["vnc_password"] = VncPassword,
        ["vncpassword"] = VncPassword,
        ["vnc_pass"] = VncPassword,
        ["vncpass"] = VncPassword,

        ["ssh_port"] = SshPort,
        ["sshport"] = SshPort,

        ["ssh_username"] = SshUsername,
        ["sshusername"] = SshUsername,
        ["ssh_user"] = SshUsername,
        ["sshuser"] = SshUsername,

        ["ssh_password"] = SshPassword,
        ["sshpassword"] = SshPassword,
        ["ssh_pass"] = SshPassword,
        ["sshpass"] = SshPassword,

        ["sftp_home_path"] = SftpHomePath,
        ["sftphomepath"] = SftpHomePath,
        ["sftp_home"] = SftpHomePath,
        ["sftphome"] = SftpHomePath,
        ["sftp_path"] = SftpHomePath,
        ["sftppath"] = SftpHomePath,
    };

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

        var headerMap = BuildHeaderMap(SplitCsvLine(lines[0]));
        var startIndex = headerMap is null ? 0 : 1;

        var results = new List<HostUpsert>(Math.Max(0, lines.Count - startIndex));
        for (var i = startIndex; i < lines.Count; i++)
        {
            results.Add(ParseLine(SplitCsvLine(lines[i]), headerMap, i + 1));
        }

        return results;
    }

    private static HostUpsert ParseLine(List<string> fields, IReadOnlyDictionary<string, int>? headerMap, int lineNumber)
    {
        if (headerMap is null && fields.Count < RequiredFields.Length)
        {
            throw fields.Any(f => HeaderAliases.ContainsKey(NormalizeHeader(f)))
                ? new FormatException(
                    $"Line {lineNumber} looks like a CSV header rather than a host. A header needs the ip, username, and password columns.")
                : new FormatException($"Line {lineNumber}: expected at least 3 columns (ip, username, password).");
        }

        var ip = Read(fields, headerMap, Ip, 0)?.Trim();
        var username = Read(fields, headerMap, Username, 1)?.Trim();
        var sharePath = Read(fields, headerMap, SharePath, 3)?.Trim();

        if (string.IsNullOrWhiteSpace(ip))
        {
            throw new FormatException($"Line {lineNumber}: the IP address column is empty.");
        }

        if (HeaderAliases.ContainsKey(NormalizeHeader(ip)))
        {
            throw new FormatException(
                $"Line {lineNumber} looks like a CSV header rather than a host. A header needs the ip, username, and password columns.");
        }

        if (string.IsNullOrWhiteSpace(username))
        {
            throw new FormatException($"Line {lineNumber}: the username column is empty.");
        }

        return new HostUpsert
        {
            IpAddress = ip,
            Username = username,
            // The SMB password keeps its exact value; only the VNC one is trimmed, because a stray
            // space silently changes the RFB key and the server then rejects the login.
            Password = Read(fields, headerMap, Password, 2) ?? string.Empty,
            SharePath = sharePath ?? string.Empty,
            DisplayName = NullIfEmpty(Read(fields, headerMap, DisplayName, 4)),
            Domain = NullIfEmpty(Read(fields, headerMap, Domain, 5)),
            VncPort = ParsePort(Read(fields, headerMap, VncPort, 6), lineNumber, "VNC"),
            VncPassword = NullIfEmpty(Read(fields, headerMap, VncPassword, 7)),
            SshPort = ParsePort(Read(fields, headerMap, SshPort, 8), lineNumber, "SSH"),
            SshUsername = NullIfEmpty(Read(fields, headerMap, SshUsername, 9)),
            SshPassword = Read(fields, headerMap, SshPassword, 10),
            SftpHomePath = NullIfEmpty(Read(fields, headerMap, SftpHomePath, 11))
        };
    }

    /// <summary>
    /// Null when <paramref name="firstRow"/> is data rather than a header. Only a row that names all
    /// the required columns counts as a header, so data rows containing values like "host" or
    /// "WORKGROUP" are still read positionally.
    /// </summary>
    private static Dictionary<string, int>? BuildHeaderMap(List<string> firstRow)
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < firstRow.Count; i++)
        {
            if (!HeaderAliases.TryGetValue(NormalizeHeader(firstRow[i]), out var field))
            {
                continue;
            }

            map.TryAdd(field, i);
        }

        return RequiredFields.All(f => map.ContainsKey(f)) ? map : null;
    }

    private static string? Read(List<string> fields, IReadOnlyDictionary<string, int>? headerMap, string field, int positionalIndex)
    {
        var index = headerMap is null
            ? positionalIndex
            : headerMap.TryGetValue(field, out var mapped) ? mapped : -1;

        return index >= 0 && index < fields.Count ? fields[index] : null;
    }

    private static int? ParsePort(string? value, int lineNumber, string label)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (!int.TryParse(value.Trim(), out var port) || port is <= 0 or > 65535)
        {
            throw new FormatException($"Line {lineNumber}: the {label} port must be a whole number between 1 and 65535.");
        }

        return port;
    }

    private static string NormalizeHeader(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var c in value.Trim())
        {
            builder.Append(c is ' ' or '\t' or '-' ? '_' : char.ToLowerInvariant(c));
        }

        return builder.ToString();
    }

    private static string? NullIfEmpty(string? value)
    {
        if (value is null)
        {
            return null;
        }

        var trimmed = value.Trim();
        return trimmed.Length == 0 ? null : trimmed;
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
