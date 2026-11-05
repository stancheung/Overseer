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
            SELECT Id, IpAddress, Username, PasswordBlob, SharePath, DisplayName, Domain, CreatedAt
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
            SELECT Id, IpAddress, Username, PasswordBlob, SharePath, DisplayName, Domain, CreatedAt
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
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            INSERT INTO Hosts (IpAddress, Username, PasswordBlob, SharePath, DisplayName, Domain, CreatedAt)
            VALUES ($ip, $user, $pass, $share, $display, $domain, $created);
            SELECT last_insert_rowid();
            """;
        BindUpsert(command, host);
        command.Parameters.AddWithValue("$created", DateTimeOffset.UtcNow.ToString("O"));
        return (long)(command.ExecuteScalar() ?? 0L);
    }

    public void Update(long id, HostUpsert host)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            UPDATE Hosts
            SET IpAddress = $ip,
                Username = $user,
                PasswordBlob = $pass,
                SharePath = $share,
                DisplayName = $display,
                Domain = $domain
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

    public int ImportMany(IEnumerable<HostUpsert> hosts)
    {
        var count = 0;
        foreach (var host in hosts)
        {
            Insert(host);
            count++;
        }

        return count;
    }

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
                CreatedAt TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_Hosts_IpAddress ON Hosts(IpAddress);
            """;
        command.ExecuteNonQuery();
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
            CreatedAt = DateTimeOffset.Parse(reader.GetString(7), null, System.Globalization.DateTimeStyles.RoundtripKind)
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
    }
}
