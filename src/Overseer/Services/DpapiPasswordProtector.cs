using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace Overseer.Services;

/// <summary>
/// Windows DPAPI (CurrentUser scope). Passwords are only decryptable for the same Windows user profile.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class DpapiPasswordProtector : IPasswordProtector
{
    // Part of every ciphertext. Leave this value unchanged so passwords saved under the old name still decrypt.
    private static readonly byte[] OptionalEntropy = "SmbFleetBrowser.v1"u8.ToArray();

    public byte[] Protect(string plainText)
    {
        var data = Encoding.UTF8.GetBytes(plainText);
        return ProtectedData.Protect(data, OptionalEntropy, DataProtectionScope.CurrentUser);
    }

    public string Unprotect(byte[] protectedBytes)
    {
        var data = ProtectedData.Unprotect(protectedBytes, OptionalEntropy, DataProtectionScope.CurrentUser);
        return Encoding.UTF8.GetString(data);
    }
}
