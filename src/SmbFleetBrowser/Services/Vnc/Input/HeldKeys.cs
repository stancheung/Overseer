namespace SmbFleetBrowser.Services.Vnc.Input;

/// <summary>
/// Scancodes whose key-down was swallowed; the matching key-up is swallowed unconditionally
/// regardless of modifier state in between.
/// </summary>
public sealed class HeldKeys
{
    private readonly HashSet<uint> _held = [];

    public void Clear() => _held.Clear();

    public bool Contains(uint scancode) => _held.Contains(scancode);

    public bool TryRemove(uint scancode) => _held.Remove(scancode);

    public void Add(uint scancode) => _held.Add(scancode);

    public IReadOnlyCollection<uint> Snapshot => _held.ToList();
}
