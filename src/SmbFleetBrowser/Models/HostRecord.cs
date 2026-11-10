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

    public DateTimeOffset CreatedAt { get; init; }

    public int EffectiveVncPort => VncPort is > 0 and <= 65535 ? VncPort.Value : DefaultVncPort;

    public const int DefaultVncPort = 5900;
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
}
