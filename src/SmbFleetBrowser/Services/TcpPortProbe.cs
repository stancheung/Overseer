using System.Net.Sockets;

namespace SmbFleetBrowser.Services;

public static class TcpPortProbe
{
    public static async Task<bool> IsPortOpenAsync(string ipAddress, int port, int timeoutMs = 2000, CancellationToken cancellationToken = default)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(timeoutMs);
            using var client = new TcpClient();
            await client.ConnectAsync(ipAddress, port, cts.Token).ConfigureAwait(false);
            return client.Connected;
        }
        catch
        {
            return false;
        }
    }
}
