namespace Overseer.Data;

public static class DatabasePaths
{
    public static string GetDatabaseDirectory()
    {
        var baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var dir = Path.Combine(baseDir, "Overseer");
        Directory.CreateDirectory(dir);

        // Carry forward databases from the previous product name when Overseer is empty.
        MigrateFromLegacyFolder(baseDir, dir);
        return dir;
    }

    public static string GetDatabasePath() => Path.Combine(GetDatabaseDirectory(), "hosts.db");

    private static void MigrateFromLegacyFolder(string baseDir, string newDir)
    {
        // Folder name from the previous product. Leave it unchanged so existing installs are still found.
        var legacyDir = Path.Combine(baseDir, "SmbFleetBrowser");
        if (!Directory.Exists(legacyDir))
        {
            return;
        }

        TryCopyIfMissing(Path.Combine(legacyDir, "hosts.db"), Path.Combine(newDir, "hosts.db"));
        TryCopyIfMissing(Path.Combine(legacyDir, "settings.json"), Path.Combine(newDir, "settings.json"));
    }

    private static void TryCopyIfMissing(string source, string destination)
    {
        if (!File.Exists(source) || File.Exists(destination))
        {
            return;
        }

        try
        {
            File.Copy(source, destination);
        }
        catch
        {
            // Leaving the new folder empty is preferable to failing startup.
        }
    }
}
