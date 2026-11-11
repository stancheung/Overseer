using Microsoft.Data.Sqlite;
using SmbFleetBrowser.Data;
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

    [Fact]
    public void Parse_reads_vnc_columns_from_the_header()
    {
        const string csv =
            """
            ip,username,password,share_path,display_name,domain,vnc_port,vnc_password
            10.0.9.21,user1,pass1,Data,KIOSK-21,CORP,5901,FAPD
            """;

        var hosts = CsvHostImporter.Parse(csv);
        Assert.Equal(5901, hosts[0].VncPort);
        Assert.Equal("FAPD", hosts[0].VncPassword);
    }

    [Fact]
    public void Parse_honours_header_order_and_common_spellings()
    {
        const string csv =
            """
            Share Path,VNC Password,IP Address,VNC Port,User,Password,Display Name
            Data,FAPD,10.0.9.22,5900,user2,pass2,KIOSK-22
            """;

        var hosts = CsvHostImporter.Parse(csv);
        Assert.Equal("10.0.9.22", hosts[0].IpAddress);
        Assert.Equal("user2", hosts[0].Username);
        Assert.Equal("pass2", hosts[0].Password);
        Assert.Equal("Data", hosts[0].SharePath);
        Assert.Equal("KIOSK-22", hosts[0].DisplayName);
        Assert.Equal(5900, hosts[0].VncPort);
        Assert.Equal("FAPD", hosts[0].VncPassword);
    }

    [Fact]
    public void Parse_reads_vnc_columns_positionally_without_a_header()
    {
        const string csv = "10.0.9.23,user3,pass3,Data,KIOSK-23,CORP,5902,FAPD";

        var hosts = CsvHostImporter.Parse(csv);
        Assert.Equal(5902, hosts[0].VncPort);
        Assert.Equal("FAPD", hosts[0].VncPassword);
    }

    [Fact]
    public void Parse_leaves_vnc_settings_empty_when_the_columns_are_absent()
    {
        const string csv =
            """
            ip,username,password,share_path
            10.0.9.24,user4,pass4,Data
            """;

        var hosts = CsvHostImporter.Parse(csv);
        Assert.Null(hosts[0].VncPort);
        Assert.Null(hosts[0].VncPassword);
    }

    [Fact]
    public void Parse_trims_a_padded_vnc_password()
    {
        const string csv =
            """
            ip,username,password,share_path,vnc_password
            10.0.9.25,user5,pass5,Data,  FAPD  
            """;

        var hosts = CsvHostImporter.Parse(csv);
        Assert.Equal("FAPD", hosts[0].VncPassword);
    }

    [Fact]
    public void Parse_rejects_an_invalid_vnc_port()
    {
        const string csv =
            """
            ip,username,password,share_path,vnc_port
            10.0.9.26,user6,pass6,Data,70000
            """;

        var ex = Assert.Throws<FormatException>(() => CsvHostImporter.Parse(csv));
        Assert.Contains("VNC port", ex.Message);
    }

    [Fact]
    public void Parse_allows_empty_share_path()
    {
        const string csv =
            """
            ip,username,password,share_path
            10.0.0.30,user1,pass1,
            """;

        var hosts = CsvHostImporter.Parse(csv);
        Assert.Equal(string.Empty, hosts[0].SharePath);
    }

    [Fact]
    public void Parse_rejects_a_header_missing_required_columns()
    {
        const string csv =
            """
            ip,username
            10.0.9.27,user7
            """;

        var ex = Assert.Throws<FormatException>(() => CsvHostImporter.Parse(csv));
        Assert.Contains("header", ex.Message);
    }

    [Fact]
    public void Parse_keeps_positional_layout_when_data_values_look_like_header_names()
    {
        // "host" and "share" are header aliases, but this row is a host, not a header.
        const string csv = "10.0.9.28,host,secret,share";

        var hosts = CsvHostImporter.Parse(csv);
        Assert.Equal("10.0.9.28", hosts[0].IpAddress);
        Assert.Equal("host", hosts[0].Username);
        Assert.Equal("share", hosts[0].SharePath);
    }

    [Fact]
    public void Imported_vnc_settings_survive_a_database_round_trip()
    {
        const string csv =
            """
            ip,username,password,share_path,vnc_port,vnc_password
            10.0.9.29,fapd,FAPD8adm6in,fapd,5902,FAPD
            """;

        var dbPath = Path.Combine(Path.GetTempPath(), "smbfleet-csv-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            var repository = new HostRepository(dbPath, new PlainTextPasswordProtector());
            Assert.Equal(1, repository.ImportMany(CsvHostImporter.Parse(csv)).Inserted);

            var stored = Assert.Single(repository.GetAll());
            Assert.Equal("10.0.9.29", stored.IpAddress);
            Assert.Equal(5902, stored.VncPort);
            Assert.Equal("FAPD", stored.VncPassword);
            Assert.Equal(5902, stored.EffectiveVncPort);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try
            {
                File.Delete(dbPath);
            }
            catch (IOException)
            {
                // A leftover temp file must not fail the test.
            }
        }
    }
}
