namespace SmbFleetBrowser.Models;

/// <summary>
/// A small text file read from a share, plus the encoding details needed to write it back byte-compatible.
/// </summary>
public sealed class RemoteTextDocument
{
    public required string FullPath { get; init; }
    public required string Text { get; init; }

    /// <summary>One of <c>utf-8</c>, <c>utf-16-le</c>, <c>utf-16-be</c>, <c>iso-8859-1</c>.</summary>
    public required string EncodingName { get; init; }

    public bool HasBom { get; init; }

    /// <summary>The dominant line ending in the file: <c>\r\n</c>, <c>\n</c> or <c>\r</c>.</summary>
    public required string LineEnding { get; init; }

    public long SizeBytes { get; init; }
    public DateTimeOffset? ModifiedUtc { get; init; }

    public string FileName => Path.GetFileName(FullPath);

    public string EncodingDisplay => EncodingName.ToUpperInvariant() + (HasBom ? " + BOM" : string.Empty);

    public string LineEndingDisplay => LineEnding switch
    {
        "\r\n" => "CRLF",
        "\n" => "LF",
        "\r" => "CR",
        _ => "?"
    };
}
