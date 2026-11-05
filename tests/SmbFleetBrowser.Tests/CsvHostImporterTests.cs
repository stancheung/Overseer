using SmbFleetBrowser.Services;
using Xunit;

namespace SmbFleetBrowser.Tests;

public class CsvHostImporterTests
{
    [Fact]
    public void Parse_reads_required_columns_with_header()
    {
        const string csv =
            """
            ip,username,password,share_path
            10.0.0.5,user1,pass1,Data
            """;

        var hosts = CsvHostImporter.Parse(csv);
        Assert.Single(hosts);
        Assert.Equal("10.0.0.5", hosts[0].IpAddress);
        Assert.Equal("user1", hosts[0].Username);
        Assert.Equal("pass1", hosts[0].Password);
        Assert.Equal("Data", hosts[0].SharePath);
    }

    [Fact]
    public void Parse_reads_optional_display_name_and_domain()
    {
        const string csv = "192.168.1.2,admin,secret,Share\\Folder,My PC,WORKGROUP";

        var hosts = CsvHostImporter.Parse(csv);
        Assert.Equal("My PC", hosts[0].DisplayName);
        Assert.Equal("WORKGROUP", hosts[0].Domain);
        Assert.Equal("Share\\Folder", hosts[0].SharePath);
    }
}
