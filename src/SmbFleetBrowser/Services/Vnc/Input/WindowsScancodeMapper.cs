namespace SmbFleetBrowser.Services.Vnc.Input;

public static class WindowsScancodeMapper
{
    private const uint VkPause = 0x13;
    private const uint VkNumLock = 0x90;
    private const uint VkSnapshot = 0x2c;

    /// <summary>Maps a low-level hook struct to an XT set-1 scancode, or null when there is no physical key.</summary>
    public static uint? ToXtScancode(uint vkCode, uint scanCode, bool extended)
    {
        if (vkCode == VkPause)
        {
            return 0xc6;
        }

        if (vkCode == VkNumLock)
        {
            return 0x45;
        }

        if (vkCode == VkSnapshot)
        {
            return 0x54;
        }

        var scan = scanCode & 0x7f;
        if (scan == 0)
        {
            return null;
        }

        return extended ? scan | 0x80u : scan;
    }
}
