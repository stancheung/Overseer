namespace SmbFleetBrowser.Services.Vnc.Input;

public interface IVncKeyboardCapture : IDisposable
{
    bool IsSupported { get; }

    bool IsActive { get; }

    event Action<uint, bool>? KeyCaptured;

    /// <summary>Raised when Ctrl+Alt+Shift+Esc is pressed (never swallowed by the hook).</summary>
    event Action? ReleaseCaptureRequested;

    void SetTargetWindow(IntPtr hwndRoot);

    bool Start();

    void Stop();
}

public static class VncKeyboardCapture
{
    public static IVncKeyboardCapture Create() =>
        OperatingSystem.IsWindows()
            ? new WindowsKeyboardCapture()
            : new NoOpKeyboardCapture();
}
