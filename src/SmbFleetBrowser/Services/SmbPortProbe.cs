using System.Net.Sockets;

namespace SmbFleetBrowser.Services;

public static class SmbPortProbe
{
    public static async Task<bool> IsPort445OpenAsync(string ipAddress, int timeoutMs = 2000, CancellationToken cancellationToken = default)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(timeoutMs);
            using var client = new TcpClient();
            await client.ConnectAsync(ipAddress, 445, cts.Token).ConfigureAwait(false);
            return client.Connected;
        }
        catch
        {
            return false;
        }
    }
}
