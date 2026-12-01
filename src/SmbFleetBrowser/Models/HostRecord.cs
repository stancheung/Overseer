namespace SmbFleetBrowser.Models;

public sealed class HostRecord
{
    public long Id { get; init; }
    public required string IpAddress { get; init; }
    public required string Username { get; init; }
    public required string Password { get; init; }
    public required string SharePath { get; init; }
    public string? DisplayName { get; init; }
    public string? Domain { get; init; }

    /// <summary>VNC (RFB) port for remote desktop access; 5900 when not set.</summary>
    public int? VncPort { get; init; }

    /// <summary>VNC password, or null when the server uses no authentication.</summary>
    public string? VncPassword { get; init; }

    /// <summary>SSH port; 22 when not set.</summary>
    public int? SshPort { get; init; }

    /// <summary>SSH username override; falls back to <see cref="Username"/> when empty.</summary>
    public string? SshUsername { get; init; }

    /// <summary>SSH password override; falls back to <see cref="Password"/> when empty.</summary>
    public string? SshPassword { get; init; }

    /// <summary>Optional starting directory for SFTP browsing.</summary>
    public string? SftpHomePath { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public int EffectiveVncPort => VncPort is > 0 and <= 65535 ? VncPort.Value : DefaultVncPort;

    public int EffectiveSshPort => SshPort is > 0 and <= 65535 ? SshPort.Value : DefaultSshPort;

    public string EffectiveSshUsername =>
        string.IsNullOrWhiteSpace(SshUsername) ? Username : SshUsername.Trim();

    public string EffectiveSshPassword =>
        string.IsNullOrEmpty(SshPassword) ? Password : SshPassword;

    public const int DefaultVncPort = 5900;
    public const int DefaultSshPort = 22;
}

public sealed class HostUpsert
{
    public required string IpAddress { get; init; }
    public required string Username { get; init; }
    public required string Password { get; init; }
    public required string SharePath { get; init; }
    public string? DisplayName { get; init; }
    public string? Domain { get; init; }
    public int? VncPort { get; init; }
    public string? VncPassword { get; init; }
    public int? SshPort { get; init; }
    public string? SshUsername { get; init; }
    public string? SshPassword { get; init; }
    public string? SftpHomePath { get; init; }
}
