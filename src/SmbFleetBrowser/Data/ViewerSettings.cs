using System.Text.Json;
using System.Text.Json.Serialization;
using SmbFleetBrowser.Models;

namespace SmbFleetBrowser.Data;

/// <summary>Small app-level options persisted next to hosts.db.</summary>
public sealed class ViewerSettings
{
    public bool UseExternalVncViewer { get; set; }

    /// <summary>When true, the built-in VNC viewer reinstalls system-shortcut capture on connect while its window is foreground.</summary>
    public bool SendSystemShortcuts { get; set; }

    /// <summary>Preferred file browser protocol (SMB or SFTP).</summary>
    public BrowseProtocol FileProtocol { get; set; } = BrowseProtocol.Smb;

    public static ViewerSettings Load() => Load(GetPath());

    public void Save() => Save(GetPath());

    internal static string GetPath() => Path.Combine(DatabasePaths.GetDatabaseDirectory(), "settings.json");

    internal static ViewerSettings Load(string path)
    {
        try
        {
            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize(json, ViewerSettingsJsonContext.Default.ViewerSettings)
                   ?? new ViewerSettings();
        }
        catch (Exception)
        {
            // Missing or corrupt settings are not fatal: fall back to defaults.
            return new ViewerSettings();
        }
    }

    internal void Save(string path) =>
        File.WriteAllText(path, JsonSerializer.Serialize(this, ViewerSettingsJsonContext.Default.ViewerSettings));
}

/// <summary>
/// Compile-time JSON contract. Native AOT/trimming disable reflection-based serialization,
/// so ViewerSettings must be serialized through generated metadata rather than JsonSerializer's
/// reflection fallback (which throws InvalidOperationException in a published AOT build).
/// </summary>
[JsonSerializable(typeof(ViewerSettings))]
internal sealed partial class ViewerSettingsJsonContext : JsonSerializerContext;
