using System.Runtime.Versioning;

namespace SmbFleetBrowser.Services;

public static class AppServices
{
    public static IPasswordProtector CreatePasswordProtector()
    {
        if (OperatingSystem.IsWindows())
        {
            return new DpapiPasswordProtector();
        }

        return new PlainTextPasswordProtector();
    }

    public static ISmbConnectionService CreateSmbConnectionService()
    {
        if (OperatingSystem.IsWindows())
        {
            return new WindowsSmbConnectionService();
        }

        return new UnsupportedSmbConnectionService();
    }

    public static ISftpConnectionService CreateSftpConnectionService() => new SftpConnectionService();
}
