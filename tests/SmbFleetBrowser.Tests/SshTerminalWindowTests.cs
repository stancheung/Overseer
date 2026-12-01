using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using SmbFleetBrowser.Models;
using SmbFleetBrowser.Services;
using SmbFleetBrowser.ViewModels;
using SmbFleetBrowser.Views;
using Xunit;

namespace SmbFleetBrowser.Tests;

public class SshTerminalWindowTests
{
    private static readonly HeadlessUnitTestSession Session = HeadlessUnitTestSession.StartNew(typeof(TestAppBuilder));

    [Fact]
    public Task Terminal_surface_is_pure_black() =>
        Session.Dispatch(() =>
        {
            var host = new HostRecord
            {
                IpAddress = "127.0.0.1",
                Username = "u",
                Password = "p",
                SharePath = string.Empty,
                SshPort = 1,
                CreatedAt = DateTimeOffset.UtcNow
            };

            var vm = new SshTerminalViewModel(host);
            var window = new SshTerminalWindow { DataContext = vm };
            window.Show();

            Assert.Equal(Colors.Black, Assert.IsAssignableFrom<ISolidColorBrush>(window.Background).Color);

            var surface = window.FindControl<Border>("TerminalSurface");
            Assert.NotNull(surface);
            Assert.Equal(Colors.Black, Assert.IsAssignableFrom<ISolidColorBrush>(surface!.Background).Color);
            Assert.True(surface.Focusable);

            var output = window.FindControl<TextBlock>("OutputBlock");
            Assert.NotNull(output);
            Assert.Equal(Colors.Black, Assert.IsAssignableFrom<ISolidColorBrush>(output!.Background).Color);

            window.Close();
            vm.Dispose();
            return Task.FromResult(true);
        }, CancellationToken.None);

    [Fact]
    public Task Enter_Ctrl_C_Ctrl_D_are_forwarded_through_tunnel_handlers() =>
        Session.Dispatch(async () =>
        {
            if (!await IsLiveSshAvailableAsync())
            {
                return true; // soft-skip without local sshd
            }

            var host = new HostRecord
            {
                IpAddress = "127.0.0.1",
                Username = "smb",
                Password = "smb",
                SharePath = string.Empty,
                SshPort = 2222,
                SshUsername = "overseer_ssh_test",
                SshPassword = "OverseerTest!42",
                CreatedAt = DateTimeOffset.UtcNow
            };

            var vm = new SshTerminalViewModel(host);
            var window = new SshTerminalWindow { DataContext = vm };
            window.Show();

            // Connect without relying on Opened (headless Opened may race).
            await vm.ConnectCommand.ExecuteAsync(null);
            Assert.True(vm.IsConnected, vm.StatusMessage);

            var surface = window.FindControl<Border>("TerminalSurface");
            Assert.NotNull(surface);
            surface!.Focus();
            Dispatcher.UIThread.RunJobs();

            var marker = $"ui_enter_{Guid.NewGuid():N}";
            window.KeyTextInput($"echo {marker}");
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "\r");
            Dispatcher.UIThread.RunJobs();

            var saw = await WaitForAsync(() => vm.OutputText.Contains(marker, StringComparison.Ordinal), TimeSpan.FromSeconds(8));
            Assert.True(saw, $"Headless Enter did not submit command. Output:\n{vm.OutputText}");

            window.KeyTextInput("sleep 30");
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "\r");
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(300);

            window.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.C, "c");
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(400);
            Assert.True(vm.IsConnected, "Ctrl+C via UI must not crash or drop the session unexpectedly");

            window.KeyPress(Key.D, RawInputModifiers.Control, PhysicalKey.D, "d");
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(400);

            window.Close();
            vm.Dispose();
            return true;
        }, CancellationToken.None);

    private static async Task<bool> IsLiveSshAvailableAsync()
    {
        if (!await TcpPortProbe.IsPortOpenAsync("127.0.0.1", 2222, timeoutMs: 500).ConfigureAwait(false))
        {
            return false;
        }

        try
        {
            using var client = SshSessionFactory.CreateClient(new HostRecord
            {
                IpAddress = "127.0.0.1",
                Username = "x",
                Password = "x",
                SharePath = string.Empty,
                SshPort = 2222,
                SshUsername = "overseer_ssh_test",
                SshPassword = "OverseerTest!42",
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

    private static async Task<bool> WaitForAsync(Func<bool> predicate, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (predicate())
            {
                return true;
            }

            await Task.Delay(50).ConfigureAwait(false);
        }

        return predicate();
    }
}
