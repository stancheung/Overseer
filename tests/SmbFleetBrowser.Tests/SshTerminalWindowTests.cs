using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
using Exclr8.Terminal;
using Exclr8.Terminal.Buffer;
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

            var terminal = window.FindControl<TerminalControl>("Terminal");
            Assert.NotNull(terminal);
            Assert.Equal(Colors.Black, terminal!.ColorScheme!.Background);

            window.Close();
            vm.Dispose();
            return Task.FromResult(true);
        }, CancellationToken.None);

    [Fact]
    public Task Backspace_erases_the_previous_cell_and_clear_wipes_the_screen() =>
        Session.Dispatch(() =>
        {
            var terminal = new TerminalControl();
            var window = new Window
            {
                Width = 800,
                Height = 500,
                Content = terminal,
                Background = Brushes.Black
            };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            terminal.Write("abX\b \bc\r\n"u8.ToArray());
            Drain(terminal);

            var screen = VisibleText(terminal);
            Assert.Contains("abc", screen, StringComparison.Ordinal);
            Assert.DoesNotContain("abX", screen, StringComparison.Ordinal);

            terminal.Write("hello-clear\r\n"u8.ToArray());
            Drain(terminal);
            Assert.Contains("hello-clear", VisibleText(terminal), StringComparison.Ordinal);

            // What `clear` / `cls` emit: cursor home + erase display + erase scrollback.
            terminal.Write(Encoding.ASCII.GetBytes("\x1b[H\x1b[2J\x1b[3J"));
            Drain(terminal);

            Assert.DoesNotContain("hello-clear", VisibleText(terminal), StringComparison.Ordinal);
            Assert.DoesNotContain("abc", VisibleText(terminal), StringComparison.Ordinal);

            window.Close();
            return Task.FromResult(true);
        }, CancellationToken.None);

    [Fact]
    public Task Live_ssh_echo_backspace_and_clear_roundtrip() =>
        Session.Dispatch(async () =>
        {
            if (!await IsLiveSshAvailableAsync())
            {
                return true;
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
            var window = new SshTerminalWindow
            {
                DataContext = vm,
                Width = 900,
                Height = 600
            };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            var connectDeadline = DateTime.UtcNow.AddSeconds(8);
            while (vm.IsBusy && DateTime.UtcNow < connectDeadline)
            {
                await Task.Delay(50).ConfigureAwait(true);
                Dispatcher.UIThread.RunJobs();
            }

            if (!vm.IsConnected)
            {
                await vm.ConnectCommand.ExecuteAsync(null);
            }

            Assert.True(vm.IsConnected, vm.StatusMessage);

            var terminal = window.FindControl<TerminalControl>("Terminal");
            Assert.NotNull(terminal);

            var marker = $"MARK_{Guid.NewGuid():N}"[..16];
            vm.SendText($"echo {marker}\r");
            var saw = await WaitForAsync(() => VisibleText(terminal!).Contains(marker, StringComparison.Ordinal), TimeSpan.FromSeconds(8));
            Assert.True(saw, $"Remote echo missing. Screen:\n{VisibleText(terminal!)}");

            // Cooked-mode erase: type abX, DEL, c, enter. \x7f must not be written as \x7fc
            // (C# hex escapes are greedy). The PTY echoes backspace/space/backspace.
            vm.SendText("abX");
            vm.SendText("\u007f");
            vm.SendText("c\r");
            var erased = await WaitForAsync(() =>
            {
                var text = VisibleText(terminal!);
                return text.Contains("abc", StringComparison.Ordinal) &&
                       !text.Contains("abX", StringComparison.Ordinal);
            }, TimeSpan.FromSeconds(5));
            Assert.True(erased, $"Backspace did not erase. Screen:\n{VisibleText(terminal!)}");

            vm.SendText("printf '\\033[H\\033[2J\\033[3J'\r");
            var cleared = await WaitForAsync(
                () => !VisibleText(terminal!).Contains(marker, StringComparison.Ordinal),
                TimeSpan.FromSeconds(5));
            Assert.True(cleared, $"clear sequence left the marker on screen:\n{VisibleText(terminal!)}");

            window.Close();
            vm.Dispose();
            return true;
        }, CancellationToken.None);

    private static void Drain(TerminalControl terminal)
    {
        for (var i = 0; i < 5; i++)
        {
            Dispatcher.UIThread.RunJobs();
        }
    }

    internal static string VisibleText(TerminalControl terminal)
    {
        Drain(terminal);
        var buffer = terminal.Buffer!;
        var sb = new StringBuilder();
        for (var row = 0; row < buffer.Rows; row++)
        {
            foreach (var cell in buffer.GetRowForRender(row)!)
            {
                sb.Append(CellChar(cell));
            }

            sb.Append('\n');
        }

        return sb.ToString();
    }

    private static string CellChar(TerminalCell cell)
    {
        if (cell.Rune <= 0 || cell.Rune == ' ')
        {
            return " ";
        }

        return char.ConvertFromUtf32(cell.Rune);
    }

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

            await Task.Delay(50).ConfigureAwait(true);
            Dispatcher.UIThread.RunJobs();
        }

        return predicate();
    }
}
