namespace SmbFleetBrowser.Services;

public static class UncPathBuilder
{
    public readonly record struct ParsedUnc(string Server, string? ShareName, string RelativePath);

    /// <summary>Parses a stored host share path. Empty share means browse all shares on the server.</summary>
    public static (string ShareName, string RelativePath) ParseSharePath(string sharePath)
    {
        var normalized = sharePath.Trim().Trim('\\', '/');
        if (string.IsNullOrEmpty(normalized))
        {
            return (string.Empty, string.Empty);
        }

        var parts = normalized.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        var shareName = parts[0];
        var relative = parts.Length > 1 ? string.Join('\\', parts.Skip(1)) : string.Empty;
        return (shareName, relative);
    }

    public static string BuildUncRoot(string ipAddress, string shareName) =>
        $@"\\{ipAddress.Trim()}\{shareName.Trim()}";

    public static string BuildServerUnc(string ipAddress) => $@"\\{ipAddress.Trim()}";

    public static string CombineUnc(string uncRoot, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return uncRoot;
        }

        return Path.Combine(uncRoot, relativePath.Replace('/', '\\'));
    }

    /// <summary>Joins a folder UNC path with a local file path's file name.</summary>
    public static string CombineFile(string directoryUncPath, string localFilePath)
    {
        var fileName = Path.GetFileName(localFilePath);
        if (string.IsNullOrWhiteSpace(fileName))
        {
            throw new ArgumentException("A local file path is required.", nameof(localFilePath));
        }

        return Path.Combine(directoryUncPath, fileName);
    }

  /// <summary>Local folder path for a downloaded file (same base name as the remote file).</summary>
    public static string CombineDownloadFile(string localDestinationDirectory, string remoteFileUnc)
    {
        var fileName = ExtractUncLeafName(remoteFileUnc);
        if (string.IsNullOrWhiteSpace(fileName))
        {
            throw new ArgumentException("A remote file UNC is required.", nameof(remoteFileUnc));
        }

        return Path.Combine(localDestinationDirectory, fileName);
    }

    /// <summary>Local folder path when mirroring a remote directory under its own name.</summary>
    public static string CombineDownloadDirectory(string localDestinationDirectory, string remoteDirectoryUnc)
    {
        var dirName = ExtractUncLeafName(remoteDirectoryUnc);
        if (string.IsNullOrWhiteSpace(dirName))
        {
            throw new ArgumentException("A remote directory UNC is required.", nameof(remoteDirectoryUnc));
        }

        return Path.Combine(localDestinationDirectory, dirName);
    }

    private static string ExtractUncLeafName(string uncPath)
    {
        var normalized = uncPath.Trim().TrimEnd('\\', '/');
        var index = normalized.LastIndexOf('\\');
        if (index < 0)
        {
            index = normalized.LastIndexOf('/');
        }

        return index >= 0 && index < normalized.Length - 1
            ? normalized[(index + 1)..]
            : normalized;
    }

    public static string NormalizeUnc(string uncPath) =>
        uncPath.Trim().TrimEnd('\\');

    public static bool TryParseUnc(string uncPath, out ParsedUnc parsed)
    {
        parsed = default;
        var trimmed = uncPath.Trim();
        if (!trimmed.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return false;
        }

        var withoutPrefix = trimmed[2..].TrimStart('\\').TrimEnd('\\');
        if (string.IsNullOrEmpty(withoutPrefix))
        {
            return false;
        }

        var segments = withoutPrefix.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            return false;
        }

        var server = segments[0];
        if (segments.Length == 1)
        {
            parsed = new ParsedUnc(server, null, string.Empty);
            return true;
        }

        var share = segments[1];
        var relative = segments.Length > 2 ? string.Join('\\', segments.Skip(2)) : string.Empty;
        parsed = new ParsedUnc(server, share, relative);
        return true;
    }

    public static bool IsServerUnc(string uncPath)
    {
        if (!TryParseUnc(uncPath, out var parsed))
        {
            return false;
        }

        return parsed.ShareName is null;
    }

    public static bool IsShareRootUnc(string uncPath)
    {
        if (!TryParseUnc(uncPath, out var parsed))
        {
            return false;
        }

        return parsed.ShareName is not null && string.IsNullOrEmpty(parsed.RelativePath);
    }

    public static string? GetParentUnc(string uncPath)
    {
        if (!TryParseUnc(uncPath, out var parsed))
        {
            return null;
        }

        if (parsed.ShareName is null)
        {
            return null;
        }

        if (string.IsNullOrEmpty(parsed.RelativePath))
        {
            return BuildServerUnc(parsed.Server);
        }

        var parentRelative = Path.GetDirectoryName(parsed.RelativePath.Replace('/', '\\'));
        if (string.IsNullOrEmpty(parentRelative))
        {
            return BuildUncRoot(parsed.Server, parsed.ShareName);
        }

        return CombineUnc(BuildUncRoot(parsed.Server, parsed.ShareName), parentRelative);
    }

    public static bool PathsEqual(string? a, string? b)
    {
        if (a is null || b is null)
        {
            return false;
        }

        return string.Equals(NormalizeUnc(a), NormalizeUnc(b), StringComparison.OrdinalIgnoreCase);
    }
}
