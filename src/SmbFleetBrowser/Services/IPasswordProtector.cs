namespace SmbFleetBrowser.Services;

public interface IPasswordProtector
{
    byte[] Protect(string plainText);
    string Unprotect(byte[] protectedBytes);
}
