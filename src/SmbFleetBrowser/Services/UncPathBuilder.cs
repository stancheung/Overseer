namespace SmbFleetBrowser.Services;

public static class UncPathBuilder
{
    public static (string ShareName, string RelativePath) ParseSharePath(string sharePath)
    {
        var normalized = sharePath.Trim().Trim('\\', '/');
        if (string.IsNullOrEmpty(normalized))
        {
            throw new ArgumentException("Share path is required.", nameof(sharePath));
        }

        var parts = normalized.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        var shareName = parts[0];
        var relative = parts.Length > 1 ? string.Join('\\', parts.Skip(1)) : string.Empty;
        return (shareName, relative);
    }

    public static string BuildUncRoot(string ipAddress, string shareName) =>
        $@"\\{ipAddress.Trim()}\{shareName.Trim()}";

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
}
