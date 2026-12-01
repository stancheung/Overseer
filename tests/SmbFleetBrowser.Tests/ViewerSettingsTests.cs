using SmbFleetBrowser.Data;
using Xunit;

namespace SmbFleetBrowser.Tests;

public class ViewerSettingsTests
{
    [Fact]
    public void Settings_round_trip_through_the_persistence_path()
    {
        using var temp = new TempSettingsFile();

        new ViewerSettings { UseExternalVncViewer = true, SendSystemShortcuts = true }.Save(temp.Path);

        var loaded = ViewerSettings.Load(temp.Path);

        Assert.True(loaded.UseExternalVncViewer);
        Assert.True(loaded.SendSystemShortcuts);
    }

    [Fact]
    public void Missing_settings_file_falls_back_to_defaults()
    {
        using var temp = new TempSettingsFile();

        var loaded = ViewerSettings.Load(temp.Path);

        Assert.False(loaded.UseExternalVncViewer);
        Assert.False(loaded.SendSystemShortcuts);
    }

    [Fact]
    public void Corrupt_settings_file_falls_back_to_defaults()
    {
        using var temp = new TempSettingsFile();
        File.WriteAllText(temp.Path, "{ not json");

        var loaded = ViewerSettings.Load(temp.Path);

        Assert.False(loaded.UseExternalVncViewer);
    }

    private sealed class TempSettingsFile : IDisposable
    {
        private readonly string _directory =
            System.IO.Path.Combine(System.IO.Path.GetTempPath(), "SmbFleetBrowser.Tests", Guid.NewGuid().ToString("N"));

        public TempSettingsFile() => Directory.CreateDirectory(_directory);

        public string Path => System.IO.Path.Combine(_directory, "settings.json");

        public void Dispose()
        {
            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (IOException)
            {
                // Best-effort cleanup.
            }
        }
    }
}
