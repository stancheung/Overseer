using Avalonia.Headless;
using SmbFleetBrowser.Models;
using SmbFleetBrowser.Tests.Support;
using SmbFleetBrowser.ViewModels;
using Xunit;

namespace SmbFleetBrowser.Tests;

public class VncViewerViewModelCaptureTests
{
    private static readonly HeadlessUnitTestSession Session = HeadlessUnitTestSession.StartNew(typeof(TestAppBuilder));

    [Fact]
    public Task Send_Ctrl_Alt_Del_emits_synthetic_key_sequence() =>
        Session.Dispatch(async () =>
        {
            using var server = new FakeRfbServer();
            var host = new HostRecord
            {
                Id = 1,
                IpAddress = "127.0.0.1",
                Username = "u",
                Password = "p",
                SharePath = "share",
                VncPort = server.Port,
            };

            var vm = new VncViewerViewModel(host);
            await vm.ConnectCommand.ExecuteAsync(null);

            await vm.SendCtrlAltDelCommand.ExecuteAsync(null);

            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (server.KeyEvents.Count < 6 && DateTime.UtcNow < deadline)
            {
                await Task.Delay(25);
            }

            var events = server.KeyEvents.ToArray();
            Assert.Contains(events, e => e.Keysym == 0xFFE3 && e.Down);
            Assert.Contains(events, e => e.Keysym == 0xFFE9 && e.Down);
            Assert.Contains(events, e => e.Keysym == 0xFFFF && e.Down);
            Assert.Contains(events, e => e.Keysym == 0xFFFF && !e.Down);

            await vm.StopSessionAsync();
            return true;
        }, CancellationToken.None);

    [Fact]
    public void Force_release_turns_off_send_system_shortcuts()
    {
        var vm = new VncViewerViewModel(new HostRecord
        {
            Id = 1,
            IpAddress = "10.0.0.1",
            Username = "u",
            Password = "p",
            SharePath = "share",
        })
        {
            SendSystemShortcuts = true,
        };

        vm.ForceReleaseSystemShortcutCapture();

        Assert.False(vm.SendSystemShortcuts);
    }
}
