using System.Text;

namespace SmbFleetBrowser.Services;

/// <summary>
/// Fallback when DPAPI is unavailable (e.g. building or running UI tests on non-Windows).
/// Not used in production on Windows Server / Win11 deployments.
/// </summary>
public sealed class PlainTextPasswordProtector : IPasswordProtector
{
    public byte[] Protect(string plainText) => Encoding.UTF8.GetBytes(plainText);

    public string Unprotect(byte[] protectedBytes) => Encoding.UTF8.GetString(protectedBytes);
}
