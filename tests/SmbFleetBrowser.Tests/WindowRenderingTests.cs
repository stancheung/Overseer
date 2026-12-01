using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Microsoft.Data.Sqlite;
using SmbFleetBrowser.Data;
using SmbFleetBrowser.Models;
using SmbFleetBrowser.Services;
using SmbFleetBrowser.Tests.Support;
using SmbFleetBrowser.ViewModels;
using SmbFleetBrowser.Views;
using Xunit;

namespace SmbFleetBrowser.Tests;

/// <summary>
/// Window-level checks on the Avalonia headless platform: the XAML actually loads, bindings resolve and the RFB
/// framebuffer reaches the on-screen bitmap.
/// </summary>
public class WindowRenderingTests
{
    private static readonly HeadlessUnitTestSession Session = HeadlessUnitTestSession.StartNew(typeof(TestAppBuilder));

    [Fact]
    public Task Vnc_window_renders_the_server_framebuffer_into_its_image() =>
        Session.Dispatch(async () =>
        {
            using var server = new FakeRfbServer(password: null, width: 4, height: 3);
            var host = new HostRecord
            {
                IpAddress = "127.0.0.1",
                Username = "fapd",
                Password = "x",
                SharePath = "share",
                VncPort = server.Port
            };

            var viewModel = new VncViewerViewModel(host);
            var window = new VncViewerWindow { DataContext = viewModel };
            window.Show();

            await viewModel.ConnectCommand.ExecuteAsync(null);

            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (window.FindControl<Image>("FrameImage")?.Source is null && DateTime.UtcNow < deadline)
            {
                await Task.Delay(25);
            }

            var image = window.FindControl<Image>("FrameImage");
            Assert.NotNull(image);
            var bitmap = Assert.IsType<WriteableBitmap>(image!.Source);
            Assert.Equal(new PixelSize(4, 3), bitmap.PixelSize);

            using (var locked = bitmap.Lock())
            {
                // Fake server pixel 0 = B0 G0 R0x11 A0xFF as BGRX, exactly what a 32bpp view expects.
                Assert.Equal(unchecked((int)0xFF110000), Marshal.ReadInt32(locked.Address));
                Assert.Equal(unchecked((int)0xFF110001), Marshal.ReadInt32(locked.Address, 4));
            }

            Assert.True(viewModel.IsConnected);
            Assert.Equal("4 × 3", viewModel.ResolutionText);
            Assert.Equal("Fake Desktop", viewModel.ServerName);

            // The window paints without throwing.
            var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            frame!.Dispose();

            await viewModel.StopSessionAsync();
            window.Close();
            return true;
        }, CancellationToken.None);

    [Fact]
    public Task File_editor_window_shows_the_file_name_and_text() =>
        Session.Dispatch(async () =>
        {
            var smb = new StubTextService("listen=80\r\nserver_name=fleet\r\n", "utf-8", "\r\n", hasBom: true);
            var entry = new SmbFileItemViewModel
            {
                Name = "smb.conf",
                FullPath = @"\\10.0.9.51\fapd\smb.conf",
                IsDirectory = false
            };

            var viewModel = new FileEditorViewModel(smb, entry);
            var window = new FileEditorWindow { DataContext = viewModel };
            window.Show();

            await viewModel.LoadCommand.ExecuteAsync(null);

            Assert.Contains("smb.conf", window.Title);
            Assert.Equal("listen=80\r\nserver_name=fleet\r\n", window.FindControl<TextBox>("EditorBox")!.Text);
            Assert.Contains("UTF-8 + BOM", viewModel.FormatLabel);

            var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            frame!.Dispose();

            window.Close();
            return true;
        }, CancellationToken.None);

