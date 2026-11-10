using System.Net;
using System.Net.Sockets;
using System.Text;
using Avalonia.Input;
using SmbFleetBrowser.Services.Vnc;
using SmbFleetBrowser.Tests.Support;
using Xunit;

namespace SmbFleetBrowser.Tests;

public class RfbClientTests
{
    [Fact]
    public async Task Connect_without_auth_reads_the_raw_framebuffer()
    {
        using var server = new FakeRfbServer(password: null, width: 4, height: 3);
        using var client = new RfbClient();

        await client.ConnectAsync("127.0.0.1", server.Port, password: null);
        await client.RequestUpdateAsync(incremental: false);
        var rects = await client.ReadMessageAsync();

        Assert.Equal(4, client.Width);
        Assert.Equal(3, client.Height);
        Assert.Equal("Fake Desktop", client.ServerName);
        Assert.Single(rects);
        Assert.Equal(new FramebufferRect(0, 0, 4, 3), rects[0]);

        // The client asked for a 32bpp BGRX layout, so the pixels arrive byte-for-byte.
        Assert.Equal("32bpp/24depth/shift16,8,0", server.ReceivedPixelFormat);
        Assert.Equal([0, 1, -223], server.ReceivedEncodings);
        Assert.Equal(server.Pixels, client.Framebuffer);
    }

    [Fact]
    public async Task Connect_with_the_vnc_password_completes_des_authentication()
    {
        using var server = new FakeRfbServer(password: "s3cret");
        using var client = new RfbClient();

        await client.ConnectAsync("127.0.0.1", server.Port, "s3cret");

        Assert.True(server.ClientUsedVncAuth);
        Assert.Null(server.ServerError);
    }

    [Fact]
    public async Task Connect_with_a_wrong_vnc_password_fails_with_a_clear_error()
    {
        using var server = new FakeRfbServer(password: "s3cret");
        using var client = new RfbClient();

        var ex = await Assert.ThrowsAsync<RfbException>(
            () => client.ConnectAsync("127.0.0.1", server.Port, "wrong"));

        Assert.Contains("rejected the password", ex.Message);
    }

    [Fact]
    public async Task Connect_without_a_password_to_an_authenticated_server_says_so()
    {
        using var server = new FakeRfbServer(password: "s3cret");
        using var client = new RfbClient();

        var ex = await Assert.ThrowsAsync<RfbException>(
            () => client.ConnectAsync("127.0.0.1", server.Port, password: null));

        Assert.Contains("VNC password", ex.Message);
    }

    [Fact]
    public async Task Pointer_and_key_events_reach_the_server()
    {
        using var server = new FakeRfbServer(width: 8, height: 8);
        using var client = new RfbClient();
        await client.ConnectAsync("127.0.0.1", server.Port, password: null);

        await client.SendPointerAsync(3, 5, buttonMask: 1);
        await client.SendPointerAsync(3, 5, buttonMask: 0);
        await client.SendKeyAsync(X11Keysyms.ToKeysym(Key.A, KeyModifiers.None), pressed: true);
        await client.SendKeyAsync(X11Keysyms.ToKeysym(Key.A, KeyModifiers.None), pressed: false);

        await server.WaitForPointerEventAsync();
        await server.WaitForKeyEventAsync();

        Assert.Equal([(3, 5, 1), (3, 5, 0)], server.PointerEvents.ToArray());
        Assert.Equal([(0x61u, true), (0x61u, false)], server.KeyEvents.ToArray());
        Assert.Null(server.ServerError);
    }

    [Fact]
    public async Task Pointer_coordinates_are_clamped_to_the_framebuffer()
    {
        using var server = new FakeRfbServer(width: 8, height: 8);
        using var client = new RfbClient();
        await client.ConnectAsync("127.0.0.1", server.Port, password: null);

        await client.SendPointerAsync(500, -20, buttonMask: 0);
        await server.WaitForPointerEventAsync();

        Assert.Equal((7, 0, 0), server.PointerEvents.First());
    }

