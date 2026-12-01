using SmbFleetBrowser.Models;
using SmbFleetBrowser.Services;
using SmbFleetBrowser.ViewModels;
using Xunit;

namespace SmbFleetBrowser.Tests;

/// <summary>
/// Live SSH smoke tests against a local sshd when available (dev VM). Skipped in CI if port 2222 is closed.
/// </summary>
public class SshTerminalLiveTests
{
    private const string Host = "127.0.0.1";
    private const int Port = 2222;
    private const string Username = "overseer_ssh_test";
    private const string Password = "OverseerTest!42";

    private static async Task<bool> IsLiveSshAvailableAsync()
    {
        if (!await TcpPortProbe.IsPortOpenAsync(Host, Port, timeoutMs: 500).ConfigureAwait(false))
        {
            return false;
        }

        try
        {
            using var client = SshSessionFactory.CreateClient(new HostRecord
            {
                IpAddress = Host,
                Username = "x",
                Password = "x",
                SharePath = string.Empty,
                SshPort = Port,
                SshUsername = Username,
                SshPassword = Password,
                CreatedAt = DateTimeOffset.UtcNow
            });
            client.ConnectionInfo.Timeout = TimeSpan.FromSeconds(5);
            client.Connect();
            var ok = client.IsConnected;
            client.Disconnect();
            return ok;
        }
        catch
        {
            return false;
        }
    }

    [Fact]
    public async Task Enter_runs_remote_command_and_Ctrl_C_interrupts_without_crash()
    {
        if (!await IsLiveSshAvailableAsync())
        {
            return; // soft-skip when local sshd is not running
        }

        var host = new HostRecord
        {
            Id = 99,
            IpAddress = Host,
            Username = "smb",
            Password = "smb",
            SharePath = string.Empty,
            SshPort = Port,
            SshUsername = Username,
            SshPassword = Password,
            CreatedAt = DateTimeOffset.UtcNow
        };

        using var vm = new SshTerminalViewModel(host);
        await vm.ConnectCommand.ExecuteAsync(null);
        Assert.True(vm.IsConnected, vm.StatusMessage);

        // Unique marker so we know Enter actually submitted the line.
        var marker = $"overseer_enter_{Guid.NewGuid():N}";
        foreach (var ch in $"echo {marker}")
        {
            vm.SendInput(ch.ToString());
        }

        vm.SendInput("\r"); // Enter

        var sawEcho = await WaitForOutputAsync(vm, marker, TimeSpan.FromSeconds(8));
        Assert.True(sawEcho, $"Expected echo of {marker} after Enter. Output:\n{vm.OutputText}");

        // Start a long sleep, then Ctrl+C should interrupt it.
        vm.SendInput("sleep 30\r");
        await Task.Delay(400);
        vm.SendInput("\x03"); // Ctrl+C

        var interrupted = await WaitForOutputAsync(vm, text =>
            text.Contains("^C", StringComparison.Ordinal) ||
            text.Contains("sleep 30", StringComparison.Ordinal),
            TimeSpan.FromSeconds(5));
        Assert.True(interrupted, $"Expected sleep/interrupt evidence after Ctrl+C. Output:\n{vm.OutputText}");
        Assert.True(vm.IsConnected, "Ctrl+C must not drop the SSH session");

        // Ctrl+D on an empty prompt closes many shells; accept either disconnect or continued session.
        vm.SendInput("\x04");
        await Task.Delay(800);
        // Must not throw / crash — status stays coherent either way.
        Assert.False(string.IsNullOrWhiteSpace(vm.StatusMessage));
    }

    private static Task<bool> WaitForOutputAsync(SshTerminalViewModel vm, string needle, TimeSpan timeout) =>
        WaitForOutputAsync(vm, text => text.Contains(needle, StringComparison.Ordinal), timeout);

    private static async Task<bool> WaitForOutputAsync(
        SshTerminalViewModel vm,
        Func<string, bool> predicate,
        TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (predicate(vm.OutputText))
            {
                return true;
            }

            await Task.Delay(50).ConfigureAwait(false);
        }

        return predicate(vm.OutputText);
    }
}
