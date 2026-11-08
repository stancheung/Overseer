using System.Diagnostics;
using SmbFleetBrowser.Models;

namespace SmbFleetBrowser.Services;

/// <summary>Launches the locally installed UltraVNC viewer instead of the built-in RFB client.</summary>
public static class UltraVncLauncher
{
    /// <summary>Backwards-compatible: when the built-in viewer falls back it keeps the legacy behaviour.</summary>
    public static string? FindVncViewer()
    {
        foreach (var root in new[]
                 {
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
                 })
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                continue;
            }

            var candidate = Path.Combine(root, "uvnc bvba", "UltraVNC", "vncviewer.exe");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    public static void Launch(string exePath, HostRecord record)
    {
        var psi = new ProcessStartInfo(exePath)
        {
            UseShellExecute = false
        };
        psi.ArgumentList.Add("-connect");
        psi.ArgumentList.Add($"{record.IpAddress}::{record.EffectiveVncPort}");

        if (!string.IsNullOrEmpty(record.VncPassword))
        {
            psi.ArgumentList.Add("-password");
            psi.ArgumentList.Add(record.VncPassword);
        }

        psi.ArgumentList.Add("-autoscaling");

        Process.Start(psi);
    }
}
