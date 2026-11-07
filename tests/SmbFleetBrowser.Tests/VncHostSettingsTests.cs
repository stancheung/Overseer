using Microsoft.Data.Sqlite;
using SmbFleetBrowser.Data;
using SmbFleetBrowser.Models;
using SmbFleetBrowser.Services;
using SmbFleetBrowser.ViewModels;
using Xunit;

namespace SmbFleetBrowser.Tests;

public class VncHostSettingsTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), "smbfleet-vnc-" + Guid.NewGuid().ToString("N") + ".db");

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
    public void Hosts_round_trip_their_vnc_settings()
    {
        var repository = new HostRepository(_dbPath, new PlainTextPasswordProtector());

        var id = repository.Insert(new HostUpsert
        {
            IpAddress = "10.0.9.51",
            Username = "fapd",
            Password = "smb-secret",
            SharePath = "fapd",
            VncPort = 5901,
            VncPassword = "vnc-secret"
        });

        var record = repository.GetById(id);

        Assert.NotNull(record);
        Assert.Equal(5901, record!.VncPort);
        Assert.Equal(5901, record.EffectiveVncPort);
        Assert.Equal("vnc-secret", record.VncPassword);
    }

    [Fact]
    public void Default_vnc_port_is_used_when_none_was_saved()
    {
        var repository = new HostRepository(_dbPath, new PlainTextPasswordProtector());
        var id = repository.Insert(new HostUpsert
        {
            IpAddress = "10.0.9.52",
            Username = "fapd",
            Password = "x",
            SharePath = "fapd"
        });

        var record = repository.GetById(id)!;

        Assert.Null(record.VncPort);
        Assert.Null(record.VncPassword);
        Assert.Equal(5900, record.EffectiveVncPort);
    }

    [Fact]
    public void The_vnc_password_is_encrypted_at_rest()
    {
        var protector = new XorPasswordProtector();
        var repository = new HostRepository(_dbPath, protector);
        repository.Insert(new HostUpsert
        {
            IpAddress = "10.0.9.53",
            Username = "fapd",
            Password = "x",
            SharePath = "fapd",
            VncPassword = "vnc-secret"
        });

        using var connection = new SqliteConnection($"Data Source={_dbPath}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT VncPasswordBlob FROM Hosts LIMIT 1;";
        var stored = (byte[])command.ExecuteScalar()!;

        Assert.NotEqual(Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("vnc-secret")), Convert.ToBase64String(stored));
        Assert.Equal("vnc-secret", repository.GetAll()[0].VncPassword);
    }

    /// <summary>Stands in for DPAPI: a reversible transform, so plaintext in the database would be obvious.</summary>
    private sealed class XorPasswordProtector : IPasswordProtector
    {
        public byte[] Protect(string plainText) =>
            System.Text.Encoding.UTF8.GetBytes(plainText).Select(b => (byte)(b ^ 0x5A)).ToArray();

        public string Unprotect(byte[] protectedBytes) =>
            System.Text.Encoding.UTF8.GetString(protectedBytes.Select(b => (byte)(b ^ 0x5A)).ToArray());
    }

    [Fact]
    public void Update_clears_the_vnc_settings_when_they_are_removed()
    {
        var repository = new HostRepository(_dbPath, new PlainTextPasswordProtector());
        var id = repository.Insert(new HostUpsert
        {
            IpAddress = "10.0.9.54",
            Username = "fapd",
            Password = "x",
            SharePath = "fapd",
            VncPort = 5901,
            VncPassword = "vnc-secret"
        });

        repository.Update(id, new HostUpsert
        {
            IpAddress = "10.0.9.54",
            Username = "fapd",
            Password = "x",
            SharePath = "fapd"
        });

        var record = repository.GetById(id)!;
        Assert.Null(record.VncPort);
        Assert.Null(record.VncPassword);
    }

    [Fact]
    public void A_database_from_before_vnc_support_is_migrated_in_place()
    {
        // Old schema: no VncPort / VncPasswordBlob columns.
        using (var connection = new SqliteConnection($"Data Source={_dbPath}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                """
                CREATE TABLE Hosts (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    IpAddress TEXT NOT NULL,
                    Username TEXT NOT NULL,
                    PasswordBlob BLOB NOT NULL,
                    SharePath TEXT NOT NULL,
                    DisplayName TEXT,
                    Domain TEXT,
                    CreatedAt TEXT NOT NULL
                );
                """;
            command.ExecuteNonQuery();

            using var insert = connection.CreateCommand();
            insert.CommandText =
                "INSERT INTO Hosts (IpAddress, Username, PasswordBlob, SharePath, CreatedAt) VALUES ($ip, $user, $pass, $share, $created);";
            insert.Parameters.AddWithValue("$ip", "10.0.9.55");
            insert.Parameters.AddWithValue("$user", "fapd");
            insert.Parameters.AddWithValue("$pass", new byte[] { 1, 2, 3 });
            insert.Parameters.AddWithValue("$share", "fapd");
            insert.Parameters.AddWithValue("$created", DateTimeOffset.UtcNow.ToString("O"));
            insert.ExecuteNonQuery();
        }

        var repository = new HostRepository(_dbPath, new PlainTextPasswordProtector());

        var hosts = repository.GetAll();
        Assert.Single(hosts);
        Assert.Equal(5900, hosts[0].EffectiveVncPort);

        // The migrated column is writable.
        repository.Update(hosts[0].Id, new HostUpsert
        {
            IpAddress = hosts[0].IpAddress,
            Username = hosts[0].Username,
            Password = "new",
            SharePath = hosts[0].SharePath,
            VncPort = 5902
        });

        Assert.Equal(5902, repository.GetById(hosts[0].Id)!.VncPort);
    }

    [Theory]
    [InlineData("", null)]
    [InlineData("5901", 5901)]
    [InlineData("  6000  ", 6000)]
    [InlineData("abc", null)]
    [InlineData("70000", null)]
    public void Host_editor_parses_the_vnc_port(string text, int? expected)
    {
        var editor = new HostEditorViewModel { VncPort = text };

        Assert.Equal(expected, editor.ParseVncPort());
    }

    [Theory]
    [InlineData("0")]
    [InlineData("65536")]
    [InlineData("-1")]
    [InlineData("59O0")]
    public void Host_editor_rejects_an_invalid_vnc_port(string text)
    {
        var editor = new HostEditorViewModel
        {
            IpAddress = "10.0.9.51",
            Username = "fapd",
            Password = "x",
            SharePath = "fapd",
            VncPort = text
        };

        Assert.False(editor.TryValidate(out var error));
        Assert.Contains("VNC port", error);
    }

    [Fact]
    public void Host_editor_accepts_an_empty_vnc_port()
    {
        var editor = new HostEditorViewModel
        {
            IpAddress = "10.0.9.51",
            Username = "fapd",
            Password = "x",
            SharePath = "fapd",
            VncPort = string.Empty
        };

        Assert.True(editor.TryValidate(out _));
    }
}
