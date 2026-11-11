namespace SmbFleetBrowser.Models;

public sealed class SmbFileEntry
{
    public required string Name { get; init; }
    public required string FullPath { get; init; }
    public bool IsDirectory { get; init; }
    public bool IsShare { get; init; }
    public long? SizeBytes { get; init; }
    public DateTimeOffset? ModifiedUtc { get; init; }
}
