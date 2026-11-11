namespace SmbFleetBrowser.Services.Vnc.Input;

internal sealed class NoOpKeyboardCapture : IVncKeyboardCapture
{
    public bool IsSupported => false;

    public bool IsActive => false;

#pragma warning disable CS0067
    public event Action<uint, bool>? KeyCaptured;

    public event Action? ReleaseCaptureRequested;
#pragma warning restore CS0067

    public void SetTargetWindow(IntPtr hwndRoot)
    {
    }

    public bool Start() => false;

    public void Stop()
    {
    }

    public void Dispose()
    {
    }
}
