using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace SmbFleetBrowser.Tests.Support;

/// <summary>
/// A tiny RFB 3.8 server used to exercise <c>RfbClient</c> end to end over a real socket: handshake, optional VNC
/// authentication (DES challenge), SetPixelFormat/SetEncodings parsing and raw framebuffer updates.
/// </summary>
internal sealed class FakeRfbServer : IDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _serverLoop;
    private readonly string? _password;
    private readonly byte[] _challenge = [.. Enumerable.Range(0, 16).Select(i => (byte)(3 + i * 7))];

    public FakeRfbServer(string? password = null, int width = 4, int height = 3, string desktopName = "Fake Desktop")
    {
        _password = password;
        Width = width;
        Height = height;
        DesktopName = desktopName;

        // BGRX pattern: blue = pixel index, green = row, red = 0x11, alpha opaque.
        Pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var offset = (y * width + x) * 4;
                Pixels[offset] = (byte)((y * width + x) % 256);
                Pixels[offset + 1] = (byte)y;
                Pixels[offset + 2] = 0x11;
                Pixels[offset + 3] = 0xFF;
            }
        }

        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _serverLoop = Task.Run(AcceptAndServeAsync);
    }

    public int Port { get; }
    public int Width { get; private set; }
    public int Height { get; private set; }
    public string DesktopName { get; }

    /// <summary>BGRX pixels the server sends for a full-screen update.</summary>
    public byte[] Pixels { get; private set; }

    public ConcurrentQueue<(int X, int Y, int Mask)> PointerEvents { get; } = new();
    public ConcurrentQueue<(uint Keysym, bool Down)> KeyEvents { get; } = new();

    public Exception? ServerError { get; private set; }
    public bool ClientUsedVncAuth { get; private set; }
    public string? ReceivedPixelFormat { get; private set; }
    public IReadOnlyList<int> ReceivedEncodings { get; private set; } = [];
    public byte[]? ReceivedSetSw { get; private set; }

    public int AlternateWidth { get; set; }
    public int AlternateHeight { get; set; }
    public bool SendResizeOnSetSw { get; set; }

    private async Task AcceptAndServeAsync()
    {
        try
        {
            using var client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
            using var stream = client.GetStream();

            await WriteAsync(stream, Encoding.ASCII.GetBytes("RFB 003.008\n")).ConfigureAwait(false);

            var version = new byte[12];
            await ReadExactAsync(stream, version).ConfigureAwait(false);

            await WriteAsync(stream, [1, (byte)(_password is null ? 1 : 2)]).ConfigureAwait(false);

            var choice = new byte[1];
            await ReadExactAsync(stream, choice).ConfigureAwait(false);

            if (choice[0] == 2)
            {
                ClientUsedVncAuth = true;
                await WriteAsync(stream, _challenge).ConfigureAwait(false);

                var response = new byte[16];
                await ReadExactAsync(stream, response).ConfigureAwait(false);
                var expected = Services.Vnc.RfbClient.EncryptChallenge(_challenge, _password!);

                if (!response.AsSpan().SequenceEqual(expected))
                {
                    var reason = Encoding.UTF8.GetBytes("bad password");
                    var failure = new byte[4 + reason.Length];
                    BinaryPrimitives.WriteUInt32BigEndian(failure, 1);
                    reason.CopyTo(failure, 4);
                    await WriteAsync(stream, failure).ConfigureAwait(false);
                    return;
                }
            }

            await WriteAsync(stream, [0, 0, 0, 0]).ConfigureAwait(false);

            var clientInit = new byte[1];
            await ReadExactAsync(stream, clientInit).ConfigureAwait(false);

            // ServerInit: width(2) + height(2) + server pixel format(16) + name-length(4) + name.
            var init = new byte[20];
            BinaryPrimitives.WriteUInt16BigEndian(init.AsSpan(0), (ushort)Width);
            BinaryPrimitives.WriteUInt16BigEndian(init.AsSpan(2), (ushort)Height);
            init[4] = 32;
            init[5] = 24;
            init[7] = 1;
            BinaryPrimitives.WriteUInt16BigEndian(init.AsSpan(8), 255);
            BinaryPrimitives.WriteUInt16BigEndian(init.AsSpan(10), 255);
            BinaryPrimitives.WriteUInt16BigEndian(init.AsSpan(12), 255);
            init[14] = 16;
            init[15] = 8;
            init[16] = 0;

            var name = Encoding.UTF8.GetBytes(DesktopName);
            var serverInit = new byte[20 + 4 + name.Length];
            init.CopyTo(serverInit, 0);
            BinaryPrimitives.WriteUInt32BigEndian(serverInit.AsSpan(20), (uint)name.Length);
            name.CopyTo(serverInit, 24);
            await WriteAsync(stream, serverInit).ConfigureAwait(false);

            var pixelFormatSent = false;
            var encodingsSent = false;

            while (!_cts.IsCancellationRequested)
            {
                var type = new byte[1];
                await ReadExactAsync(stream, type).ConfigureAwait(false);

                switch (type[0])
                {
                    case 0: // SetPixelFormat
                    {
                        var body = new byte[19];
                        await ReadExactAsync(stream, body).ConfigureAwait(false);
                        ReceivedPixelFormat = $"{body[3]}bpp/{body[4]}depth/shift{body[13]},{body[14]},{body[15]}";
                        pixelFormatSent = true;
                        break;
                    }

                    case 2: // SetEncodings
                    {
                        var countBuffer = new byte[3];
                        await ReadExactAsync(stream, countBuffer).ConfigureAwait(false);
                        var count = BinaryPrimitives.ReadUInt16BigEndian(countBuffer.AsSpan(1));
                        var encodings = new byte[count * 4];
                        await ReadExactAsync(stream, encodings).ConfigureAwait(false);

                        var list = new List<int>(count);
                        for (var i = 0; i < count; i++)
                        {
                            list.Add(BinaryPrimitives.ReadInt32BigEndian(encodings.AsSpan(i * 4)));
                        }

                        ReceivedEncodings = list;
                        encodingsSent = true;
                        break;
                    }

                    case 3: // FramebufferUpdateRequest
                    {
                        var request = new byte[9];
                        await ReadExactAsync(stream, request).ConfigureAwait(false);

                        if (!pixelFormatSent || !encodingsSent)
                        {
                            throw new InvalidOperationException("Client requested a frame before configuring the session.");
                        }

                        await SendFullFrameAsync(stream).ConfigureAwait(false);
                        break;
                    }

                    case 4: // KeyEvent
                    {
                        var keyEvent = new byte[7];
                        await ReadExactAsync(stream, keyEvent).ConfigureAwait(false);
                        var keysym = BinaryPrimitives.ReadUInt32BigEndian(keyEvent.AsSpan(3));
                        KeyEvents.Enqueue((keysym, keyEvent[0] == 1));
                        break;
                    }

                    case 5: // PointerEvent
                    {
                        var pointer = new byte[5];
                        await ReadExactAsync(stream, pointer).ConfigureAwait(false);
                        var x = BinaryPrimitives.ReadUInt16BigEndian(pointer.AsSpan(1));
                        var y = BinaryPrimitives.ReadUInt16BigEndian(pointer.AsSpan(3));
                        PointerEvents.Enqueue((x, y, pointer[0]));
                        break;
                    }

                    case 6: // ClientCutText
                    {
                        var cutText = new byte[7];
                        await ReadExactAsync(stream, cutText).ConfigureAwait(false);
                        var length = BinaryPrimitives.ReadUInt32BigEndian(cutText.AsSpan(3));
                        if (length > 0)
                        {
                            var text = new byte[length];
                            await ReadExactAsync(stream, text).ConfigureAwait(false);
                        }

                        break;
                    }

                    case 10: // UltraVNC rfbSetSW
                    {
                        var body = new byte[5];
                        await ReadExactAsync(stream, body).ConfigureAwait(false);
                        ReceivedSetSw = [10, .. body];

                        if (SendResizeOnSetSw && AlternateWidth > 0 && AlternateHeight > 0)
                        {
                            var resize = new byte[6];
                            resize[0] = 4; // rfbResizeFrameBuffer
                            BinaryPrimitives.WriteUInt16BigEndian(resize.AsSpan(2), (ushort)AlternateWidth);
                            BinaryPrimitives.WriteUInt16BigEndian(resize.AsSpan(4), (ushort)AlternateHeight);
                            await WriteAsync(stream, resize).ConfigureAwait(false);

                            Width = AlternateWidth;
                            Height = AlternateHeight;
                            Pixels = new byte[Width * Height * 4];
                        }

                        break;
                    }

                    default:
                        throw new InvalidOperationException($"Unexpected client message type {type[0]}.");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Test finished.
        }
        catch (Exception ex)
        {
            ServerError = ex;
        }
    }

    private Task SendFullFrameAsync(Stream stream)
    {
        var message = new byte[16 + Pixels.Length];
        message[0] = 0; // FramebufferUpdate
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(2), 1);
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(4), 0);
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(6), 0);
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(8), (ushort)Width);
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(10), (ushort)Height);
        BinaryPrimitives.WriteInt32BigEndian(message.AsSpan(12), 0); // raw
        Pixels.CopyTo(message, 16);
        return WriteAsync(stream, message);
    }

    private static async Task WriteAsync(Stream stream, byte[] payload)
    {
        await stream.WriteAsync(payload).ConfigureAwait(false);
        await stream.FlushAsync().ConfigureAwait(false);
    }

    private static async Task ReadExactAsync(Stream stream, byte[] buffer)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset)).ConfigureAwait(false);
            if (read == 0)
            {
                throw new IOException("Client closed the connection.");
            }

            offset += read;
        }
    }

    public async Task WaitForPointerEventAsync(CancellationToken cancellationToken = default)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (PointerEvents.IsEmpty && DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Delay(20, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task WaitForKeyEventAsync(CancellationToken cancellationToken = default)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (KeyEvents.IsEmpty && DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Delay(20, cancellationToken).ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _listener.Stop();

        try
        {
            _serverLoop.Wait(TimeSpan.FromSeconds(2));
        }
        catch
        {
            // The loop reports its own failures.
        }

        _cts.Dispose();
    }
}
