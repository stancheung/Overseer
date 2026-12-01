using Microsoft.Data.Sqlite;
using SmbFleetBrowser.Models;
using SmbFleetBrowser.Services;

namespace SmbFleetBrowser.Data;

public sealed class HostRepository
{
    private readonly string _connectionString;
    private readonly IPasswordProtector _passwordProtector;

    public HostRepository(string databasePath, IPasswordProtector passwordProtector)
    {
        _connectionString = new SqliteConnectionStringBuilder { DataSource = databasePath }.ConnectionString;
        _passwordProtector = passwordProtector;
        EnsureSchema();
    }

    public IReadOnlyList<HostRecord> GetAll()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT Id, IpAddress, Username, PasswordBlob, SharePath, DisplayName, Domain, CreatedAt,
                   VncPort, VncPasswordBlob, SshPort, SshUsername, SshPasswordBlob, SftpHomePath
            FROM Hosts
            ORDER BY IpAddress;
            """;

        var list = new List<HostRecord>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            list.Add(ReadHost(reader));
        }

        return list;
    }

    public HostRecord? GetById(long id)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT Id, IpAddress, Username, PasswordBlob, SharePath, DisplayName, Domain, CreatedAt,
                   VncPort, VncPasswordBlob, SshPort, SshUsername, SshPasswordBlob, SftpHomePath
            FROM Hosts
            WHERE Id = $id;
            """;
        command.Parameters.AddWithValue("$id", id);

        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadHost(reader) : null;
    }

    public long Insert(HostUpsert host)
    {
        using var connection = Open();
        return Insert(connection, host, transaction: null);
    }

    private long Insert(SqliteConnection connection, HostUpsert host, SqliteTransaction? transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            """
            INSERT INTO Hosts (
                IpAddress, Username, PasswordBlob, SharePath, DisplayName, Domain, CreatedAt,
                VncPort, VncPasswordBlob, SshPort, SshUsername, SshPasswordBlob, SftpHomePath)
            VALUES (
                $ip, $user, $pass, $share, $display, $domain, $created,
                $vncport, $vncpass, $sshport, $sshuser, $sshpass, $sftphome);
            SELECT last_insert_rowid();
            """;
        BindUpsert(command, host);
        command.Parameters.AddWithValue("$created", DateTimeOffset.UtcNow.ToString("O"));
        return (long)(command.ExecuteScalar() ?? 0L);
    }

    public void Update(long id, HostUpsert host)
    {
        using var connection = Open();
        Update(connection, id, host, transaction: null);
    }

    private void Update(SqliteConnection connection, long id, HostUpsert host, SqliteTransaction? transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            """
            UPDATE Hosts
            SET IpAddress = $ip,
                Username = $user,
                PasswordBlob = $pass,
                SharePath = $share,
                DisplayName = $display,
                Domain = $domain,
                VncPort = $vncport,
                VncPasswordBlob = $vncpass,
                SshPort = $sshport,
                SshUsername = $sshuser,
                SshPasswordBlob = $sshpass,
                SftpHomePath = $sftphome
            WHERE Id = $id;
            """;
        command.Parameters.AddWithValue("$id", id);
        BindUpsert(command, host);
        command.ExecuteNonQuery();
    }

    public void Delete(long id)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM Hosts WHERE Id = $id;";
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    /// <summary>
    /// Imports hosts, refreshing the row that already uses the same IP instead of adding a duplicate.
    /// Values the CSV leaves out keep what is stored, so a re-import can add SSH settings without
    /// wiping hand-edited display names, domains or the existing credentials.
    /// </summary>
    public ImportResult ImportMany(IEnumerable<HostUpsert> hosts)
    {
        var inserted = 0;
        var updated = 0;
        using var connection = Open();
        using var transaction = connection.BeginTransaction();

        foreach (var host in hosts)
        {
            var existing = FindByIp(connection, host.IpAddress.Trim(), transaction);
            if (existing is null)
            {
                Insert(connection, host, transaction);
                inserted++;
                continue;
            }

            Update(connection, existing.Id, Merge(existing, host), transaction);
            updated++;
        }

        transaction.Commit();
        return new ImportResult(inserted, updated);
    }

    private HostRecord? FindByIp(SqliteConnection connection, string ipAddress, SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            """
            SELECT Id, IpAddress, Username, PasswordBlob, SharePath, DisplayName, Domain, CreatedAt,
                   VncPort, VncPasswordBlob, SshPort, SshUsername, SshPasswordBlob, SftpHomePath
            FROM Hosts
            WHERE IpAddress = $ip
            ORDER BY Id
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$ip", ipAddress);

        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadHost(reader) : null;
    }

    private static HostUpsert Merge(HostRecord existing, HostUpsert incoming) => new()
    {
        IpAddress = incoming.IpAddress.Trim(),
        Username = incoming.Username.Trim(),
        Password = string.IsNullOrEmpty(incoming.Password) ? existing.Password : incoming.Password,
        SharePath = incoming.SharePath.Trim(),
        DisplayName = incoming.DisplayName ?? existing.DisplayName,
        Domain = incoming.Domain ?? existing.Domain,
        VncPort = incoming.VncPort ?? existing.VncPort,
        VncPassword = string.IsNullOrWhiteSpace(incoming.VncPassword) ? existing.VncPassword : incoming.VncPassword,
        SshPort = incoming.SshPort ?? existing.SshPort,
        SshUsername = incoming.SshUsername ?? existing.SshUsername,
        SshPassword = string.IsNullOrEmpty(incoming.SshPassword) ? existing.SshPassword : incoming.SshPassword,
        SftpHomePath = incoming.SftpHomePath ?? existing.SftpHomePath
    };

    private void EnsureSchema()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            CREATE TABLE IF NOT EXISTS Hosts (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                IpAddress TEXT NOT NULL,
                Username TEXT NOT NULL,
                PasswordBlob BLOB NOT NULL,
                SharePath TEXT NOT NULL,
                DisplayName TEXT,
                Domain TEXT,
                CreatedAt TEXT NOT NULL,
                VncPort INTEGER,
                VncPasswordBlob BLOB,
                SshPort INTEGER,
                SshUsername TEXT,
                SshPasswordBlob BLOB,
                SftpHomePath TEXT
            );
            CREATE INDEX IF NOT EXISTS IX_Hosts_IpAddress ON Hosts(IpAddress);
            """;
        command.ExecuteNonQuery();

        // Databases created by older builds get new columns added in place.
        EnsureColumn(connection, "VncPort", "INTEGER");
        EnsureColumn(connection, "VncPasswordBlob", "BLOB");
        EnsureColumn(connection, "SshPort", "INTEGER");
        EnsureColumn(connection, "SshUsername", "TEXT");
        EnsureColumn(connection, "SshPasswordBlob", "BLOB");
        EnsureColumn(connection, "SftpHomePath", "TEXT");
    }

    private static void EnsureColumn(SqliteConnection connection, string columnName, string columnType)
    {
        using var info = connection.CreateCommand();
        info.CommandText = "PRAGMA table_info(Hosts);";

        using (var reader = info.ExecuteReader())
        {
            while (reader.Read())
            {
                if (string.Equals(reader.GetString(1), columnName, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }
        }

        using var alter = connection.CreateCommand();
        alter.CommandText = $"ALTER TABLE Hosts ADD COLUMN {columnName} {columnType};";
        alter.ExecuteNonQuery();
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    private HostRecord ReadHost(SqliteDataReader reader)
    {
        var passwordBlob = (byte[])reader.GetValue(3);
        return new HostRecord
        {
            Id = reader.GetInt64(0),
            IpAddress = reader.GetString(1),
            Username = reader.GetString(2),
            Password = _passwordProtector.Unprotect(passwordBlob),
            SharePath = reader.GetString(4),
            DisplayName = reader.IsDBNull(5) ? null : reader.GetString(5),
            Domain = reader.IsDBNull(6) ? null : reader.GetString(6),
            CreatedAt = DateTimeOffset.Parse(reader.GetString(7), null, System.Globalization.DateTimeStyles.RoundtripKind),
            VncPort = reader.IsDBNull(8) ? null : reader.GetInt32(8),
            VncPassword = reader.IsDBNull(9) ? null : _passwordProtector.Unprotect((byte[])reader.GetValue(9)),
            SshPort = reader.IsDBNull(10) ? null : reader.GetInt32(10),
            SshUsername = reader.IsDBNull(11) ? null : reader.GetString(11),
            SshPassword = reader.IsDBNull(12) ? null : _passwordProtector.Unprotect((byte[])reader.GetValue(12)),
            SftpHomePath = reader.IsDBNull(13) ? null : reader.GetString(13)
        };
    }

    private void BindUpsert(SqliteCommand command, HostUpsert host)
    {
        command.Parameters.AddWithValue("$ip", host.IpAddress.Trim());
        command.Parameters.AddWithValue("$user", host.Username.Trim());
        command.Parameters.AddWithValue("$pass", _passwordProtector.Protect(host.Password));
        command.Parameters.AddWithValue("$share", host.SharePath.Trim());
        command.Parameters.AddWithValue("$display", (object?)host.DisplayName ?? DBNull.Value);
        command.Parameters.AddWithValue("$domain", (object?)host.Domain ?? DBNull.Value);
        command.Parameters.AddWithValue("$vncport", (object?)host.VncPort ?? DBNull.Value);
        command.Parameters.AddWithValue(
            "$vncpass",
            string.IsNullOrWhiteSpace(host.VncPassword)
                ? DBNull.Value
                : _passwordProtector.Protect(host.VncPassword));
        command.Parameters.AddWithValue("$sshport", (object?)host.SshPort ?? DBNull.Value);
        command.Parameters.AddWithValue(
            "$sshuser",
            string.IsNullOrWhiteSpace(host.SshUsername) ? DBNull.Value : host.SshUsername.Trim());
        command.Parameters.AddWithValue(
            "$sshpass",
            string.IsNullOrEmpty(host.SshPassword)
                ? DBNull.Value
                : _passwordProtector.Protect(host.SshPassword));
        command.Parameters.AddWithValue(
            "$sftphome",
            string.IsNullOrWhiteSpace(host.SftpHomePath) ? DBNull.Value : host.SftpHomePath.Trim());
    }
}
