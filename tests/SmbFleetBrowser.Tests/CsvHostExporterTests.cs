using SmbFleetBrowser.Models;
using SmbFleetBrowser.Services;
using Xunit;

namespace SmbFleetBrowser.Tests;

public class CsvHostExporterTests
{
    [Fact]
    public void Template_round_trips_through_the_importer()
    {
        var hosts = CsvHostImporter.Parse(CsvHostExporter.BuildTemplate());
        Assert.Equal(2, hosts.Count);
        Assert.Equal(22, hosts[0].SshPort);
        Assert.Equal("/home/fleet_user", hosts[0].SftpHomePath);
        Assert.Equal("fleet_user", hosts[1].SshUsername);
    }

    [Fact]
    public void Export_includes_ssh_columns()
    {
        var csv = CsvHostExporter.Export(
        [
            new HostRecord
            {
                Id = 1,
                IpAddress = "10.0.0.8",
                Username = "admin",
                Password = "secret",
                SharePath = "Data",
                SshPort = 2222,
                SshUsername = "root",
                SshPassword = "ssh-secret",
                SftpHomePath = "/root",
                CreatedAt = DateTimeOffset.UtcNow
            }
        ]);

        var parsed = CsvHostImporter.Parse(csv);
        Assert.Single(parsed);
        Assert.Equal(2222, parsed[0].SshPort);
        Assert.Equal("root", parsed[0].SshUsername);
        Assert.Equal("ssh-secret", parsed[0].SshPassword);
        Assert.Equal("/root", parsed[0].SftpHomePath);
    }
}
