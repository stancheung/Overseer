using System.Diagnostics;
using System.Runtime.Versioning;

namespace SmbFleetBrowser.Services;

[SupportedOSPlatform("windows")]
public static class ExplorerLauncher
{
    public static void OpenUnc(string uncPath, out string? error)
    {
        error = null;
        var normalized = UncPathBuilder.NormalizeUnc(uncPath);

        if (!UncPathBuilder.IsServerUnc(normalized) && !Directory.Exists(normalized))
        {
            error =
                "Windows Explorer could not open this path with the app's SMB session. You may see a credential prompt from Explorer, or access may be denied.";
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = normalized,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            error = $"Could not start Explorer for {normalized}: {ex.Message}";
        }
    }
}
