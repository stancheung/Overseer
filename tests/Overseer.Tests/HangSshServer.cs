using System.Net;
using System.Net.Sockets;
using FxSsh;
using FxSsh.Services;

namespace Overseer.Tests;

/// <summary>
/// Local SSH server that accepts password auth and exec, then stays silent.
/// Used to prove a cancelled probe does not wait out the command timeout.
/// </summary>
internal sealed class HangSshServer : IDisposable
{
    private readonly SshServer _server;
    private readonly bool _stallAuthentication;
    private readonly ManualResetEventSlim _releaseAuth = new(false);
    private readonly TaskCompletionSource _executed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _authStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public HangSshServer(bool stallAuthentication = false)
    {
        _stallAuthentication = stallAuthentication;
        Port = FreePort();
        _server = new SshServer(new StartingInfo(IPAddress.Loopback, Port, "SSH-2.0-OverseerTest"));
        _server.AddHostKey("ecdsa-sha2-nistp256", KeyGenerator.GenerateECDsaKeyPem("nistp256"));
        _server.ConnectionAccepted += OnConnectionAccepted;
        _server.Start();
    }

    public int Port { get; }

    public Task Executed => _executed.Task;

    public Task AuthStarted => _authStarted.Task;

    public void Dispose()
    {
        _releaseAuth.Set();
        try
        {
            _server.Stop();
        }
        catch
        {
            // The test is finished; a stop race is fine.
        }

        _server.Dispose();
        _releaseAuth.Dispose();
    }

    private void OnConnectionAccepted(object? sender, Session session)
    {
        session.ServiceRegistered += (_, service) =>
        {
            if (service is UserAuthService auth)
            {
                auth.UserAuth += (_, args) =>
                {
                    if (_stallAuthentication)
                    {
                        _authStarted.TrySetResult();
                        _releaseAuth.Wait();
                        args.Result = false;
                        return;
                    }

                    args.Result = args.AuthMethod == "password";
                };
            }
            else if (service is ConnectionService connection)
            {
                connection.CommandOpened += (_, args) =>
                {
                    args.Agreed = true;
                    _executed.TrySetResult();
                };
            }
        };
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
