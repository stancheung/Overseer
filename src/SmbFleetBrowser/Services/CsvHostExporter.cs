using System.Text;
using SmbFleetBrowser.Models;

namespace SmbFleetBrowser.Services;

/// <summary>Writes host CSVs that round-trip through <see cref="CsvHostImporter"/>.</summary>
public static class CsvHostExporter
{
    public const string Header =
        "ip,username,password,share_path,display_name,domain,vnc_port,vnc_password,ssh_port,ssh_username,ssh_password,sftp_home_path";

    public static string BuildTemplate() =>
        Header + Environment.NewLine +
        "192.168.10.11,fleet_user,ExamplePass-NotReal-01,Data,WS-PC-011,CORP,5900,ExampleVncPass-NotReal,22,,,/home/fleet_user" + Environment.NewLine +
        "192.168.10.12,fleet_user,ExamplePass-NotReal-02,Data\\Reports,WS-PC-012,CORP,5900,ExampleVncPass-NotReal,22,fleet_user,ExampleSshPass-NotReal,/var/data" + Environment.NewLine;

    public static string Export(IEnumerable<HostRecord> hosts)
    {
        var builder = new StringBuilder();
        builder.AppendLine(Header);
        foreach (var host in hosts)
        {
            builder.Append(Escape(host.IpAddress)).Append(',');
            builder.Append(Escape(host.Username)).Append(',');
            builder.Append(Escape(host.Password)).Append(',');
            builder.Append(Escape(host.SharePath)).Append(',');
            builder.Append(Escape(host.DisplayName)).Append(',');
            builder.Append(Escape(host.Domain)).Append(',');
            builder.Append(host.VncPort?.ToString() ?? string.Empty).Append(',');
            builder.Append(Escape(host.VncPassword)).Append(',');
            builder.Append(host.SshPort?.ToString() ?? string.Empty).Append(',');
            builder.Append(Escape(host.SshUsername)).Append(',');
            builder.Append(Escape(host.SshPassword)).Append(',');
            builder.Append(Escape(host.SftpHomePath));
            builder.AppendLine();
        }

        return builder.ToString();
    }

    private static string Escape(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        if (value.Contains('"') || value.Contains(',') || value.Contains('\n') || value.Contains('\r'))
        {
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }

        return value;
    }
}
