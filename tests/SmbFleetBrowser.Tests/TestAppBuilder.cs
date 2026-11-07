using Avalonia;
using Avalonia.Headless;

namespace SmbFleetBrowser.Tests;

/// <summary>
/// Headless Avalonia host for the window-level tests: Skia drawing without a real desktop, and no App startup side
/// effects (the real App would open the SQLite host repository).
/// </summary>
public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<Application>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
