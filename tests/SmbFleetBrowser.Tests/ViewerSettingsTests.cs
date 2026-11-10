using System.Text.Json;
using SmbFleetBrowser.Data;
using Xunit;

namespace SmbFleetBrowser.Tests;

public class ViewerSettingsTests
{
    [Fact]
    public void Send_system_shortcuts_round_trips_in_settings_json()
    {
        var json = JsonSerializer.Serialize(new ViewerSettings { SendSystemShortcuts = true });
        var loaded = JsonSerializer.Deserialize<ViewerSettings>(json);

        Assert.NotNull(loaded);
        Assert.True(loaded.SendSystemShortcuts);
    }
}
