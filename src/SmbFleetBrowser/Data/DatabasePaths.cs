namespace SmbFleetBrowser.Data;

public static class DatabasePaths
{
    public static string GetDatabaseDirectory()
    {
        var baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var dir = Path.Combine(baseDir, "SmbFleetBrowser");
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static string GetDatabasePath() => Path.Combine(GetDatabaseDirectory(), "hosts.db");
}