    [Fact]
    public Task Transfer_progress_is_visible_in_the_status_bar() =>
        Session.Dispatch(() =>
        {
            var dbPath = Path.Combine(Path.GetTempPath(), "smbfleet-progress-" + Guid.NewGuid().ToString("N") + ".db");
            try
            {
                var repository = new HostRepository(dbPath, new PlainTextPasswordProtector());
                var viewModel = new MainViewModel(repository, new UnsupportedSmbConnectionService(), new SftpConnectionService())
                {
                    IsTransferring = true,
                    TransferLabel = "Uploading q1.xlsx",
                    TransferPercent = 42,
                    TransferDetail = "4 MB / 10 MB"
                };

                var window = new MainWindow { DataContext = viewModel, Width = 1240, Height = 800 };
                window.Show();

                var status = window.FindControl<Border>("StatusBar");
                var fill = window.FindControl<Border>("TransferFill");
                var label = window.FindControl<TextBlock>("TransferLabelText");
                var working = window.FindControl<Border>("WorkingBadge");
                Assert.NotNull(status);
                Assert.NotNull(fill);
                Assert.NotNull(label);
                Assert.NotNull(working);

                var cancel = window.FindControl<Button>("CancelTransferButton");
                Assert.NotNull(cancel);

                viewModel.IsTransferring = false;
                viewModel.IsBusy = true;
                window.UpdateLayout();
                var idleHeight = status.Bounds.Height;
                var idleWorkingHeight = working.Bounds.Height;
                var idleStatusMid = OriginInWindow(status, window).Y + status.Bounds.Height / 2;
                var idleWorkingMid = OriginInWindow(working, window).Y + working.Bounds.Height / 2;
                Assert.True(Math.Abs(idleStatusMid - idleWorkingMid) <= 2);
                Assert.True(idleWorkingHeight < 28);
                Assert.True(working.IsEffectivelyVisible, "Working chip should show while busy and idle");
                Assert.False(cancel.IsEffectivelyVisible, "Cancel should be hidden while idle");

                viewModel.IsTransferring = true;
                viewModel.TransferPercent = 42;
                window.UpdateLayout();

                Assert.Equal(56, status.Bounds.Height, 0.5);
                Assert.Equal(idleHeight, status.Bounds.Height, 0.5);
                Assert.True(cancel.IsEffectivelyVisible, "Cancel should show while transferring");
                Assert.False(working.IsEffectivelyVisible, "Working chip should hide while transferring");
                Assert.True(fill.IsEffectivelyVisible, "Progress fill should show while transferring");
                Assert.Equal(75.6, fill.Width, 0.1);
                Assert.NotNull(fill.Background);
                Assert.True(cancel.Bounds.Height is > 16 and < 36);

                var shortOrigin = OriginInWindow(fill, window);
                viewModel.TransferLabel = "Uploading configuration-backup-from-the-file-server-that-is-quite-long.xlsx";
                window.UpdateLayout();
                var longOrigin = OriginInWindow(fill, window);
                var labelOrigin = OriginInWindow(label, window);
                var statusMid = OriginInWindow(status, window).Y + status.Bounds.Height / 2;
                var cancelMid = OriginInWindow(cancel, window).Y + cancel.Bounds.Height / 2;

                Assert.Equal(shortOrigin.X, longOrigin.X, 0.5);
                Assert.Equal(shortOrigin.Y, longOrigin.Y, 0.5);
                Assert.True(labelOrigin.Y + label.Bounds.Height <= longOrigin.Y + 0.5);
                Assert.Equal(longOrigin.X, labelOrigin.X, 1);
                Assert.True(Math.Abs(statusMid - cancelMid) <= 2);

                var frame = window.CaptureRenderedFrame();
                Assert.NotNull(frame);
                frame!.Dispose();
                window.Close();
                return true;
            }
            finally
            {
                SqliteConnection.ClearAllPools();
                try
                {
                    if (File.Exists(dbPath))
                    {
                        File.Delete(dbPath);
                    }
                }
                catch (IOException)
                {
                }
            }
        }, CancellationToken.None);

    [Fact]
    public Task Host_editor_window_loads_with_the_vnc_fields() =>
        Session.Dispatch(() =>
        {
            var editor = new HostEditorViewModel
            {
                IpAddress = "10.0.9.51",
                Username = "fapd",
                Password = "x",
                SharePath = "fapd",
                DisplayName = "Workstation 51",
                VncPort = "5901",
                VncPassword = "vnc"
            };

            var window = new HostEditorWindow { DataContext = editor };
            window.Show();

            Assert.Equal("Add host", window.Title);
            Assert.Equal(5901, editor.ParseVncPort());

            var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            frame!.Dispose();

            window.Close();
            return true;
        }, CancellationToken.None);

    private static Point OriginInWindow(Visual control, Visual window)
    {
        var point = control.TranslatePoint(new Point(0, 0), window);
        Assert.NotNull(point);
        return point!.Value;
    }

    private sealed class StubTextService : ISmbConnectionService
    {
        private readonly string _text;
        private readonly string _encodingName;
        private readonly string _lineEnding;
        private readonly bool _hasBom;

        public StubTextService(string text, string encodingName, string lineEnding, bool hasBom)
        {
            _text = text;
            _encodingName = encodingName;
            _lineEnding = lineEnding;
            _hasBom = hasBom;
        }

        public bool IsConnected => true;
        public string? ConnectedUncRoot => @"\\10.0.9.51\fapd";
        public string? ConnectedServerUnc => @"\\10.0.9.51";

        public Task ConnectAsync(HostRecord host, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task ConnectShareAsync(string shareName, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task DisconnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<IReadOnlyList<SmbFileEntry>> ListDirectoryAsync(string directoryUncPath, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SmbFileEntry>>([]);

        public Task UploadFileAsync(string localFilePath, string destinationDirectoryUnc, bool overwrite = false, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task UploadDirectoryAsync(string localDirectoryPath, string destinationDirectoryUnc, bool overwrite = false, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task DownloadFileAsync(string remoteFileUnc, string localDestinationDirectory, bool overwrite = false, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task DownloadDirectoryAsync(string remoteDirectoryUnc, string localDestinationDirectory, bool overwrite = false, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task DeleteEntryAsync(SmbFileEntry entry, bool recursive = false, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<bool> ExistsAsync(string uncPath, CancellationToken cancellationToken = default) => Task.FromResult(false);

        public Task<RemoteTextDocument> ReadTextFileAsync(string filePath, CancellationToken cancellationToken = default) =>
            Task.FromResult(new RemoteTextDocument
            {
                FullPath = filePath,
                Text = _text,
                EncodingName = _encodingName,
                HasBom = _hasBom,
                LineEnding = _lineEnding,
                SizeBytes = _text.Length
            });

        public Task WriteTextFileAsync(RemoteTextDocument document, string text, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }
}
