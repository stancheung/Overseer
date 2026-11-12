using Microsoft.Data.Sqlite;
using SmbFleetBrowser.Data;
using SmbFleetBrowser.Models;
using SmbFleetBrowser.Services;
using Xunit;

namespace SmbFleetBrowser.Tests;

public class HostImportTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), "smbfleet-import-" + Guid.NewGuid().ToString("N") + ".db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();

        try
        {
            if (File.Exists(_dbPath))
            {
                File.Delete(_dbPath);
            }
        }
        catch (IOException)
        {
            // A leftover temp file must not fail the test.
        }
    }

    [Fact]
    public void Re_importing_the_same_ip_updates_instead_of_duplicating()
    {
        var repository = new HostRepository(_dbPath, new PlainTextPasswordProtector());

        var first = repository.ImportMany(CsvHostImporter.Parse(
            """
            ip,username,password,share_path
            10.0.9.31,olduser,oldpass,Data
            """));
        Assert.Equal(new ImportResult(1, 0), first);

        var second = repository.ImportMany(CsvHostImporter.Parse(
            """
            ip,username,password,share_path
            10.0.9.31,newuser,newpass,Data\Reports
            """));
        Assert.Equal(new ImportResult(0, 1), second);

        var stored = Assert.Single(repository.GetAll());
        Assert.Equal("newuser", stored.Username);
        Assert.Equal("newpass", stored.Password);
        Assert.Equal(@"Data\Reports", stored.SharePath);
    }

    [Fact]
    public void A_re_import_without_vnc_columns_keeps_the_stored_vnc_settings()
    {
        var repository = new HostRepository(_dbPath, new PlainTextPasswordProtector());

        repository.ImportMany(CsvHostImporter.Parse(
            """
            ip,username,password,share_path,vnc_port,vnc_password
            10.0.9.32,fapd,smbpass,fapd,5901,FAPD
            """));

        repository.ImportMany(CsvHostImporter.Parse(
            """
            ip,username,password,share_path
            10.0.9.32,fapd,newsmbpass,fapd
            """));

        var stored = Assert.Single(repository.GetAll());
        Assert.Equal("newsmbpass", stored.Password);
        Assert.Equal(5901, stored.VncPort);
        Assert.Equal("FAPD", stored.VncPassword);
    }

    [Fact]
    public void A_re_import_without_a_display_name_keeps_the_edited_one()
    {
        var repository = new HostRepository(_dbPath, new PlainTextPasswordProtector());

        repository.ImportMany(CsvHostImporter.Parse(
            """
            ip,username,password,share_path,display_name,domain
            10.0.9.33,fapd,smbpass,fapd,KIOSK-33,CORP
            """));

        repository.ImportMany(CsvHostImporter.Parse(
            """
            ip,username,password,share_path
            10.0.9.33,fapd,smbpass,fapd
            """));

        var stored = Assert.Single(repository.GetAll());
        Assert.Equal("KIOSK-33", stored.DisplayName);
        Assert.Equal("CORP", stored.Domain);
    }

    [Fact]
    public void New_ips_are_inserted_alongside_the_existing_ones()
    {
        var repository = new HostRepository(_dbPath, new PlainTextPasswordProtector());

        repository.ImportMany(CsvHostImporter.Parse(
            """
            ip,username,password,share_path
            10.0.9.34,fapd,smbpass,Data
            """));

        var result = repository.ImportMany(CsvHostImporter.Parse(
            """
            ip,username,password,share_path
            10.0.9.34,fapd,smbpass,Data
            10.0.9.35,fapd,smbpass,Data
            """));

        Assert.Equal(new ImportResult(1, 1), result);
        Assert.Equal(2, repository.GetAll().Count);
    }
    [Fact]
    public void Duplicate_ips_within_one_import_update_the_inserted_host()
    {
        var repository = new HostRepository(_dbPath, new PlainTextPasswordProtector());

        var result = repository.ImportMany(CsvHostImporter.Parse(
            """
            ip,username,password,share_path
            10.0.9.36,olduser,oldpass,Data
            10.0.9.36,newuser,newpass,Data\Reports
            """));

        Assert.Equal(new ImportResult(1, 1), result);
        var stored = Assert.Single(repository.GetAll());
        Assert.Equal("newuser", stored.Username);
        Assert.Equal("newpass", stored.Password);
        Assert.Equal(@"Data\Reports", stored.SharePath);
    }

}
