namespace SmbFleetBrowser.Services;

public static class SmbPortProbe
{
    public static Task<bool> IsPort445OpenAsync(string ipAddress, int timeoutMs = 2000, CancellationToken cancellationToken = default)
        => TcpPortProbe.IsPortOpenAsync(ipAddress, 445, timeoutMs, cancellationToken);
}
