namespace SmbFleetBrowser.Services;

/// <summary>POSIX-style path helpers for SFTP browsing.</summary>
public static class SftpPathBuilder
{
    public static string Normalize(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return "/";
        }

        var trimmed = path.Trim().Replace('\\', '/');
        if (trimmed.Length == 0)
        {
            return "/";
        }

        if (!trimmed.StartsWith('/'))
        {
            trimmed = "/" + trimmed;
        }

        var parts = trimmed.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var stack = new List<string>(parts.Length);
        foreach (var part in parts)
        {
            if (part is "." )
            {
                continue;
            }

            if (part is "..")
            {
                if (stack.Count > 0)
                {
                    stack.RemoveAt(stack.Count - 1);
                }

                continue;
            }

            stack.Add(part);
        }

        return stack.Count == 0 ? "/" : "/" + string.Join('/', stack);
    }

    public static string Combine(string parent, string child)
    {
        if (string.IsNullOrWhiteSpace(child))
        {
            return Normalize(parent);
        }

        if (child.StartsWith('/'))
        {
            return Normalize(child);
        }

        var basePath = Normalize(parent).TrimEnd('/');
        return Normalize(basePath + "/" + child.Trim().Replace('\\', '/'));
    }

    public static string GetParent(string path)
    {
        var normalized = Normalize(path);
        if (normalized is "/")
        {
            return "/";
        }

        var slash = normalized.LastIndexOf('/');
        return slash <= 0 ? "/" : normalized[..slash];
    }

    public static string GetFileName(string path)
    {
        var normalized = Normalize(path);
        if (normalized is "/")
        {
            return "/";
        }

        var slash = normalized.LastIndexOf('/');
        return slash < 0 ? normalized : normalized[(slash + 1)..];
    }

    public static string CombineDownloadFile(string localDirectory, string remoteFilePath)
        => Path.Combine(localDirectory, GetFileName(remoteFilePath));

    public static string CombineDownloadDirectory(string localDirectory, string remoteDirectoryPath)
        => Path.Combine(localDirectory, GetFileName(remoteDirectoryPath));

    public static bool PathsEqual(string left, string right)
        => string.Equals(Normalize(left), Normalize(right), StringComparison.Ordinal);
}
