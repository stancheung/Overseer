using System.Text.Json;

namespace SmbFleetBrowser.Data;

/// <summary>Small app-level options persisted next to hosts.db.</summary>
public sealed class ViewerSettings
{
    public bool UseExternalVncViewer { get; set; }

    /// <summary>When true, the built-in VNC viewer reinstalls system-shortcut capture on connect while its window is foreground.</summary>
    public bool SendSystemShortcuts { get; set; }

    private static string GetPath() => Path.Combine(DatabasePaths.GetDatabaseDirectory(), "settings.json");

    public static ViewerSettings Load()
    {
        try
        {
            var json = File.ReadAllText(GetPath());
            return JsonSerializer.Deserialize<ViewerSettings>(json) ?? new ViewerSettings();
        }
        catch (FileNotFoundException)
        {
            return new ViewerSettings();
        }
        catch (Exception)
        {
            return new ViewerSettings();
        }
    }

    public void Save()
    {
        File.WriteAllText(GetPath(), JsonSerializer.Serialize(this));
    }
}