    [Fact]
    public async Task A_non_vnc_service_is_reported_by_name()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var responder = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 400 Bad"));
            await Task.Delay(200);
        });

        try
        {
            using var client = new RfbClient();
            var ex = await Assert.ThrowsAsync<RfbException>(() => client.ConnectAsync("127.0.0.1", port, password: null));
            Assert.Contains("not a VNC server", ex.Message);
        }
        finally
        {
            listener.Stop();
            await responder;
        }
    }

    [Fact]
    public void Des_key_uses_bit_reversed_password_bytes()
    {
        // The classic VNC key derivation bug is forgetting to reverse the bits of each password byte.
        Assert.Equal(new byte[] { 0x86, 0x46, 0xC6, 0x00, 0x00, 0x00, 0x00, 0x00 }, RfbClient.BuildDesKey("abc"));
    }

    [Fact]
    public void Des_key_is_padded_to_eight_bytes()
    {
        Assert.Equal(8, RfbClient.BuildDesKey("x").Length);
    }

    [Fact]
    public void EncryptChallenge_produces_a_full_des_block()
    {
        var challenge = new byte[16];

        var response = RfbClient.EncryptChallenge(challenge, "s3cret");

        Assert.Equal(16, response.Length);
        Assert.Equal(response, RfbClient.EncryptChallenge(challenge, "s3cret"));
        Assert.NotEqual(response, RfbClient.EncryptChallenge(challenge, "other"));
    }

    [Theory]
    [InlineData(Key.A, KeyModifiers.None, 0x61u)]
    [InlineData(Key.A, KeyModifiers.Shift, 0x41u)]
    [InlineData(Key.D1, KeyModifiers.None, 0x31u)]
    [InlineData(Key.D1, KeyModifiers.Shift, 0x21u)]
    [InlineData(Key.Enter, KeyModifiers.None, 0xFF0Du)]
    [InlineData(Key.Escape, KeyModifiers.None, 0xFF1Bu)]
    [InlineData(Key.Tab, KeyModifiers.None, 0xFF09u)]
    [InlineData(Key.Back, KeyModifiers.None, 0xFF08u)]
    [InlineData(Key.F5, KeyModifiers.None, 0xFFC2u)]
    [InlineData(Key.Left, KeyModifiers.None, 0xFF51u)]
    [InlineData(Key.OemMinus, KeyModifiers.Shift, 0x5Fu)]
    public void Keysyms_follow_the_x11_table(Key key, KeyModifiers modifiers, uint expected)
    {
        Assert.Equal(expected, X11Keysyms.ToKeysym(key, modifiers));
    }

    [Fact]
    public void Unmapped_keys_return_zero()
    {
        Assert.Equal(0u, X11Keysyms.ToKeysym(Key.None, KeyModifiers.None));
    }

    [Fact]
    public async Task Switch_monitor_sends_ultravnc_set_sw_bytes()
    {
        using var server = new FakeRfbServer(width: 8, height: 8);
        using var client = new RfbClient();
        await client.ConnectAsync("127.0.0.1", server.Port, password: null);

        await client.SendUltraVncSwitchMonitorAsync();

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (server.ReceivedSetSw is null && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20);
        }

        Assert.Equal(new byte[] { 10, 0, 0, 1, 0, 1 }, server.ReceivedSetSw);
        Assert.Null(server.ServerError);
    }

    [Fact]
    public async Task Resize_framebuffer_message_reallocates_pixels()
    {
        using var server = new FakeRfbServer(width: 4, height: 3);
        server.SendResizeOnSetSw = true;
        server.AlternateWidth = 6;
        server.AlternateHeight = 5;

        using var client = new RfbClient();
        await client.ConnectAsync("127.0.0.1", server.Port, password: null);

        Assert.Equal(4, client.Width);
        Assert.Equal(3, client.Height);

        await client.SendUltraVncSwitchMonitorAsync();
        await client.ReadMessageAsync();

        Assert.Equal(6, client.Width);
        Assert.Equal(5, client.Height);
        Assert.Equal(6 * 5 * 4, client.Framebuffer.Length);
        Assert.Null(server.ServerError);
    }

}
