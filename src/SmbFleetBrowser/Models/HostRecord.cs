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
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed class HostUpsert
{
    public required string IpAddress { get; init; }
    public required string Username { get; init; }
    public required string Password { get; init; }
    public required string SharePath { get; init; }
    public string? DisplayName { get; init; }
    public string? Domain { get; init; }
}
