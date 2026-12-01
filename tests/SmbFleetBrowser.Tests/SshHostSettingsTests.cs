using Microsoft.Data.Sqlite;
using SmbFleetBrowser.Data;
using SmbFleetBrowser.Models;
using SmbFleetBrowser.Services;
using SmbFleetBrowser.ViewModels;
using Xunit;

namespace SmbFleetBrowser.Tests;

public class SshHostSettingsTests
{
    private static HostRepository CreateRepository(string path) =>
        new(path, new PlainTextPasswordProtector());

    [Fact]
    public void Repository_persists_ssh_fields()
    {
        var path = Path.Combine(Path.GetTempPath(), $"overseer-ssh-{Guid.NewGuid():N}.db");
        try
        {
            var repository = CreateRepository(path);
            var id = repository.Insert(new HostUpsert
            {
                IpAddress = "10.0.9.40",
                Username = "smb",
                Password = "smb-pass",
                SharePath = "Data",
                SshPort = 2222,
                SshUsername = "sshuser",
                SshPassword = "ssh-pass",
                SftpHomePath = "/srv"
            });

            var record = repository.GetById(id);
            Assert.NotNull(record);
            Assert.Equal(2222, record!.SshPort);
            Assert.Equal("sshuser", record.SshUsername);
            Assert.Equal("ssh-pass", record.SshPassword);
            Assert.Equal("/srv", record.SftpHomePath);
            Assert.Equal(2222, record.EffectiveSshPort);
            Assert.Equal("sshuser", record.EffectiveSshUsername);
            Assert.Equal("ssh-pass", record.EffectiveSshPassword);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Effective_ssh_credentials_fall_back_to_smb()
    {
        var record = new HostRecord
        {
            Id = 1,
            IpAddress = "10.0.0.1",
            Username = "smbuser",
            Password = "smbpass",
            SharePath = "",
            CreatedAt = DateTimeOffset.UtcNow
        };

        Assert.Equal(22, record.EffectiveSshPort);
        Assert.Equal("smbuser", record.EffectiveSshUsername);
        Assert.Equal("smbpass", record.EffectiveSshPassword);
    }

    [Fact]
    public void Editor_validates_ssh_port()
    {
        var editor = new HostEditorViewModel
        {
            IpAddress = "10.0.0.1",
            Username = "u",
            Password = "p",
            SshPort = "not-a-port"
        };

        Assert.False(editor.TryValidate(out var error));
        Assert.Contains("SSH port", error);
    }

    [Fact]
    public void Import_reads_ssh_columns_from_header()
    {
        const string csv =
            """
            ip,username,password,ssh_port,ssh_username,ssh_password,sftp_home_path
            10.0.9.41,user1,pass1,2222,root,sshpass,/opt
            """;

        var hosts = CsvHostImporter.Parse(csv);
        Assert.Equal(2222, hosts[0].SshPort);
        Assert.Equal("root", hosts[0].SshUsername);
        Assert.Equal("sshpass", hosts[0].SshPassword);
        Assert.Equal("/opt", hosts[0].SftpHomePath);
    }

    [Fact]
    public void Legacy_database_gains_ssh_columns_on_open()
    {
        var path = Path.Combine(Path.GetTempPath(), $"overseer-legacy-{Guid.NewGuid():N}.db");
        try
        {
            using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path }.ConnectionString))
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
                        CreatedAt TEXT NOT NULL,
                        VncPort INTEGER,
                        VncPasswordBlob BLOB
                    );
                    INSERT INTO Hosts (IpAddress, Username, PasswordBlob, SharePath, CreatedAt)
                    VALUES ('10.0.0.55', 'u', X'70617373', 'Data', '2024-01-01T00:00:00.0000000+00:00');
                    """;
                command.ExecuteNonQuery();
            }

            var repository = CreateRepository(path);
            var hosts = repository.GetAll();
            Assert.Single(hosts);
            Assert.Null(hosts[0].SshPort);
            Assert.Equal(22, hosts[0].EffectiveSshPort);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
