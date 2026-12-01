using SmbFleetBrowser.Models;
using SmbFleetBrowser.ViewModels;
using Xunit;

namespace SmbFleetBrowser.Tests;

public class SshTerminalFailureTests
{
    [Fact]
    public void FormatException_unwraps_aggregate_inner_message()
    {
        var aggregate = new AggregateException(new IOException("connection refused"));
        Assert.Equal("connection refused", SshTerminalViewModel.FormatException(aggregate));
    }

    [Fact]
    public async Task ConnectAsync_against_closed_port_sets_failure_status_without_throwing()
    {
        var host = new HostRecord
        {
            Id = 1,
            IpAddress = "127.0.0.1",
            Username = "user",
            Password = "pass",
            SharePath = string.Empty,
            SshPort = 1, // almost never open
            CreatedAt = DateTimeOffset.UtcNow
        };

        using var vm = new SshTerminalViewModel(host);
        var threw = false;

        try
        {
            await vm.ConnectCommand.ExecuteAsync(null);
        }
        catch
        {
            threw = true;
        }

        Assert.False(threw);
        Assert.False(vm.IsConnected);
        Assert.False(vm.IsBusy);
        Assert.Contains("SSH failed", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }
}
